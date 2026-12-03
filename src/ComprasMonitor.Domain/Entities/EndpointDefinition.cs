namespace ComprasMonitor.Domain.Entities;

public enum EndpointStatus
{
    Hipotese,
    Confirmado,
    Descontinuado
}

/// <summary>Catálogo de endpoints mapeados (confirmados ou hipóteses) — base para o diagnóstico/explorador.</summary>
public sealed class EndpointDefinition
{
    public Guid Id { get; set; }

    public required string Provider { get; set; }
    public required string Name { get; set; }
    public required string Service { get; set; }
    public string? Version { get; set; }
    public required string Method { get; set; }
    public required string PathTemplate { get; set; }
    public string? QueryParams { get; set; }
    public bool AuthRequired { get; set; }
    public string? Description { get; set; }
    public EndpointStatus Status { get; set; } = EndpointStatus.Hipotese;

    public DateTimeOffset DiscoveredAt { get; set; }
    public DateTimeOffset? LastVerifiedAt { get; set; }
}
