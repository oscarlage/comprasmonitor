namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Um alerta gerado pelo motor de eventos (ainda não implementado nesta mudança).
/// `DedupKey` é a defesa contra o coletor relendo o mesmo dado a cada sincronização —
/// ver UNIQUE (CompanyId, DedupKey).
/// </summary>
public sealed class Alert
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }

    /// <summary>Nulo em alertas que não pertencem a um processo monitorado — hoje, só
    /// `oportunidade_relevante` (ver OpportunityId).</summary>
    public Guid? ProcessId { get; set; }
    public Process? Process { get; set; }

    /// <summary>Oportunidade de conector que originou o alerta (`oportunidade_relevante`).</summary>
    public Guid? OpportunityId { get; set; }
    public Opportunity? Opportunity { get; set; }

    public Guid? ProcessItemId { get; set; }
    public ProcessItem? ProcessItem { get; set; }

    public required string Evento { get; set; }
    public AlertSeverity Severidade { get; set; }

    public required string Titulo { get; set; }
    public required string Corpo { get; set; }

    /// <summary>Extraído do texto de origem, quando possível. NULL não impede o envio.</summary>
    public DateTimeOffset? PrazoEm { get; set; }

    /// <summary>Trecho de onde o prazo foi extraído — sempre exibido junto do prazo interpretado.</summary>
    public string? TrechoOriginal { get; set; }

    /// <summary>"message" | "proposal" | "item" | "informativo" | "opportunity" | "opportunity_batch" (alerta único por coleta; OrigemId = id do lote).</summary>
    public required string OrigemTipo { get; set; }
    public Guid OrigemId { get; set; }

    /// <summary>"{evento}:{process_id}:{origem_id}" — chave de deduplicação (alertas de oportunidade: "{evento}:{opportunity_id}").</summary>
    public required string DedupKey { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<AlertDelivery> Deliveries { get; set; } = new List<AlertDelivery>();
}
