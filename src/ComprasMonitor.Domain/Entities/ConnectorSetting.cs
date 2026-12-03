namespace ComprasMonitor.Domain.Entities;

/// <summary>Configuração de agendamento por conector — frequência e liga/desliga
/// administrativos, sem exigir deploy (ver OpportunitySyncBackgroundService).</summary>
public sealed class ConnectorSetting
{
    public Guid Id { get; set; }

    /// <summary>Um dos valores de ConnectorIds. Único.</summary>
    public string ConnectorId { get; set; } = null!;

    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 60;
    public DateTimeOffset? LastRunAt { get; set; }
    public DateTimeOffset? NextRunAt { get; set; }
}
