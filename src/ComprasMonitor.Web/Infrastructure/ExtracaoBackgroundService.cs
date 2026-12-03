using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Extracao;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Worker do extrator de dados de editais (ver <see cref="ExtracaoService"/>). A cada minuto:
/// limpa pastas temporárias órfãs, enfileira oportunidades novas, processa a fila até esvaziar
/// com no máximo EXTRACAO_CONCORRENCIA editais em paralelo (cada um no próprio DbContext) e envia
/// ao LicitaCore os resultados pendentes. Roda fora do pipeline HTTP — o pedido manual pela tela
/// só põe a extração no topo da fila. Desligado sem EXTRACAO_ATIVA=true.
/// </summary>
public sealed class ExtracaoBackgroundService(
    IConfiguration config, ExtracaoOptions opcoes, IHttpClientFactory httpClientFactory, IServiceScopeFactory scopes,
    ILogger<ExtracaoBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan IdadeOrfao = TimeSpan.FromHours(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!opcoes.Ativa)
        {
            logger.LogInformation("Extração de dados de editais desativada (EXTRACAO_ATIVA)");
            return;
        }
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var periodic = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await RodarCicloAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Falha no ciclo do extrator de dados de editais");
            }
        }
        while (await periodic.WaitForNextTickAsync(stoppingToken));
    }

    private static readonly TimeSpan FatiaExtracao = TimeSpan.FromMinutes(5);

    private async Task RodarCicloAsync(CancellationToken ct)
    {
        var removidas = PastaTemporaria.LimparOrfaos(opcoes.PastaTemporaria, IdadeOrfao);
        if (removidas > 0)
            logger.LogWarning("Extração: {Total} pasta(s) temporária(s) órfã(s) removida(s)", removidas);

        var connectionString = config.GetConnectionString("ComprasMonitor")!;
        List<DestinoEntrega> destinos;
        await using (var db = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
            destinos = await DestinosEntrega.AtivosAsync(db, ct);

        // O Compras Monitor não tem base de clientes: sem destino (LicitaCore ou ARP Mailer de um
        // cliente ativo) não há para quem coletar. O envio legado ao tenant fixo conta como destino.
        var envioLegado = opcoes.EnvioLegado && opcoes.LicitaCoreConfigurado;
        if (destinos.Count == 0 && !envioLegado)
        {
            if (!_avisouSemDestino)
                logger.LogInformation("Extração: nenhum destino ativo (LicitaCore/ARP Mailer) — coleta em espera");
            _avisouSemDestino = true;
            return;
        }
        _avisouSemDestino = false;

        await using (var db = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            var novas = await ExtracaoService.EnfileirarAsync(db, opcoes.LoteEnfileiramento, DateTimeOffset.UtcNow, ct);
            if (novas > 0)
                logger.LogInformation("Extração: {Total} oportunidade(s) enfileirada(s)", novas);
        }

        int processadas = 0, falhas = 0;
        using var semaforo = new SemaphoreSlim(opcoes.Concorrencia);
        // Fatia de tempo por ciclo: com fila grande (primeira carga), consolidação e envio ao
        // LicitaCore ficavam esperando a fila inteira esvaziar.
        var inicio = DateTimeOffset.UtcNow;
        while (!ct.IsCancellationRequested && DateTimeOffset.UtcNow - inicio < FatiaExtracao)
        {
            List<Guid> lote;
            await using (var db = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
                lote = await ExtracaoService.ProximasAsync(db, opcoes.Concorrencia * 4, DateTimeOffset.UtcNow, ct);
            if (lote.Count == 0) break;

            var tarefas = lote.Select(async id =>
            {
                await semaforo.WaitAsync(ct);
                try
                {
                    if (await ProcessarAsync(connectionString, id, ct)) Interlocked.Increment(ref processadas);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Interlocked.Increment(ref falhas);
                    logger.LogError(ex, "Extração {ExtracaoId} falhou fora do tratamento", id);
                }
                finally
                {
                    semaforo.Release();
                }
            });
            await Task.WhenAll(tarefas);
        }
        if (processadas + falhas > 0)
            logger.LogInformation("Extração: {Processadas} edital(is) processado(s), {Falhas} com erro inesperado", processadas, falhas);

        await using (var db = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            var consolidadas = await ConsolidacaoOrgaos.ConsolidarPendentesAsync(db, 200, DateTimeOffset.UtcNow, logger, ct);
            if (consolidadas > 0)
                logger.LogInformation("Extração: {Total} resultado(s) levado(s) ao cadastro de órgãos", consolidadas);
        }

        await EntregarAsync(connectionString, destinos, ct);

        if (envioLegado)
        {
            await using var db = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty);
            var client = new LicitaCoreClient(httpClientFactory.CreateClient(LicitaCoreClient.HttpClientName),
                opcoes.LicitaCoreUrl!, opcoes.LicitaCoreToken!, opcoes.LicitaCoreSegredo!);
            var enviadas = await new SincronizacaoLicitaCore(db, client, opcoes.MaxTentativas, logger)
                .SincronizarPendentesAsync(DateTimeOffset.UtcNow, 200, ct);
            if (enviadas > 0)
                logger.LogInformation("Extração: {Total} resultado(s) sincronizado(s) com o LicitaCore", enviadas);
        }
    }

    /// <summary>Entrega o cadastro de órgãos a cada destino, num contexto da empresa cliente.
    /// Destino de sistema sem credencial configurada fica de fora (aviso uma vez).</summary>
    private async Task EntregarAsync(string connectionString, List<DestinoEntrega> destinos, CancellationToken ct)
    {
        var http = httpClientFactory.CreateClient(LicitaCoreClient.HttpClientName);
        var clientes = new Dictionary<string, LicitaCoreClient>();
        if (opcoes.LicitaCoreConfigurado)
            clientes[DestinosEntrega.LicitaCore] = new(http, opcoes.LicitaCoreUrl!, opcoes.LicitaCoreToken!, opcoes.LicitaCoreSegredo!);
        if (opcoes.ArpMailerConfigurado)
            clientes[DestinosEntrega.ArpMailer] = new(http, opcoes.ArpMailerUrl!, opcoes.ArpMailerToken!, opcoes.ArpMailerSegredo!, LicitaCoreClient.RotaArpMailer);

        var entrega = new EntregaOrgaos(logger);
        foreach (var d in destinos)
        {
            if (!clientes.TryGetValue(d.Sistema, out var client))
            {
                if (_avisadosSemCliente.Add(d.Sistema))
                    logger.LogWarning("Entrega de órgãos: destino {Sistema} sem URL/token/segredo configurados", d.Sistema);
                continue;
            }
            try
            {
                await using var db = ComprasMonitorDbContextFactory.Create(connectionString, d.CompanyId);
                var pendentes = await entrega.PlanejarAsync(db, d, 500, DateTimeOffset.UtcNow, ct);
                var entregues = await entrega.EnviarAsync(db, d, client, 200, DateTimeOffset.UtcNow, ct);
                if (pendentes + entregues > 0)
                    logger.LogInformation("Entrega de órgãos a {Sistema}/{Tenant}: {Pendentes} pendente(s), {Entregues} entregue(s)",
                        d.Sistema, d.LocalTenantId, pendentes, entregues);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Entrega de órgãos a {Sistema}/{Tenant} falhou", d.Sistema, d.LocalTenantId);
            }
        }
    }

    private bool _avisouSemDestino;
    private readonly HashSet<string> _avisadosSemCliente = [];

    private async Task<bool> ProcessarAsync(string connectionString, Guid id, CancellationToken ct)
    {
        await using var db = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty);
        var agora = DateTimeOffset.UtcNow;
        if (!await ExtracaoService.ReservarAsync(db, id, agora, ct))
            return false;

        using var scope = scopes.CreateScope();
        var fontes = new FontesDocumentos(scope.ServiceProvider.GetRequiredService<PncpClient>());
        var download = new DownloadSeguro(httpClientFactory.CreateClient(DownloadSeguro.HttpClientName), opcoes.TamanhoMaximoBytes);
        await new ExtracaoService(db, fontes, download, opcoes, logger).ProcessarAsync(id, agora, ct);
        return true;
    }
}
