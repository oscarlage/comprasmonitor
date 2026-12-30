namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Grupo, item avulso ou item dentro de grupo. `Numero` é assinado: grupos são
/// negativos e o último grupo é sempre -1 (NÃO é um coringa "todos os itens" —
/// ver seção 3 de COMPRASGOV_API_MAPEADA.md, hipótese refutada).
/// </summary>
public sealed class ProcessItem
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    /// <summary>Negativo = grupo, positivo = item (avulso ou dentro de grupo).</summary>
    public int Numero { get; set; }

    /// <summary>"G" (grupo) | "I" (item avulso) | "S" (item dentro de grupo).</summary>
    public required string Tipo { get; set; }

    /// <summary>"G1".."Gn" | "19", "20"... | "1".."n" dentro do grupo.</summary>
    public required string Identificador { get; set; }

    /// <summary>FK ao grupo (ProcessItem com Tipo="G") quando Tipo="S".</summary>
    public Guid? ParentItemId { get; set; }
    public ProcessItem? ParentItem { get; set; }

    public string? Descricao { get; set; }
    public string? DescricaoDetalhada { get; set; }

    /// <summary>Código bruto: M=material, S=serviço.</summary>
    public string? TipoItemCatalogo { get; set; }

    /// <summary>Código bruto do portal. Nunca enum — ver seção 6.1.</summary>
    public string? Situacao { get; set; }

    /// <summary>Código bruto do portal. Nunca enum — ver seção 6.2.</summary>
    public string? Fase { get; set; }

    public bool Homologado { get; set; }
    public bool JulgHabEncerrada { get; set; }
    public string? SituacaoEnvioResultado { get; set; }
    public int? NumeroSessaoJulgHab { get; set; }

    public bool PossuiDiligenciaFinalizada { get; set; }
    public bool PossuiOrcamentoSigiloso { get; set; }
    public bool ExigenciaConteudoNacional { get; set; }
    public bool ParticipacaoExclusivaMeEpp { get; set; }

    /// <summary>Código bruto do portal. Nunca enum — ver seção 6.4.</summary>
    public string? TipoTratamentoDiferenciadoMeEpp { get; set; }

    public bool UtilizaMargemPreferencia { get; set; }
    /// <summary>Código bruto: 1=CIIA-PAC, 2=CICS. Nulo quando o portal não informa.</summary>
    public string? ResolucaoMargemPreferencia { get; set; }

    public bool PriorizarAbertura { get; set; }
    public bool DisputaPorValorUnitario { get; set; }

    /// <summary>Apenas quando Tipo="G".</summary>
    public int? QtdeItensDoGrupo { get; set; }

    public int? QuantidadeSolicitada { get; set; }
    /// <summary>Só em registro de preços (o portal chama de qtdeAceitaSrp / qtdeAdjudicadaSrp).</summary>
    public int? QtdeAceita { get; set; }
    public int? QtdeAdjudicada { get; set; }

    public string? UnidadeFornecimento { get; set; }

    public decimal? ValorEstimado { get; set; }
    public decimal? ValorEstimadoUnitario { get; set; }
    public decimal? ValorEstimadoTotal { get; set; }

    /// <summary>Código bruto: "P" observado. Regra de incremento do certame.</summary>
    public string? TipoVariacaoMinimaEntreLances { get; set; }
    public decimal? VariacaoMinimaEntreLances { get; set; }

    public required string ContentHash { get; set; }
    public required string ParserVersion { get; set; }
    public DateTimeOffset CollectedAt { get; set; }

    public ICollection<ProcessItem> Children { get; set; } = new List<ProcessItem>();
    public ICollection<Proposal> Proposals { get; set; } = new List<Proposal>();
}
