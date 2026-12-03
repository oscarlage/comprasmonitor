using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Alerting;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Agendador dos conectores de oportunidades (ver OpportunityConnectorRegistry) — mesmo padrão do
/// ComprasApiSyncBackgroundService: BackgroundService com PeriodicTimer, contexto próprio via
/// ComprasMonitorDbContextFactory (essas entidades são globais, sem CompanyId — ver
/// ComprasMonitorDbContext). A frequência por conector é configurável via ConnectorSetting, sem
/// precisar de deploy; um conector sem linha em ConnectorSettings roda a cada 60min por padrão.
/// Falha de um conector nunca interrompe os demais (ver spec §22 e §38).
/// </summary>
public sealed class OpportunitySyncBackgroundService(
    IConfiguration config, IHttpClientFactory httpClientFactory, ILogger<OpportunitySyncBackgroundService> logger)
    : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(5);
    private const int DefaultIntervalMinutes = 60;

    /// <summary>Intervalo inicial por conector, quando diferente do padrão. O PNCP varre centenas
    /// de páginas de uma API lenta e com rate limit — a cada 6h é suficiente para editais.</summary>
    private static readonly Dictionary<string, int> DefaultIntervalByConnector = new()
    {
        [ConnectorIds.PncpApi] = 360,
        // CELIC-RS: ~200 requisições por ciclo a 1/s (pesquisa + lotes de cada edital); a spec
        // pede 2× ao dia.
        [ConnectorIds.CelicRsEditais] = 720,
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var periodic = new PeriodicTimer(TickInterval);
        do
        {
            try
            {
                await RodarCicloAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Falha no ciclo do agendador de conectores de oportunidades");
            }
        }
        while (await periodic.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RodarCicloAsync(CancellationToken ct)
    {
        var connectionString = config.GetConnectionString("ComprasMonitor")!;
        await using var db = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty);

        var connectors = OpportunityConnectorRegistry.Create(httpClientFactory.CreateClient(OpportunityConnectorRegistry.HttpClientName));

        var syncService = new OpportunitySyncService(db, new KeywordService(db));
        var now = DateTimeOffset.UtcNow;

        foreach (var connector in connectors)
        {
            if (ct.IsCancellationRequested) break;

            try
            {
                var setting = await db.ConnectorSettings.FirstOrDefaultAsync(s => s.ConnectorId == connector.Info.ConnectorId, ct);
                if (setting is null)
                {
                    setting = new ConnectorSetting { Id = Guid.NewGuid(), ConnectorId = connector.Info.ConnectorId, Enabled = true, IntervalMinutes = DefaultIntervalByConnector.GetValueOrDefault(connector.Info.ConnectorId, DefaultIntervalMinutes) };
                    db.ConnectorSettings.Add(setting);
                    await db.SaveChangesAsync(ct);
                }

                if (!setting.Enabled)
                    continue;
                if (setting.NextRunAt is { } nextRun && nextRun > now)
                    continue;

                var log = await syncService.RunAsync(connector, ct);
                await AlertarRelevantesAsync(connectionString, syncService.RelevantesNaUltimaExecucao, ct);

                setting.LastRunAt = now;
                setting.NextRunAt = now.AddMinutes(setting.IntervalMinutes);
                await db.SaveChangesAsync(ct);

                logger.LogInformation(
                    "Conector {ConnectorId}: {Status} — {Scanned} avaliado(s), {New} novo(s), {Updated} alterado(s), {Unchanged} sem mudança",
                    connector.Info.ConnectorId, log.Status, log.RecordsScanned, log.RecordsNew, log.RecordsUpdated, log.RecordsUnchanged);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha ao sincronizar o conector {ConnectorId}", connector.Info.ConnectorId);
            }
        }
    }

    /// <summary>Oportunidades são globais, alertas são por empresa (RLS): gera o alerta
    /// `oportunidade_relevante` uma vez para cada empresa, cada uma no seu próprio contexto.</summary>
    private async Task AlertarRelevantesAsync(string connectionString, IReadOnlyList<Opportunity> relevantes, CancellationToken ct)
    {
        if (relevantes.Count == 0)
            return;

        List<Guid> empresas;
        await using (var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
            empresas = await lookupDb.Companies.Select(c => c.Id).ToListAsync(ct);

        foreach (var companyId in empresas)
        {
            try
            {
                await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);
                await AlertEngine.EvaluateOportunidadesRelevantesAsync(db, companyId, relevantes, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha ao gerar alertas de oportunidade para a empresa {CompanyId}", companyId);
            }
        }
    }
}
