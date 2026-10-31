namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Credenciais de uma seção do protocolo 3ip-integracao/1 (billingcore, authcore, supportcore),
/// recebidas no pacote assinado do BillingCore. Global (é a instalação, não uma empresa); o JSON
/// fica protegido por Data Protection — nunca em texto puro nem em log.
/// </summary>
public sealed class IntegracaoConfig
{
    public required string Codigo { get; set; }
    public required string ConfigProtegida { get; set; }
    public DateTimeOffset AtualizadaEm { get; set; }
}

/// <summary>Nonce já usado em pacote de configuração (anti-replay); limpo após 1 dia.</summary>
public sealed class IntegracaoNonce
{
    public required string Nonce { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
}

/// <summary>Evento de provisionamento do BillingCore já aplicado — mesma resposta para o mesmo event_id.</summary>
public sealed class IntegracaoEvento
{
    public required string EventId { get; set; }
    public required string Tipo { get; set; }
    public Guid? CompanyId { get; set; }
    public required string Resultado { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
}

/// <summary>
/// Estado comercial da empresa espelhado do BillingCore: status da assinatura, recursos e os
/// outros produtos do mesmo cliente (<see cref="ProdutosVinculadosJson"/>) — é daí que saem os
/// destinos da entrega de órgãos/contatos (LicitaCore, ARP Mailer). O BillingCore é a autoridade;
/// aqui é só espelho. Uma linha por empresa provisionada pelo BillingCore.
/// </summary>
public sealed class AssinaturaEmpresa
{
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }

    public required string GlobalTenantId { get; set; }
    public string? AuthcoreTenantId { get; set; }
    public string? PlanoCodigo { get; set; }
    /// <summary>pending | active | overdue | suspended | cancelled | expired (vocabulário do BillingCore).</summary>
    public required string Status { get; set; }
    public DateOnly? PagoAte { get; set; }
    public DateOnly? CarenciaAte { get; set; }
    public string[] Recursos { get; set; } = [];
    /// <summary>JSON de <c>produtos_vinculados</c> (lista de {sistema, local_tenant_id, url, origem}).</summary>
    public string ProdutosVinculadosJson { get; set; } = "[]";
    /// <summary>Sistema principal quando o Compras Monitor foi contratado como addon dele (ex.: licitacore).</summary>
    public string? ContratadoComoAddonDe { get; set; }
    public DateTimeOffset AtualizadaEm { get; set; }
}
