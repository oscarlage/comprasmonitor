namespace ComprasMonitor.Domain.Entities;

public enum ConnectorRunStatus
{
    Success,
    Partial,
    Failed,
    Disabled,
    Degraded
}

/// <summary>Log estruturado de uma execução de sincronização de um conector — usado pelo painel
/// de saúde/execuções (ver Pages/Conectores).</summary>
public sealed class ConnectorRunLog
{
    public Guid Id { get; set; }

    /// <summary>Um dos valores de ConnectorIds.</summary>
    public string ConnectorId { get; set; } = null!;

    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public ConnectorRunStatus Status { get; set; }

    public int RecordsScanned { get; set; }
    public int RecordsNew { get; set; }
    public int RecordsUpdated { get; set; }
    public int RecordsUnchanged { get; set; }
    public int RecordsFailed { get; set; }
    /// <summary>Descobertas descartadas por estarem fora da abrangência (CollectionScope).</summary>
    public int RecordsOutOfScope { get; set; }

    public int DocumentsFound { get; set; }
    public int HttpRequests { get; set; }
    public int Retries { get; set; }

    public string? ErrorMessage { get; set; }
}
