using ComprasMonitor.Collector;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Processos;

public class DetailsModel(ComprasMonitorDbContext db, ComprasGovSyncService syncService) : PageModel
{
    public Process Processo { get; set; } = null!;
    public IList<SyncRun> SyncRuns { get; set; } = [];
    public string? StatusMessage { get; set; }
    public bool StatusIsError { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        var processo = await db.Processes
            .Include(p => p.Items)
            .Include(p => p.Participants)
            .FirstOrDefaultAsync(p => p.Id == id);

        if (processo is null)
            return NotFound();

        Processo = processo;
        SyncRuns = await db.SyncRuns
            .Where(s => s.ProcessId == id)
            .OrderByDescending(s => s.StartedAt)
            .Take(10)
            .ToListAsync();

        if (TempData["SyncError"] is string error)
        {
            StatusMessage = error;
            StatusIsError = true;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostSincronizarAsync(Guid id)
    {
        // Confirma que o processo pertence à empresa logada (query filter do DbContext)
        // antes de disparar a sincronização — o serviço em si opera fora do escopo HTTP.
        var pertenceAEmpresa = await db.Processes.AnyAsync(p => p.Id == id);
        if (!pertenceAEmpresa)
            return NotFound();

        try
        {
            await syncService.SyncAsync(id);
        }
        catch (Exception ex)
        {
            TempData["SyncError"] = $"Falha ao sincronizar: {ex.Message}";
        }

        return RedirectToPage(new { id });
    }
}
