namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Item/lote de uma oportunidade. Muito importante para o motor de interesse: o objeto pode
/// dizer só "aquisição de materiais de informática" enquanto os itens contêm os termos que
/// realmente importam (ver RelevanceEngine e KeywordHitSection.Item).
/// </summary>
public sealed class OpportunityItem
{
    public Guid Id { get; set; }
    public Guid OpportunityId { get; set; }
    public Opportunity? Opportunity { get; set; }

    public int Number { get; set; }
    public string Description { get; set; } = null!;
    public decimal? Quantity { get; set; }
    public string? Unit { get; set; }
}
