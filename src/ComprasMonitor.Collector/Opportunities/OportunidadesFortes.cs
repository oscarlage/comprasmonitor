using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;

namespace ComprasMonitor.Collector.Opportunities;

/// <summary>Regra única das oportunidades fortes "a decidir" — usada pela aba Fortes e pelo
/// resumo por e-mail, para os dois nunca divergirem.</summary>
public static class OportunidadesFortes
{
    /// <summary>Relevância ≥ AlertThreshold, ainda abertas, que a empresa do contexto não
    /// transformou em processo nem decidiu (ProcessSources e OpportunityDecisions são filtrados
    /// pela empresa atual — query filter + RLS).</summary>
    public static IQueryable<Opportunity> Pendentes(this IQueryable<Opportunity> query, ComprasMonitorDbContext db, DateTimeOffset now) =>
        query
            .Where(o => o.RelevanceScore >= OpportunitySyncService.AlertThreshold)
            .ByPeriod(OpportunityPeriod.Futuros, now)
            .Where(o => !db.ProcessSources.Any(ps => ps.Portal == o.Portal && ps.ExternalProcessId == o.ExternalId))
            .Where(o => !db.OpportunityDecisions.Any(d => d.OpportunityId == o.Id));
}
