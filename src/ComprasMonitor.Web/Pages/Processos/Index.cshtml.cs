using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Processos;

public class IndexModel(ComprasMonitorDbContext db) : PageModel
{
    public IList<Process> Processos { get; set; } = [];

    public static string HoraBrasilia(DateTime utc) => ComprasMonitor.Web.Infrastructure.BrasiliaTime.Format(utc);

    public async Task OnGetAsync()
    {
        Processos = await db.Processes
            .Include(p => p.Sources)
            .OrderByDescending(p => p.LastSyncAt)
            .ThenByDescending(p => p.Ano)
            .ToListAsync();
    }
}
