using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Collector.Opportunities.Fieb;
using ComprasMonitor.Collector.Opportunities.Fiemg;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Agendador dos conectores de oportunidades (FIEMG/FIEB) — mesmo padrão do
/// ComprasApiSyncBackgroundService: BackgroundService com PeriodicTimer, contexto próprio via
/// ComprasMonitorDbContextFactory (essas entidades são globais, sem CompanyId — ver
/// ComprasMonitorDbContext). A frequência por conector é configurável via ConnectorSetting, sem
/// precisar de deploy; um conector sem linha em ConnectorSettings roda a cada 60min por padrão.
/// Falha de um conector nunca interrompe os demais (ver spec §22 e §38).
/// </summary>
public sealed class OpportunitySyncBackgroundService(IConfiguration config, ILogger<OpportunitySyncBackgroundService> logger)
    : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(5);
    private const int DefaultIntervalMinutes = 60;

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

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        var connectors = new List<IOpportunityConnector>
        {
            new FiemgConnector(http),
            new FiebProcessosConnector(http),
            new FiebCotacoesConnector(http)
        };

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
                    setting = new ConnectorSetting { Id = Guid.NewGuid(), ConnectorId = connector.Info.ConnectorId, Enabled = true, IntervalMinutes = DefaultIntervalMinutes };
                    db.ConnectorSettings.Add(setting);
                    await db.SaveChangesAsync(ct);
                }

                if (!setting.Enabled)
                    continue;
                if (setting.NextRunAt is { } nextRun && nextRun > now)
                    continue;

                var log = await syncService.RunAsync(connector, ct);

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
}
