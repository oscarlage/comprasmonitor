using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Atualiza periodicamente os processos de conector monitorados (hoje só FIEB) a partir da página
/// pública do portal — ver <see cref="ConnectorProcessSyncService"/>. HTTP comum, sem login e sem
/// automação de navegador, então roda sem gatilho humano. Mesmo padrão do
/// ComprasApiSyncBackgroundService: contexto por empresa, falha de um processo não para os demais.
/// </summary>
public sealed class ConnectorProcessSyncBackgroundService(
    IConfiguration config, IHttpClientFactory httpClientFactory, ILogger<ConnectorProcessSyncBackgroundService> logger)
    : BackgroundService
{
    // 30min: datas podem ser prorrogadas e esclarecimentos respondidos perto do certame; a página
    // de detalhe é leve e são poucos processos por ciclo.
    private static readonly TimeSpan Intervalo = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan AtrasoEntreProcessos = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); }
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
                logger.LogError(ex, "Falha no ciclo de sincronização dos processos de conector");
            }
        }
        while (await periodic.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RodarCicloAsync(CancellationToken ct)
    {
        var connectionString = config.GetConnectionString("ComprasMonitor")!;
        var service = new ConnectorProcessSyncService(httpClientFactory.CreateClient(OpportunityConnectorRegistry.HttpClientName));

        List<(Guid ProcessId, Guid CompanyId)> processos;
        await using (var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            var lista = await lookupDb.ProcessSources.IgnoreQueryFilters()
                .Where(s => s.Portal == PortalIds.Fieb && s.Process!.MonitoringEnabled)
                .Select(s => new { s.ProcessId, s.CompanyId })
                .ToListAsync(ct);
            processos = lista.Select(x => (x.ProcessId, x.CompanyId)).Distinct().ToList();
        }
        if (processos.Count == 0)
            return;

        IReadOnlyDictionary<string, string?>? status = null;
        try { status = await service.StatusFiebAsync(ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Listagem da FIEB indisponível — status do portal não atualizado neste ciclo");
        }

        logger.LogInformation("Sincronização de processos de conector: {Count} processo(s) FIEB", processos.Count);
        foreach (var (processId, companyId) in processos)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);
                var resultado = await service.SyncAsync(db, processId, status, ct);
                if (resultado is not null)
                    logger.LogInformation("Processo {ProcessId}: {Itens} item(ns), {Esclarecimentos} esclarecimento(s) novo(s), {Documentos} documento(s) novo(s)",
                        processId, resultado.Itens, resultado.EsclarecimentosNovos, resultado.DocumentosNovos);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falha ao sincronizar processo de conector {ProcessId}", processId);
            }

            try { await Task.Delay(AtrasoEntreProcessos, ct); }
            catch (OperationCanceledException) { break; }
        }
    }
}
