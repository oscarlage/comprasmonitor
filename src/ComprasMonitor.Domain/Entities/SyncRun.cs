namespace ComprasMonitor.Domain.Entities;

public enum SyncRunStatus
{
    Running,
    Succeeded,
    Failed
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
}
