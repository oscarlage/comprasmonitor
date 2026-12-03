using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Conectores;

/// <summary>
/// Painel administrativo dos conectores multiportal — status, última execução, agendamento e
/// execução manual. Ver docs/ARQUITETURA_CONECTORES.md e OpportunitySyncBackgroundService.
/// </summary>
public class IndexModel(ComprasMonitorDbContext db, IHttpClientFactory httpClientFactory) : PageModel
{
    public sealed record ConnectorRow(
        string ConnectorId, string DisplayName, string Portal, bool Enabled, int IntervalMinutes,
        DateTimeOffset? LastRunAt, DateTimeOffset? NextRunAt, ConnectorRunLog? LastLog);

    public List<ConnectorRow> Rows { get; set; } = [];

    [TempData]
    public string? Mensagem { get; set; }

    private IReadOnlyList<IOpportunityConnector> CreateConnectors() =>
        OpportunityConnectorRegistry.Create(httpClientFactory.CreateClient(OpportunityConnectorRegistry.HttpClientName));

    public async Task OnGetAsync()
    {
        Rows = await CarregarLinhasAsync();
    }

    public async Task<IActionResult> OnPostExecutarAsync(string connectorId)
    {
        var connector = CreateConnectors().FirstOrDefault(c => c.Info.ConnectorId == connectorId);
        if (connector is not null)
        {
            var service = new OpportunitySyncService(db, new KeywordService(db));
            var log = await service.RunAsync(connector, HttpContext.RequestAborted);
            Mensagem = $"{connector.Info.DisplayName}: {log.Status} — {log.RecordsScanned} avaliado(s), " +
                       $"{log.RecordsNew} novo(s), {log.RecordsUpdated} alterado(s), {log.RecordsUnchanged} sem mudança" +
                       (log.RecordsOutOfScope > 0 ? $", {log.RecordsOutOfScope} fora da abrangência." : ".");
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAlternarAsync(string connectorId, bool enabled)
    {
        var setting = await db.ConnectorSettings.FirstOrDefaultAsync(s => s.ConnectorId == connectorId);
        if (setting is null)
        {
            setting = new ConnectorSetting { Id = Guid.NewGuid(), ConnectorId = connectorId, Enabled = enabled, IntervalMinutes = 60 };
            db.ConnectorSettings.Add(setting);
        }
        else
        {
            setting.Enabled = enabled;
        }

        await db.SaveChangesAsync();
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostIntervaloAsync(string connectorId, int intervaloMinutos)
    {
        intervaloMinutos = Math.Clamp(intervaloMinutos, 5, 1440);
        var setting = await db.ConnectorSettings.FirstOrDefaultAsync(s => s.ConnectorId == connectorId);
        if (setting is null)
        {
            setting = new ConnectorSetting { Id = Guid.NewGuid(), ConnectorId = connectorId, Enabled = true, IntervalMinutes = intervaloMinutos };
            db.ConnectorSettings.Add(setting);
        }
        else
        {
            setting.IntervalMinutes = intervaloMinutos;
        }

        await db.SaveChangesAsync();
        return RedirectToPage();
    }

    private async Task<List<ConnectorRow>> CarregarLinhasAsync()
    {
        var settings = await db.ConnectorSettings.ToDictionaryAsync(s => s.ConnectorId);
        var rows = new List<ConnectorRow>();

        foreach (var info in OpportunityConnectorRegistry.Infos)
        {
            settings.TryGetValue(info.ConnectorId, out var setting);
            var lastLog = await db.ConnectorRunLogs
                .Where(l => l.ConnectorId == info.ConnectorId)
                .OrderByDescending(l => l.StartedAt)
                .FirstOrDefaultAsync();

            rows.Add(new ConnectorRow(
                info.ConnectorId, info.DisplayName, info.Portal,
                setting?.Enabled ?? true, setting?.IntervalMinutes ?? 60,
                setting?.LastRunAt, setting?.NextRunAt, lastLog));
        }

        return rows;
    }
}
