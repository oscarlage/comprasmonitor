namespace ComprasMonitor.Collector.Opportunities.Fieb;

/// <summary>Uma linha da tabela de /processos ou /cotacoes, antes de virar NormalizedOpportunity
/// (que exige Portal/Connector/SourceType, resolvidos por quem chama o parser).</summary>
public sealed record FiebListRow(
    string ExternalId,
    string DetailPath,
    string? Number,
    string? Modality,
    string? Status,
    string Object,
    DateTimeOffset? StartAt,
    DateTimeOffset? EndAt);
