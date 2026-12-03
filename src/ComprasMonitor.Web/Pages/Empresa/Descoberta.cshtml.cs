using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Empresa;

/// <summary>
/// Painel de inspeção das capturas do "modo diagnóstico" da extensão — ver
/// DiagnosticCaptureEndpoint e docs/descoberta-processos-empresa.md. Só leitura: o parsing
/// real de um endpoint novo acontece em código, depois que o formato é conhecido a partir do
/// que aparece aqui.
/// </summary>
public class DescobertaModel(ComprasMonitorDbContext db) : PageModel
{
    public List<Domain.Entities.DiagnosticCapture> Capturas { get; set; } = [];

    public async Task OnGetAsync()
    {
        Capturas = await db.DiagnosticCaptures
            .OrderByDescending(x => x.RecordedAt)
            .Take(200)
            .ToListAsync();
    }
}
