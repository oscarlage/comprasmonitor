using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Processos;

/// <summary>
/// Exclusão de processo. Alguns relacionamentos (Proposal, ApiRequest, SyncRun, Alert)
/// são "Restrict" no FK com Process de propósito — apagar direto o Process falharia por
/// violação de FK. Por isso a exclusão remove essas tabelas explicitamente, em ordem, antes
/// do Process em si (que aí cascade os relacionamentos default — ProcessItem, Participant,
/// Message, Informativo, ProcessAssignment).
/// </summary>
public class DeleteModel(ComprasMonitorDbContext db) : PageModel
{
    public Process Processo { get; set; } = null!;
    public int ItensCount { get; set; }
    public int PropostasCount { get; set; }
    public int MensagensCount { get; set; }
    public int InformativosCount { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        var processo = await db.Processes.FirstOrDefaultAsync(p => p.Id == id);
        if (processo is null)
            return NotFound();

        Processo = processo;
        ItensCount = await db.ProcessItems.CountAsync(x => x.ProcessId == id);
        PropostasCount = await db.Proposals.CountAsync(x => x.ProcessId == id);
        MensagensCount = await db.Messages.CountAsync(x => x.ProcessId == id);
        InformativosCount = await db.Informativos.CountAsync(x => x.ProcessId == id);

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id)
    {
        var existe = await db.Processes.AnyAsync(p => p.Id == id);
        if (!existe)
            return NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync();

        await db.Alerts.Where(a => a.ProcessId == id).ExecuteDeleteAsync();
        await db.Proposals.Where(p => p.ProcessId == id).ExecuteDeleteAsync();
        await db.SyncRuns.Where(s => s.ProcessId == id).ExecuteDeleteAsync();
        await db.ApiRequests.Where(a => a.ProcessId == id).ExecuteDeleteAsync();
        await db.Processes.Where(p => p.Id == id).ExecuteDeleteAsync();

        await transaction.CommitAsync();

        return RedirectToPage("Index");
    }
}
