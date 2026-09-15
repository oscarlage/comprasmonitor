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
    public IList<ProcessAssignment> Responsaveis { get; set; } = [];
    public IList<User> UsuariosElegiveis { get; set; } = [];
    public string? StatusMessage { get; set; }
    public bool StatusIsError { get; set; }

    [BindProperty]
    public AtribuirInput Atribuir { get; set; } = new();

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

        await CarregarResponsaveisAsync(id);

        if (TempData["SyncError"] is string error)
        {
            StatusMessage = error;
            StatusIsError = true;
        }
        if (TempData["ResponsavelError"] is string respError)
        {
            StatusMessage = respError;
            StatusIsError = true;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAtribuirAsync(Guid id)
    {
        var processo = await db.Processes.FirstOrDefaultAsync(p => p.Id == id);
        if (processo is null)
            return NotFound();

        var usuario = await db.Users.FirstOrDefaultAsync(u => u.Id == Atribuir.UsuarioId);
        if (usuario is null)
        {
            TempData["ResponsavelError"] = "Usuário não encontrado.";
            return RedirectToPage(new { id });
        }

        // Só é elegível um usuário cadastrado com e-mail e ao menos um telefone
        // (ver ProcessAssignment) — checagem feita aqui, não no banco.
        if (string.IsNullOrWhiteSpace(usuario.Email) || usuario.Telefones.Length == 0)
        {
            TempData["ResponsavelError"] = $"{usuario.Name} precisa ter e-mail e ao menos um telefone cadastrados antes de ser atribuído.";
            return RedirectToPage(new { id });
        }

        var jaAtribuido = await db.ProcessAssignments.AnyAsync(a => a.ProcessId == id && a.UserId == usuario.Id);
        if (jaAtribuido)
        {
            TempData["ResponsavelError"] = $"{usuario.Name} já é responsável por este processo.";
            return RedirectToPage(new { id });
        }

        db.ProcessAssignments.Add(new ProcessAssignment
        {
            Id = Guid.NewGuid(),
            ProcessId = id,
            UserId = usuario.Id,
            Papel = Atribuir.Papel,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRemoverResponsavelAsync(Guid id, Guid assignmentId)
    {
        var assignment = await db.ProcessAssignments.FirstOrDefaultAsync(a => a.Id == assignmentId && a.ProcessId == id);
        if (assignment is null)
            return NotFound();

        db.ProcessAssignments.Remove(assignment);
        await db.SaveChangesAsync();

        return RedirectToPage(new { id });
    }

    private async Task CarregarResponsaveisAsync(Guid processId)
    {
        Responsaveis = await db.ProcessAssignments
            .Include(a => a.User)
            .Where(a => a.ProcessId == processId)
            .OrderBy(a => a.Papel)
            .ToListAsync();

        var idsAtribuidos = Responsaveis.Select(a => a.UserId).ToHashSet();
        UsuariosElegiveis = (await db.Users
            .Where(u => u.Active && !idsAtribuidos.Contains(u.Id))
            .OrderBy(u => u.Name)
            .ToListAsync())
            .Where(u => u.Telefones.Length > 0)
            .ToList();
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

    public sealed class AtribuirInput
    {
        public Guid UsuarioId { get; set; }
        public AssignmentRole Papel { get; set; } = AssignmentRole.Vendedor;
    }
}
