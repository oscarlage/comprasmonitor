using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Processos;

public class DetailsModel(ComprasMonitorDbContext db) : PageModel
{
    public Process Processo { get; set; } = null!;

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        var processo = await db.Processes
            .Include(p => p.Items)
            .Include(p => p.Participants)
            .FirstOrDefaultAsync(p => p.Id == id);

        if (processo is null)
            return NotFound();

        Processo = processo;
        return Page();
    }
}
