using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Domain.Connectors;

/// <summary>
/// Palavra-chave já resolvida (global + específica do conector, com override de peso aplicado)
/// pronta para uso pelo RelevanceEngine e, opcionalmente, pelo conector para pesquisa remota.
/// Produzida por KeywordService.GetEffectiveKeywordsAsync — nunca construída à mão em código de
/// conector.
/// </summary>
public sealed record EffectiveKeyword(
    Guid Id,
    string Keyword,
    string NormalizedKeyword,
    KeywordType KeywordType,
    KeywordMatchType MatchType,
    int Weight,
    bool SearchRemote,
    bool ClassifyLocal,
    bool ScopeObject,
    bool ScopeTitle,
    bool ScopeDescription,
    bool ScopeItems,
    bool ScopeDocuments,
    IReadOnlyList<string> NormalizedAliases);
