namespace ComprasMonitor.Domain.Entities;

public enum OpportunitySourceType
{
    Processo,
    Cotacao,
    Chamamento,
    Rfi,
    Outro
}

/// <summary>Esfera do órgão comprador — informada pelo PNCP (orgaoEntidade.esferaId); nula nos
/// murais das federações, que não são órgãos públicos.</summary>
public enum OpportunitySphere
{
    Federal,
    Estadual,
    Municipal,
    Distrital
}

public enum RelevanceLevel
{
    Baixa,
    Analisar,
    Alta,
    MuitoAlta
}

/// <summary>
/// Oportunidade normalizada, independente de portal — resultado da descoberta/coleta de um
/// <see cref="Connectors.IOpportunityConnector"/> depois de passar pelo RelevanceEngine. Global
/// (sem CompanyId): é dado público do portal, igual para todas as empresas, diferente de
/// <see cref="Process"/> (que representa o certame que uma empresa específica decidiu monitorar).
/// Chave de deduplicação: (Portal, SourceType, ExternalId) — nunca só o número do processo, já
/// que portais diferentes podem reusar numeração (ver docs do spec de conectores).
/// </summary>
public sealed class Opportunity
{
    public Guid Id { get; set; }

    public string Portal { get; set; } = null!;
    public string Connector { get; set; } = null!;
    public OpportunitySourceType SourceType { get; set; }
    public string ExternalId { get; set; } = null!;

    public string? ProcessNumber { get; set; }
    public string? Title { get; set; }
    public string? Object { get; set; }
    public string? Description { get; set; }
    public string? BuyerEntity { get; set; }
    public string? BuyerUnit { get; set; }
    public OpportunitySphere? Sphere { get; set; }
    /// <summary>UF do órgão (PNCP) ou do portal estadual (federações — ver PortalIds.UfDoPortal).</summary>
    public string? Uf { get; set; }
    /// <summary>Município do órgão — só o PNCP informa.</summary>
    public string? City { get; set; }
    public string? Modality { get; set; }
    public string? ProcessType { get; set; }
    public string? Status { get; set; }

    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? ProposalStartAt { get; set; }
    public DateTimeOffset? ProposalEndAt { get; set; }
    public DateTimeOffset? SessionAt { get; set; }

    public string? SourceUrl { get; set; }
    public string? DetailUrl { get; set; }

    public DateTimeOffset CapturedAt { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Hash do payload bruto da listagem, usado pelo ChangeDetector para saber se algo
    /// mudou sem comparar campo a campo.</summary>
    public string? RawHash { get; set; }

    /// <summary>Hash do conteúdo relevante para classificação (objeto+descrição+itens), usado
    /// para decidir se o score precisa ser recalculado.</summary>
    public string? ContentHash { get; set; }

    public int RelevanceScore { get; set; }
    public RelevanceLevel RelevanceLevel { get; set; }

    /// <summary>Palavra-chave que disparou a descoberta/triagem inicial — rastreabilidade
    /// (ver spec "registrar qual regra disparou a coleta").</summary>
    public string? DiscoveryKeyword { get; set; }

    /// <summary>REMOTE_SEARCH | LOCAL_FILTER — como esta oportunidade foi encontrada.</summary>
    public string? DiscoveryMethod { get; set; }

    /// <summary>Já teve o detalhe (itens/documentos) coletado ao menos uma vez.</summary>
    public bool DetailFetched { get; set; }

    public ICollection<OpportunityItem> Items { get; set; } = new List<OpportunityItem>();
    public ICollection<OpportunityDocument> Documents { get; set; } = new List<OpportunityDocument>();
    public ICollection<OpportunityKeywordHit> KeywordHits { get; set; } = new List<OpportunityKeywordHit>();
    public ICollection<OpportunityChangeEvent> ChangeEvents { get; set; } = new List<OpportunityChangeEvent>();
}
