using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Segundo plano do acompanhamento no LicitaCore (<see cref="CicloAcompanhamento"/>): libera os que esperavam a extração
/// do edital, envia as criações pendentes (com o backoff de cada uma), detecta novidades e as entrega. Desligado sem
/// LICITACORE_PROCESSOS_ATIVO=true ou sem o LicitaCore configurado. Um contexto por empresa e try/catch por empresa:
/// uma empresa com problema não para as demais. Empresas de demonstração nunca entram.
/// </summary>
public sealed class AcompanhamentoLicitaCoreBackgroundService(
    IConfiguration config, AcompanhamentoOptions options, ExtracaoOptions extracao, IHttpClientFactory httpFactory,
    ILogger<AcompanhamentoLicitaCoreBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan Intervalo = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Ativo)
        {
            logger.LogInformation("Acompanhamento no LicitaCore desativado (LICITACORE_PROCESSOS_ATIVO)");
            return;
        }
        if (!extracao.LicitaCoreConfigurado)
        {
            logger.LogWarning("Acompanhamento no LicitaCore ligado, mas a integração com o LicitaCore não está configurada");
            return;
        }
        try { await Task.Delay(TimeSpan.FromMinutes(3), stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var periodic = new PeriodicTimer(Intervalo);
        do
        {
            try { await RodarCicloAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Falha no ciclo do acompanhamento no LicitaCore");
            }
        }
        while (await periodic.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task RodarCicloAsync(CancellationToken ct)
    {
        var connectionString = config.GetConnectionString("ComprasMonitor")!;
        List<Guid> empresas;
        await using (var db = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            // Varredura de leitura com Guid.Empty: caminho autorizado de IgnoreQueryFilters.
            empresas = await db.AcompanhamentosLicitaCore.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.Estado == EstadoAcompanhamento.Ativo || a.Novidades.Any(n => n.Situacao == SituacaoNovidade.Pendente || n.Situacao == SituacaoNovidade.Falha))
                .Where(a => !db.Companies.Any(c => c.Id == a.CompanyId && c.DemoOfCompanyId != null))
                .Select(a => a.CompanyId).Distinct().ToListAsync(ct);
        }
        if (empresas.Count == 0)
            return;

        var clientes = ClientesLicitaCore.Criar(httpFactory.CreateClient(LicitaCoreClient.HttpClientName), extracao);
        if (clientes is null)
            return;
        var ciclo = new CicloAcompanhamento(options, logger);
        foreach (var companyId in empresas)
        {
            try
            {
                await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);
                var resumo = await ciclo.ExecutarAsync(db, clientes, DateTimeOffset.UtcNow, ct);
                if (resumo.CriacoesEntregues + resumo.NovidadesDetectadas + resumo.NovidadesEntregues + resumo.Liberados > 0)
                    logger.LogInformation(
                        "Acompanhamento LicitaCore: {Criacoes} criação(ões), {Detectadas} novidade(s) detectada(s), {Entregues} entregue(s), {Liberados} liberado(s)",
                        resumo.CriacoesEntregues, resumo.NovidadesDetectadas, resumo.NovidadesEntregues, resumo.Liberados);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Acompanhamento LicitaCore falhou para a empresa {CompanyId}", companyId);
            }
        }
    }
}
