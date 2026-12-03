namespace ComprasMonitor.Domain.Entities;

public enum KeywordHitSection
{
    Object,
    Description,
    Item,
    Lot,
    Document,
    DocumentTitle,
    History,
    Clarification,
    Other
}

/// <summary>
/// Rastro de onde uma palavra-chave foi encontrada numa oportunidade — sustenta a UI mostrar
/// "Access Point — OBJETO", "Switch PoE+ — ITEM 01" etc. (ver spec "registrar onde a palavra
/// foi encontrada").
/// </summary>
public sealed class OpportunityKeywordHit
{
    public Guid Id { get; set; }
    public Guid OpportunityId { get; set; }
    public Opportunity? Opportunity { get; set; }

    /// <summary>Nulo se a palavra que bateu já foi removida/alterada depois do hit.</summary>
    public Guid? ConnectorKeywordId { get; set; }
    public ConnectorKeyword? ConnectorKeyword { get; set; }

    public string Keyword { get; set; } = null!;
    public string NormalizedKeyword { get; set; } = null!;
    public KeywordHitSection SourceSection { get; set; }
    public string? SourceReference { get; set; }
    public int Weight { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
