using ComprasMonitor.Collector;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Rotina automática de itens+resultado via API oficial (dadosabertos.compras.gov.br) —
/// pública, sem captcha, sem automação de navegador, então segura para rodar sem gatilho
/// humano (diferente do coletor Playwright, pausado, e da extensão, que depende de clique
/// real). NÃO cobre propostas de todos os participantes nem mensagens — essas continuam
/// exclusivas da extensão (ver ItemOficial).
///
/// CORRIGIDO EM 21/09/2026 (estava quebrado desde sempre, nunca "pausado" de fato — o
/// registro como hospedado no Program.cs sempre rodou a cada 6h, só que toda tentativa
/// falhava em silêncio). Duas causas reais, confirmadas contra a API em produção:
/// 1. `ComprasApiClient.BuscarContratacaoAsync` pedia uma janela de datas de ~730 dias
///    (`ano-1` a `ano+1`) — a API rejeita qualquer janela maior que 365 dias com HTTP 400,
///    sempre, em toda chamada. A investigação de 15/09/2026 que concluiu "nenhum código de
///    modalidade retornou o Pregão Eletrônico esperado" testou contra esse mesmo bug (a
///    causa não era o código de modalidade — `codigoModalidade=5` bate exatamente com
///    Process.ModalidadeCodigo, confirmado contra um processo real).
/// 2. A data de publicação no PNCP pode ficar bem depois do "ano" do identificador (um
///    processo real, numerado .../2025, só apareceu nesta API em maio de 2026) — por isso
///    `BuscarContratacaoAsync` agora varre janelas de 365 dias sequenciais desde meados do
///    ano anterior até hoje, não uma janela única.
/// Execução é inofensiva quando a contratação não é encontrada (`SyncAsync` retorna null e
/// não escreve nada), mas antes desta correção **nunca** encontrava nada.
public sealed class ComprasApiSyncBackgroundService(IConfiguration config, ILogger<ComprasApiSyncBackgroundService> logger)
    : BackgroundService
{
    // 1h — resultado final (fornecedor vencedor) é o dado mais sensível ao tempo aqui; a API
    // é pública/de dados abertos, sem limite de taxa documentado (diferente do PNCP, que já
    // mostrou reset de conexão sob buscas mais frequentes — ver PncpClient.SearchCacheTtl).
    private static readonly TimeSpan Intervalo = TimeSpan.FromHours(1);
    private static readonly TimeSpan AtrasoEntreProcessos = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Espera inicial curta para não competir com a partida da aplicação.
        try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var periodic = new PeriodicTimer(Intervalo);
        do
        {
            try
            {
                await RodarCicloAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Falha no ciclo de sincronização da API oficial do Compras.gov");
            }
        }
        while (await periodic.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RodarCicloAsync(CancellationToken ct)
    {
        var connectionString = config.GetConnectionString("ComprasMonitor")!;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        var client = new ComprasApiClient(http);
        var syncService = new ComprasApiSyncService(client);

        List<(Guid ProcessId, Guid CompanyId)> processos;
        await using (var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            var lista = await lookupDb.Processes.IgnoreQueryFilters()
                .Where(p => p.ComprasGovId != null && p.MonitoringEnabled)
                .Select(p => new { p.Id, p.CompanyId })
                .ToListAsync(ct);
            processos = lista.Select(x => (x.Id, x.CompanyId)).ToList();
        }

        logger.LogInformation("Sincronização da API oficial: {Count} processo(s) elegível(is)", processos.Count);

        foreach (var (processId, companyId) in processos)
        {
            if (ct.IsCancellationRequested) break;

            try
            {
                await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);
                var count = await syncService.SyncAsync(db, processId, ct);
                if (count is { } n)
                    logger.LogInformation("Processo {ProcessId}: {Count} item(ns) oficial(is) sincronizado(s)", processId, n);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha ao sincronizar processo {ProcessId} na API oficial", processId);
            }

            try { await Task.Delay(AtrasoEntreProcessos, ct); }
            catch (OperationCanceledException) { break; }
        }
    }
}
