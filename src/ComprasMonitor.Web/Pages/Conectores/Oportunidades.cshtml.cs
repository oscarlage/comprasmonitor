using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Conectores;

/// <summary>
/// Lista as oportunidades apuradas pelos conectores (FIEMG/FIEB), com filtro por portal, fonte
/// e relevância — o "resultado" do que os conectores descobriram, para revisão humana.
/// </summary>
public class OportunidadesModel(ComprasMonitorDbContext db) : PageModel
{
    public List<Opportunity> Oportunidades { get; set; } = [];
    public int Total { get; set; }

    public string? Portal { get; set; }
    public OpportunitySourceType? SourceType { get; set; }
    public int MinScore { get; set; }

    public async Task OnGetAsync(string? portal, OpportunitySourceType? sourceType, int minScore = 0)
    {
        Portal = string.IsNullOrWhiteSpace(portal) ? null : portal;
        SourceType = sourceType;
        MinScore = minScore;

        var query = db.Opportunities.Include(o => o.KeywordHits).AsQueryable();

        if (Portal is not null)
            query = query.Where(o => o.Portal == Portal);
        if (SourceType is not null)
            query = query.Where(o => o.SourceType == SourceType);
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
