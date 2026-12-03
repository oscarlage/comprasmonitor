namespace ComprasMonitor.Domain.Entities;

public enum SyncRunStatus
{
    Running,
    Succeeded,
    Failed
}

/// <summary>De onde veio a sincronização. String livre (cresce sem migration); nulo nos
/// registros anteriores a 24/09/2026, todos do coletor Playwright.</summary>
public static class SyncRunOrigens
{
    public const string Coletor = "COLETOR";
    public const string ApiOficial = "API_OFICIAL";
    public const string Extensao = "EXTENSAO";
    /// <summary>Conector HTTP do portal de origem (FIEB) — ver ConnectorProcessSyncService.</summary>
    public const string Conector = "CONECTOR";
}

public sealed class SyncRun
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public SyncRunStatus Status { get; set; } = SyncRunStatus.Running;

    public int EndpointsCalled { get; set; }
    public int ItemsFound { get; set; }
    public int ProposalsFound { get; set; }
    public int MessagesNew { get; set; }
    public int InformativosNew { get; set; }
    public string? ErrorMessage { get; set; }
    /// <summary>Ver <see cref="SyncRunOrigens"/>.</summary>
    public string? Origem { get; set; }
}
