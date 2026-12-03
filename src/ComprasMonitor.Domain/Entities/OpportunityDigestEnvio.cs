namespace ComprasMonitor.Domain.Entities;

/// <summary>Oportunidade forte já enviada no resumo por e-mail de uma empresa — o que define
/// "novas" nos envios das 12h e 16h. Por empresa (RLS).</summary>
public sealed class OpportunityDigestEnvio
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid OpportunityId { get; set; }
    public Opportunity? Opportunity { get; set; }
    public DateTimeOffset EnviadoEm { get; set; }
}
