using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Oportunidades;

/// <summary>
/// Detalhe da extração de dados de uma oportunidade: o que foi encontrado, de qual documento e
/// página, com que confiança e vínculo (órgão/terceiro), os documentos lidos e os erros, e o
/// resultado da sincronização com o LicitaCore.
/// </summary>
public class ExtracaoModel(ComprasMonitorDbContext db, ExtracaoOptions opcoes) : PageModel
{
    public Opportunity Oportunidade { get; set; } = null!;
    public ExtracaoEdital? Extracao { get; set; }
    public List<DadoExtraido> Dados { get; set; } = [];
    public List<DocumentoExtracao> Documentos { get; set; } = [];
    public bool Ativa => opcoes.Ativa;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var opp = await db.Opportunities.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (opp is null) return NotFound();
        Oportunidade = opp;
        Extracao = await db.ExtracoesEditais.AsNoTracking().FirstOrDefaultAsync(e => e.OpportunityId == id, ct);
        if (Extracao is not null)
        {
            Dados = await db.DadosExtraidos.AsNoTracking().Where(d => d.ExtracaoId == Extracao.Id).ToListAsync(ct);
            Dados = Dados.OrderBy(d => d.Tipo).ThenBy(d => d.Vinculo != VinculoDado.Orgao).ThenByDescending(d => d.Confianca).ToList();
            Documentos = await db.DocumentosExtracao.AsNoTracking().Where(d => d.ExtracaoId == Extracao.Id).OrderBy(d => d.Nome).ToListAsync(ct);
        }
        return Page();
    }

    public async Task<IActionResult> OnPostExtrairAsync(Guid id, CancellationToken ct)
    {
        if (!await ExtracaoService.SolicitarAsync(db, id, DateTimeOffset.UtcNow, ct)) return NotFound();
        TempData["Info"] = opcoes.Ativa
            ? "Extração colocada no topo da fila — o resultado aparece em alguns minutos."
            : "Extração registrada, mas o extrator está desativado neste ambiente (EXTRACAO_ATIVA).";
        return RedirectToPage(new { id });
    }
}
