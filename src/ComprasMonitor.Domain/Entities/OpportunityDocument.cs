namespace ComprasMonitor.Domain.Entities;

public enum DocumentDownloadStatus
{
    Pending,
    Downloaded,
    Failed,
    Skipped
}

/// <summary>
/// Metadados de um documento/anexo associado a uma oportunidade. Nesta fase só metadados —
/// download/extração de texto/OCR ficam para uma fase futura (fora do escopo desta entrega).
/// </summary>
public sealed class OpportunityDocument
{
    public Guid Id { get; set; }
    public Guid OpportunityId { get; set; }
    public Opportunity? Opportunity { get; set; }

    public string Name { get; set; } = null!;
    public string? DocumentType { get; set; }
    public string Url { get; set; } = null!;
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public string? FileHash { get; set; }
    public DocumentDownloadStatus DownloadStatus { get; set; } = DocumentDownloadStatus.Pending;
}
