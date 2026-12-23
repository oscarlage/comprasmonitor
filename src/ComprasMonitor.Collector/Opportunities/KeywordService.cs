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
/// <para>
/// As palavras são por empresa, mas o conector varre o portal uma vez só para todas: a coleta
/// usa a <b>união</b> das palavras das empresas reais (sem o modelo, CompanyId nulo, e sem as
/// empresas de demonstração). Mesma palavra em mais de uma empresa: vale a de inclusão de maior
/// peso, com os aliases e escopos somados — o critério mais amplo, para que nenhuma empresa
/// perca o que pediu. A pontuação por empresa é feita na retenção, não aqui.
/// </para>
/// </summary>
public sealed class KeywordService(ComprasMonitorDbContext db)
{
    public async Task<IReadOnlyList<EffectiveKeyword>> GetEffectiveKeywordsAsync(string connectorId, CancellationToken cancellationToken)
    {
        // Varredura de leitura: caminho autorizado de IgnoreQueryFilters (nada é gravado).
        var rows = await db.ConnectorKeywords.IgnoreQueryFilters()
            .Include(k => k.Aliases)
            .Where(k => k.Active && k.CompanyId != null && (k.ConnectorId == null || k.ConnectorId == connectorId))
            .Where(k => db.Companies.Any(c => c.Id == k.CompanyId && c.DemoOfCompanyId == null))
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        return Efetivas(rows);
    }

    /// <summary>Por empresa, a específica do conector sobrescreve a global; entre empresas,
    /// une pelo texto normalizado.</summary>
    public static IReadOnlyList<EffectiveKeyword> Efetivas(IEnumerable<ConnectorKeyword> rows)
    {
        var porEmpresa = rows
            .GroupBy(k => k.CompanyId)
            .SelectMany(g =>
            {
                var byNormalized = new Dictionary<string, ConnectorKeyword>();
                foreach (var row in g.OrderBy(k => k.ConnectorId == null ? 0 : 1).ThenBy(k => k.Id))
                    byNormalized[row.NormalizedKeyword] = row;
                return byNormalized.Values;
            });

        return porEmpresa
            .GroupBy(k => k.NormalizedKeyword)
            .Select(Unir)
            .OrderBy(k => k.NormalizedKeyword, StringComparer.Ordinal)
            .ToList();
    }

    private static EffectiveKeyword Unir(IGrouping<string, ConnectorKeyword> grupo)
    {
        var vencedora = grupo
            .OrderBy(k => k.KeywordType == KeywordType.Exclude ? 0 : 1)
            .ThenBy(k => k.Weight)
            .ThenBy(k => k.Id)
            .Last();
        var mesmas = grupo.Where(k => (k.KeywordType == KeywordType.Exclude) == (vencedora.KeywordType == KeywordType.Exclude)).ToList();

        return new EffectiveKeyword(
            vencedora.Id,
            vencedora.Keyword,
            vencedora.NormalizedKeyword,
            vencedora.KeywordType,
            vencedora.MatchType,
            vencedora.Weight,
            mesmas.Any(k => k.SearchRemote),
            mesmas.Any(k => k.ClassifyLocal),
            mesmas.Any(k => k.ScopeObject),
            mesmas.Any(k => k.ScopeTitle),
            mesmas.Any(k => k.ScopeDescription),
            mesmas.Any(k => k.ScopeItems),
            mesmas.Any(k => k.ScopeDocuments),
            mesmas.SelectMany(k => k.Aliases).Where(a => a.Active).Select(a => a.NormalizedAlias).Distinct().Order(StringComparer.Ordinal).ToList())
        {
            // Critério mais amplo entre empresas, como no resto da união: confirmações somadas,
            // descarte só do que todas descartam, exigência só se todas exigem.
            ContextoConfirma = mesmas.SelectMany(k => TermosContexto(k.ContextoConfirma)).Distinct().Order(StringComparer.Ordinal).ToList(),
            ContextoDescarta = mesmas.Select(k => TermosContexto(k.ContextoDescarta).ToHashSet())
                .Aggregate((a, b) => { a.IntersectWith(b); return a; }).Order(StringComparer.Ordinal).ToList(),
            ExigeContexto = mesmas.All(k => k.ExigeContexto),
        };
    }

    /// <summary>Texto livre do cadastro (vírgula ou linha) → termos normalizados.</summary>
    public static IEnumerable<string> TermosContexto(string? raw) =>
        (raw ?? "").Split([',', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(KeywordNormalizer.Normalize).Where(t => t.Length > 0).Distinct();
}
