namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Mensagem do chat do certame. Append-only, dedup por <see cref="ChaveMensagemOrigem"/>.
/// `DataHoraPortal` não declara fuso — assume-se America/Sao_Paulo (ver seção 5.3
/// de COMPRASGOV_API_MAPEADA.md). `IdentificadorDestinatario` é o campo que separa
/// convocação dirigida à empresa de convocação de concorrente.
/// </summary>
public sealed class Message
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    /// <summary>UUID — chave natural para dedup.</summary>
    public required Guid ChaveMensagemOrigem { get; set; }

    public string? IdentificadorItem { get; set; }
    public required string Texto { get; set; }

    /// <summary>Código bruto do portal. Nunca enum — ver seção 6.7.</summary>
    public string? Categoria { get; set; }

    /// <summary>Código bruto do portal. Nunca enum — ver seção 6.8.</summary>
    public string? TipoRemetente { get; set; }

    public string? IdentificadorRemetente { get; set; }

    /// <summary>CNPJ alvo, quando a mensagem é dirigida.</summary>
    public string? IdentificadorDestinatario { get; set; }

    /// <summary>Instante UTC; a hora sem fuso do portal é interpretada em America/Sao_Paulo.</summary>
    public DateTime DataHoraPortal { get; set; }

    public DateTimeOffset CollectedAt { get; set; }
    public Guid? RawRequestId { get; set; }
}
