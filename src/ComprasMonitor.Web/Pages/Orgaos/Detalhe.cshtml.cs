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
    public List<EntregaOrgao> Entregas { get; set; } = [];

    /// <summary>Entrega usada para dizer se cada contato já foi enviado: LicitaCore primeiro, como em <c>DestinosEntrega</c>.</summary>
    public EntregaOrgao? EntregaPrincipal => Entregas.OrderByDescending(e => e.Sistema == ComprasMonitor.Collector.Extracao.DestinosEntrega.LicitaCore).FirstOrDefault();

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var orgao = await db.OrgaosColetados.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (orgao is null) return NotFound();
        Entregas = await db.EntregasOrgaos.AsNoTracking().Where(e => e.OrgaoId == id).ToListAsync(ct);
        // Empresa cliente só abre órgão entregue a ela (mesma regra da lista).
        if (Entregas.Count == 0 && await db.AssinaturasEmpresas.AnyAsync(ct)) return NotFound();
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

    public static string Situacao(SituacaoEntrega s) => s switch
    {
        SituacaoEntrega.Pendente => "pendente",
        SituacaoEntrega.Entregue => "entregue",
        SituacaoEntrega.Falha => "falha (nova tentativa agendada)",
        SituacaoEntrega.Revisao => "revisão necessária no destino",
        _ => s.ToString()
    };

    /// <summary>"5544333211213" → "+55 (44) 3321-1213".</summary>
    public static string Telefone(string d) => d.Length switch
    {
        12 => $"+{d[..2]} ({d[2..4]}) {d[4..8]}-{d[8..]}",
        13 => $"+{d[..2]} ({d[2..4]}) {d[4..9]}-{d[9..]}",
        _ => d
    };
}
