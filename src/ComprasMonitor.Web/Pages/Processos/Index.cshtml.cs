using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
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

    /// <summary>Ajusta a data do certame (horário de Brasília); <paramref name="restaurar"/> descarta o
    /// ajuste e volta a valer a data do portal.</summary>
    public async Task<IActionResult> OnPostDataCertameAsync(Guid id, DateTime? dataHora, bool restaurar, CancellationToken ct)
    {
        var processo = await db.Processes.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (processo is null) return NotFound();

        if (!restaurar && dataHora is not { Year: >= 2000 and <= 2100 })
        {
            TempData["Erro"] = "Informe uma data e um horário válidos para o certame.";
            return RedirectToPage();
        }

        processo.DataCertameManual = restaurar ? null : BrasiliaTime.ToUtc(dataHora!.Value);
        await db.SaveChangesAsync(ct);
        TempData["Ok"] = restaurar
            ? "Ajuste removido: voltou a valer a data do portal."
            : $"Data do certame alterada para {BrasiliaTime.Format(processo.DataCertameManual!.Value)}.";
        return RedirectToPage();
    }
}
