using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Usuarios;

/// <summary>Convites de demonstração (trial) — ver TrialDemo.</summary>
[Authorize(Roles = "Admin")]
public class ConvitesModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany) : PageModel
{
    public sealed record ProcessoOpcao(Guid Id, string Titulo, string? Orgao, bool NaDemo);

    public IList<User> Convites { get; set; } = [];
    public IList<ProcessoOpcao> Processos { get; set; } = [];
    public int ProcessosNaDemo { get; set; }

    [TempData] public string? NovoEmail { get; set; }
    [TempData] public string? NovaSenha { get; set; }
    [TempData] public string? NovoExpiraEm { get; set; }
    [TempData] public string? Mensagem { get; set; }

    // Atrás do proxy TLS o Kestrel vê http — fora de localhost o link é sempre https.
    public string LinkLogin(string email)
    {
        var host = Request.Host.Host;
        var scheme = host is "localhost" || host.StartsWith("127.") ? Request.Scheme : "https";
        return $"{scheme}://{Request.Host}{Url.Page("/Account/Login", new { email })}";
    }

    public async Task OnGetAsync(CancellationToken ct)
    {
        await TrialDemo.RemoverExpiradosAsync(db, ct);
        var demo = await DemoAsync(ct);

        Convites = await db.Users.IgnoreQueryFilters()
            .Where(u => u.CompanyId == demo.Id)
            .OrderByDescending(u => u.ExpiresAt)
            .ToListAsync(ct);

        var naDemo = await db.Processes.IgnoreQueryFilters()
            .Where(p => p.CompanyId == demo.Id)
            .Select(p => new { p.ComprasGovId, p.PncpId, p.Title })
            .ToListAsync(ct);
        ProcessosNaDemo = naDemo.Count;

        var proprios = await db.Processes.AsNoTracking()
            .OrderByDescending(p => p.LastSyncAt)
            .Select(p => new { p.Id, p.Title, p.OrgaoNome, p.ComprasGovId, p.PncpId, p.ModalidadeCodigo, p.Numero, p.Ano })
            .ToListAsync(ct);
        Processos = proprios
            .Select(p => new ProcessoOpcao(
                p.Id,
                p.Title ?? $"Modalidade {p.ModalidadeCodigo} · Nº {p.Numero}/{p.Ano}",
                p.OrgaoNome,
                naDemo.Any(d => (d.ComprasGovId != null && d.ComprasGovId == p.ComprasGovId)
                    || (d.PncpId != null && d.PncpId == p.PncpId)
                    || (d.ComprasGovId == null && d.PncpId == null && d.Title == p.Title))))
            .ToList();
    }

    public async Task<IActionResult> OnPostGerarAsync(string? nome, CancellationToken ct)
    {
        var demo = await DemoAsync(ct);
        var (user, senha) = await TrialDemo.CriarConviteAsync(db, demo, nome, ct);
        NovoEmail = user.Email;
        NovaSenha = senha;
        NovoExpiraEm = BrasiliaTime.Format(user.ExpiresAt!.Value.UtcDateTime);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRevogarAsync(Guid id, CancellationToken ct)
    {
        var demo = await DemoAsync(ct);
        await db.Users.IgnoreQueryFilters()
            .Where(u => u.Id == id && u.CompanyId == demo.Id && u.ExpiresAt != null)
            .ExecuteDeleteAsync(ct);
        Mensagem = "Convite revogado.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSnapshotAsync(List<Guid> processos, CancellationToken ct)
    {
        var demo = await DemoAsync(ct);
        var validos = await db.Processes.Where(p => processos.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
        await TrialDemo.AtualizarSnapshotAsync(db, currentCompany.CompanyId, demo.Id, validos, ct);
        Mensagem = $"Demonstração atualizada com {validos.Count} processo(s).";
        return RedirectToPage();
    }

    private async Task<Company> DemoAsync(CancellationToken ct)
    {
        var origem = await db.Companies.FirstAsync(c => c.Id == currentCompany.CompanyId, ct);
        return await TrialDemo.GarantirEmpresaDemoAsync(db, origem, ct);
    }
}
