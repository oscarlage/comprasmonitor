using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Conectores;

/// <summary>
/// Lista as oportunidades apuradas pelos conectores, com filtro por período (futuros/histórico),
/// busca livre, "só com palavra-chave encontrada", portal, fonte, status e relevância — o "resultado" do que os conectores
/// descobriram, para revisão humana. Padrão é "futuros": a maior parte da base é histórico.
/// </summary>
public class OportunidadesModel(ComprasMonitorDbContext db) : PageModel
{
    public List<Opportunity> Oportunidades { get; set; } = [];
    public int Total { get; set; }

    public string? Portal { get; set; }
    public OpportunitySourceType? SourceType { get; set; }
    public string? Status { get; set; }
    public int MinScore { get; set; }
    public OpportunityPeriod Periodo { get; set; }
    public string? Busca { get; set; }
    public bool ComPalavraChave { get; set; }

    public List<string> StatusDisponiveis { get; set; } = [];

    public async Task OnGetAsync(
        string? portal, OpportunitySourceType? sourceType, string? status, int minScore = 0,
        OpportunityPeriod periodo = OpportunityPeriod.Futuros, string? busca = null, bool comPalavraChave = false)
    {
        ComPalavraChave = comPalavraChave;
        Periodo = periodo;
        Busca = string.IsNullOrWhiteSpace(busca) ? null : busca.Trim();
        Portal = string.IsNullOrWhiteSpace(portal) ? null : portal;
        SourceType = sourceType;
        Status = string.IsNullOrWhiteSpace(status) ? null : status;
        MinScore = minScore;

        // Status é texto livre por portal (cada um usa seus próprios rótulos — ver Opportunity.Status),
        // então o filtro lista o que existe de fato na base em vez de um enum fixo.
        StatusDisponiveis = await db.Opportunities
            .Where(o => o.Status != null)
            .Select(o => o.Status!)
            .Distinct()
            .OrderBy(s => s)
            .ToListAsync();

        var query = db.Opportunities.Include(o => o.KeywordHits).AsQueryable()
            .ByPeriod(Periodo, DateTimeOffset.UtcNow)
            .BySearch(Busca)
            .ByKeywordHit(ComPalavraChave);

        if (Portal is not null)
            query = query.Where(o => o.Portal == Portal);
        if (SourceType is not null)
            query = query.Where(o => o.SourceType == SourceType);
        if (Status is not null)
            query = query.Where(o => o.Status == Status);
        if (MinScore > 0)
            query = query.Where(o => o.RelevanceScore >= MinScore);

        Total = await query.CountAsync();
        Oportunidades = await query
            .OrderByDescending(o => o.RelevanceScore)
            .ThenByDescending(o => o.LastSeenAt)
            .Take(100)
            .ToListAsync();
    }
}
