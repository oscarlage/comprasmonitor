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
            // Participação desfeita antes de chegar ao LicitaCore (acompanhamento Cancelado) devolve a oportunidade à fila,
            // mesmo com o processo interno ainda existindo; sem o envio ao LicitaCore ligado, não há acompanhamento e nada muda.
            .Where(o => !db.ProcessSources.Any(ps => ps.Portal == o.Portal && ps.ExternalProcessId == o.ExternalId
                && !db.AcompanhamentosLicitaCore.Any(a => a.ProcessId == ps.ProcessId && a.EnvioCriacao == SituacaoEnvioCriacao.Cancelado)))
            .Where(o => !db.OpportunityDecisions.Any(d => d.OpportunityId == o.Id));
}
