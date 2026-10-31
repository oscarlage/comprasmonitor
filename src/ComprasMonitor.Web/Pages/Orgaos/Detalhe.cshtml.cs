using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Orgaos;

/// <summary>Um órgão do cadastro: contatos deduplicados e, para cada um, em quais editais,
/// documentos e páginas apareceu.</summary>
public class DetalheModel(ComprasMonitorDbContext db) : PageModel
{
    public OrgaoColetado Orgao { get; set; } = null!;
    public List<ContatoOrgao> Contatos { get; set; } = [];

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var orgao = await db.OrgaosColetados.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (orgao is null) return NotFound();
        Orgao = orgao;
        Contatos = await db.ContatosOrgaos.AsNoTracking().Include(c => c.Origens.OrderByDescending(o => o.ColetadoEm))
            .Where(c => c.OrgaoId == id).ToListAsync(ct);
        Contatos = Contatos.OrderBy(c => c.Tipo).ThenByDescending(c => c.ConfiancaMaxima).ThenBy(c => c.Valor).ToList();
        return Page();
    }

    public static string Tipo(TipoContatoOrgao t) => t switch
    {
        TipoContatoOrgao.Email => "E-mails",
        TipoContatoOrgao.Telefone => "Telefones",
        TipoContatoOrgao.Responsavel => "Responsáveis",
        TipoContatoOrgao.Unidade => "Unidades administrativas",
        TipoContatoOrgao.Site => "Sites",
        _ => t.ToString()
    };

    /// <summary>"5544333211213" → "+55 (44) 3321-1213".</summary>
    public static string Telefone(string d) => d.Length switch
    {
        12 => $"+{d[..2]} ({d[2..4]}) {d[4..8]}-{d[8..]}",
        13 => $"+{d[..2]} ({d[2..4]}) {d[4..9]}-{d[9..]}",
        _ => d
    };
}
