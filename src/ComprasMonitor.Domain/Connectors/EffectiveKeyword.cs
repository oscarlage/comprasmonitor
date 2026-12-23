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
    IReadOnlyList<string> NormalizedAliases)
{
    /// <summary>Termos normalizados que confirmam a palavra no mesmo trecho (ver ConnectorKeyword.ContextoConfirma).</summary>
    public IReadOnlyList<string> ContextoConfirma { get; init; } = [];
    /// <summary>Termos normalizados que descartam a palavra no mesmo trecho, sem confirmação.</summary>
    public IReadOnlyList<string> ContextoDescarta { get; init; } = [];
    public bool ExigeContexto { get; init; }
}
