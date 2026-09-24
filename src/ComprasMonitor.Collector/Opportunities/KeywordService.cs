using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector.Opportunities;

/// <summary>
/// Resolve as palavras-chave efetivas de um conector: globais (ConnectorId nulo) + específicas
/// do conector, com a específica sobrescrevendo a global de mesmo texto normalizado (nunca as
/// duas contando ao mesmo tempo). Nenhum conector deve montar sua própria lista de palavras —
/// sempre via este serviço (ver spec "palavras não podem ser hardcoded").
/// </summary>
public sealed class KeywordService(ComprasMonitorDbContext db)
{
    public async Task<IReadOnlyList<EffectiveKeyword>> GetEffectiveKeywordsAsync(string connectorId, CancellationToken cancellationToken)
    {
        var rows = await db.ConnectorKeywords
            .Include(k => k.Aliases)
            .Where(k => k.Active && (k.ConnectorId == null || k.ConnectorId == connectorId))
            .OrderBy(k => k.ConnectorId == null ? 0 : 1) // global primeiro; específica processada depois sobrescreve
            .ToListAsync(cancellationToken);

        var byNormalized = new Dictionary<string, ConnectorKeyword>();
        foreach (var row in rows)
            byNormalized[row.NormalizedKeyword] = row;

        return byNormalized.Values.Select(ToEffective).ToList();
    }

    private static EffectiveKeyword ToEffective(ConnectorKeyword keyword) => new(
        keyword.Id,
        keyword.Keyword,
        keyword.NormalizedKeyword,
        keyword.KeywordType,
        keyword.MatchType,
        keyword.Weight,
        keyword.SearchRemote,
        keyword.ClassifyLocal,
        keyword.ScopeObject,
        keyword.ScopeTitle,
        keyword.ScopeDescription,
        keyword.ScopeItems,
        keyword.ScopeDocuments,
        keyword.Aliases.Where(a => a.Active).Select(a => a.NormalizedAlias).ToList());
}
