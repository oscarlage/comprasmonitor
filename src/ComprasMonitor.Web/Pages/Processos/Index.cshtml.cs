using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Processos;

public class IndexModel(ComprasMonitorDbContext db) : PageModel
{
    public IList<Process> Processos { get; set; } = [];

    public static string HoraBrasilia(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(
        DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")).ToString("dd/MM/yyyy HH:mm");

    public async Task OnGetAsync()
    {
        Processos = await db.Processes
            .OrderByDescending(p => p.LastSyncAt)
            .ThenByDescending(p => p.Ano)
            .ToListAsync();
    }
}
