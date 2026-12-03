namespace ComprasMonitor.Domain.Entities;

/// <summary>Append-only: só transições de estado da proposta.</summary>
public sealed class ProposalHistory
{
    public Guid Id { get; set; }
    public Guid ProposalId { get; set; }
    public Proposal? Proposal { get; set; }

    public required string ContentHash { get; set; }
    public required string SnapshotJson { get; set; }
    public DateTimeOffset DetectedAt { get; set; }
}
