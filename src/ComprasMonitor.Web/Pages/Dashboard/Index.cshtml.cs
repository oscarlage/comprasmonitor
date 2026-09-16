using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Dashboard;

public class IndexModel(ComprasMonitorDbContext db) : PageModel
{
    public int TotalMonitorados { get; set; }
    public int EmAcaoImediata { get; set; }
    public int SemSincronizacaoRecente { get; set; }
    public int MensagensUltimas24h { get; set; }
    public int AlertasUltimos7Dias { get; set; }
    public int SessoesAgendadasProximas { get; set; }

    public Dictionary<MonitoringStatus, int> PorStatus { get; set; } = new();
    public int ComprasGovCount { get; set; }
    public int PncpCount { get; set; }

    public IList<UltimaAtualizacao> UltimasAtualizacoes { get; set; } = [];

    public static string HoraBrasilia(DateTime utc) => ComprasMonitor.Web.Infrastructure.BrasiliaTime.Format(utc);

    public sealed record UltimaAtualizacao(Guid ProcessId, string Titulo, string? OrgaoNome, string? ComprasGovId, string? PncpId, DateTimeOffset Quando, string Evento);

    public async Task OnGetAsync()
    {
        var agora = DateTimeOffset.UtcNow;
        var limiteEstagnacao = agora.AddDays(-3);

        var monitorados = db.Processes.Where(p => p.MonitoringEnabled);

        TotalMonitorados = await monitorados.CountAsync();
        EmAcaoImediata = await monitorados.CountAsync(p =>
            p.MonitoringStatus == MonitoringStatus.Disputa || p.MonitoringStatus == MonitoringStatus.Julgamento);
        SemSincronizacaoRecente = await monitorados.CountAsync(p => p.LastSyncAt == null || p.LastSyncAt < limiteEstagnacao);
        MensagensUltimas24h = await db.Messages.CountAsync(m => m.CollectedAt >= agora.AddHours(-24));
        AlertasUltimos7Dias = await db.Alerts.CountAsync(a => a.CreatedAt >= agora.AddDays(-7));
        SessoesAgendadasProximas = await db.AgendaEventos.CountAsync(e =>
            e.Status == AgendaEventoStatus.Agendado && e.DataHoraEvento >= agora && e.DataHoraEvento < agora.AddHours(72));

        PorStatus = await monitorados
            .GroupBy(p => p.MonitoringStatus)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Status, g => g.Count);

        ComprasGovCount = await db.Processes.CountAsync(p => p.ComprasGovId != null);
        PncpCount = await db.Processes.CountAsync(p => p.PncpId != null);

        var candidatos = await db.Processes
            .AsNoTracking()
            .Where(p => p.LastSyncAt != null || p.LastMessageAt != null)
            .Select(p => new { p.Id, p.Title, p.OrgaoNome, p.ComprasGovId, p.PncpId, p.ModalidadeCodigo, p.Numero, p.Ano, p.LastSyncAt, p.LastMessageAt })
            .ToListAsync();

        UltimasAtualizacoes = candidatos
            .Select(p =>
            {
                var (quando, evento) = p.LastMessageAt is { } msg && (p.LastSyncAt is null || msg > p.LastSyncAt)
                    ? (msg, "Nova mensagem")
                    : (p.LastSyncAt!.Value, "Sincronização");
                var titulo = p.Title ?? (p.ComprasGovId is not null
                    ? $"Modalidade {p.ModalidadeCodigo} · Nº {p.Numero}/{p.Ano}"
                    : "Sem título");
                return new UltimaAtualizacao(p.Id, titulo, p.OrgaoNome, p.ComprasGovId, p.PncpId, quando, evento);
            })
            .OrderByDescending(u => u.Quando)
            .Take(10)
            .ToList();
    }
}
