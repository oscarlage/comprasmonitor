using ComprasMonitor.Collector.Integracao.Cowork;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Conectores;

/// <summary>Diagnóstico da integração Cowork (Drive): configuração, token do Google, última
/// sincronização, últimos envios e erros — ver docs/integracao/cowork.md.</summary>
public class CoworkModel(
    ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, CoworkOptions options, DriveAuthState driveAuth) : PageModel
{
    public CoworkOptions Opcoes => options;
    public DriveAuthState Drive => driveAuth;
    public DateTimeOffset? UltimaSincronizacao => SincronizarAnalisesBackgroundService.UltimaSincronizacao;
    public string? ErroSincronizacao => SincronizarAnalisesBackgroundService.UltimoErro;
    public string? EmpresaSlug { get; set; }
    public List<(ProcessAnalysis Analise, string Titulo)> Recentes { get; set; } = [];
    public List<(ProcessAnalysis Analise, string Titulo)> Erros { get; set; } = [];

    public async Task OnGetAsync()
    {
        EmpresaSlug = await db.Companies.Where(c => c.Id == currentCompany.CompanyId).Select(c => c.CoworkSlug).FirstOrDefaultAsync();
        var linhas = await db.ProcessAnalyses.AsNoTracking()
            .OrderByDescending(a => a.AtualizadoEm).Take(50)
            .Select(a => new { Analise = a, Titulo = a.Process!.Title ?? a.Process.PncpId ?? a.ProcessId.ToString() })
            .ToListAsync();
        Recentes = linhas.Take(20).Select(x => (x.Analise, x.Titulo)).ToList();
        Erros = linhas.Where(x => x.Analise.Status == AnaliseStatus.Erro).Select(x => (x.Analise, x.Titulo)).ToList();
    }

    public static string Hora(DateTimeOffset? d) => d is { } v ? BrasiliaTime.Format(v) : "—";
}
