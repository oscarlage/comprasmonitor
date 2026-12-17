namespace ComprasMonitor.Domain.Entities;

/// <summary>Oportunidade forte já enviada no resumo por e-mail a um destinatário — o que define
/// "novas" nos envios seguintes do dia. Por destinatário (cada um tem seus filtros e seu ritmo)
/// e por empresa (RLS).</summary>
public sealed class OpportunityDigestEnvio
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid DestinatarioId { get; set; }
    public ResumoDestinatario? Destinatario { get; set; }
    public Guid OpportunityId { get; set; }
    public Opportunity? Opportunity { get; set; }
    public DateTimeOffset EnviadoEm { get; set; }
}
