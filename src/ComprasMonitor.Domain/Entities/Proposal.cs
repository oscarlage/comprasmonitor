namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Proposta de um participante para um item/grupo. Ausência de `Classificacao`
/// significa desclassificada; ausência de `Situacao` significa proposta ativa.
/// `MarcaFabricante`/`ModeloVersao` nulos é normal em item de serviço — não é erro.
/// </summary>
public sealed class Proposal
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    public Guid ProcessItemId { get; set; }
    public ProcessItem? ProcessItem { get; set; }

    public Guid ParticipantId { get; set; }
    public Participant? Participant { get; set; }

    public int? QuantidadeOfertada { get; set; }

    /// <summary>Ausente em item de serviço.</summary>
    public string? MarcaFabricante { get; set; }
    public string? ModeloVersao { get; set; }

    public decimal? ValorInicialInformado { get; set; }
    public decimal? ValorInicialUnitario { get; set; }
    public decimal? ValorInicialTotal { get; set; }

    public decimal? ValorFinalInformado { get; set; }
    public decimal? ValorFinalUnitario { get; set; }
    public decimal? ValorFinalTotal { get; set; }

    /// <summary>Negociação com o pregoeiro, posterior aos lances. Nulo = sem negociação conhecida: só
    /// foi visto na área logada do fornecedor (COMPRASGOV_API_MAPEADA.md §4.4).</summary>
    public decimal? ValorNegociadoInformado { get; set; }
    public decimal? ValorNegociadoUnitario { get; set; }
    public decimal? ValorNegociadoTotal { get; set; }

    /// <summary>Total que vale para a proposta: o negociado; sem negociação, o de após os lances.</summary>
    public decimal? TotalVigente => ValorNegociadoTotal ?? ValorFinalTotal;

    /// <summary>Código bruto do portal. Nunca enum — ver seção 6.3. Nulo = proposta ativa.</summary>
    public string? Situacao { get; set; }

    /// <summary>Nulo quando desclassificada.</summary>
    public int? Classificacao { get; set; }

    /// <summary>Texto livre do pregoeiro.</summary>
    public string? MotivoDesclassificacao { get; set; }

    public bool EmpatadoComoMelhorClassificado { get; set; }

    /// <summary>Código bruto do portal. Nunca enum — ver seção 6.6. Só existe em modo Aberto/Fechado.</summary>
    public string? SituacaoFaseFechada { get; set; }

    public string? SituacaoUltimaSolicitacaoAnexos { get; set; }
    public string? SituacaoUltimaDiligencia { get; set; }

    public bool DeclaracaoMeEpp { get; set; }
    public bool DeclaracaoProgramasIntegridade { get; set; }

    /// <summary>Código bruto: N | O (Ouro) | P | B — ver seção 6.5.</summary>
    public string? DeclaracaoEquidadeGenero { get; set; }
    public bool DeclaracaoConteudoNacional { get; set; }

    public required string ContentHash { get; set; }
    public required string ParserVersion { get; set; }
    public DateTimeOffset CollectedAt { get; set; }

    public ICollection<ProposalHistory> History { get; set; } = new List<ProposalHistory>();
}
