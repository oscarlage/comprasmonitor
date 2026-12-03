using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Processos;

public class IndexModel(ComprasMonitorDbContext db) : PageModel
{
    public IList<Process> Processos { get; set; } = [];
    /// <summary>Status da análise no Cowork por processo (só os que têm registro).</summary>
    public Dictionary<Guid, AnaliseStatus> Analises { get; set; } = [];

    public static string HoraBrasilia(DateTime utc) => ComprasMonitor.Web.Infrastructure.BrasiliaTime.Format(utc);

    public async Task OnGetAsync()
    {
        Processos = await db.Processes
            .Include(p => p.Sources)
            .OrderByDescending(p => p.LastSyncAt)
            .ThenByDescending(p => p.Ano)
            .ToListAsync();
        Analises = await db.ProcessAnalyses.AsNoTracking().ToDictionaryAsync(a => a.ProcessId, a => a.Status);
    }
}
