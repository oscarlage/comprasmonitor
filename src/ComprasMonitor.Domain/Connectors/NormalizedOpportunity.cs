using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Domain.Connectors;

public sealed record NormalizedItem(int Number, string Description, decimal? Quantity, string? Unit);

public sealed record NormalizedDocument(string Name, string? DocumentType, string Url, DateTimeOffset? PublishedAt);

/// <summary>
/// Saída de um <see cref="IOpportunityConnector"/> antes de virar <see cref="Opportunity"/> —
/// ainda sem Id de banco, hash ou score. O upsert/dedup/relevância ficam a cargo do núcleo
/// (OpportunitySyncService/RelevanceEngine), nunca do conector.
/// </summary>
public sealed record NormalizedOpportunity
{
    public required string Portal { get; init; }
    public required string Connector { get; init; }
    public required OpportunitySourceType SourceType { get; init; }
    public required string ExternalId { get; init; }

    public string? ProcessNumber { get; init; }
    public string? Title { get; init; }
    public string? Object { get; init; }
    public string? Description { get; init; }
    public string? BuyerEntity { get; init; }
    public string? BuyerUnit { get; init; }
    public OpportunitySphere? Sphere { get; init; }
    public string? Uf { get; init; }
    public string? City { get; init; }
    public string? Modality { get; init; }
    public string? ProcessType { get; init; }
    public string? Status { get; init; }

    public DateTimeOffset? PublishedAt { get; init; }
    public DateTimeOffset? ProposalStartAt { get; init; }
    public DateTimeOffset? ProposalEndAt { get; init; }
    public DateTimeOffset? SessionAt { get; init; }

    public string? SourceUrl { get; init; }
    public string? DetailUrl { get; init; }

    public string? DiscoveryKeyword { get; init; }
    public string? DiscoveryMethod { get; init; }

    public IReadOnlyList<NormalizedItem> Items { get; init; } = [];
    public IReadOnlyList<NormalizedDocument> Documents { get; init; } = [];
}
