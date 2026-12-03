namespace ComprasMonitor.Domain.Entities;

public enum OpportunityChangeEventType
{
    NewOpportunity,
    StatusChanged,
    DateChanged,
    ObjectChanged,
    NewDocument,
    DocumentChanged,
    ItemChanged,
    Suspended,
    Reopened,
    Cancelled,
    Closed
}

/// <summary>
/// Evento de mudança detectado pelo ChangeDetector num ciclo de sync seguinte ao primeiro. Uma
/// oportunidade sem alteração entre ciclos não gera evento nenhum (ver spec "não alertar
/// repetidamente").
/// </summary>
public sealed class OpportunityChangeEvent
{
    public Guid Id { get; set; }
    public Guid OpportunityId { get; set; }
    public Opportunity? Opportunity { get; set; }

    public OpportunityChangeEventType EventType { get; set; }
    public string? Field { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public DateTimeOffset DetectedAt { get; set; }
}
