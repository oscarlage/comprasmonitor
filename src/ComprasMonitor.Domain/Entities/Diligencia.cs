namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Diligência aberta pelo órgão para um fornecedor num item/grupo (quadro "Diligências" do
/// Compras.gov.br). Os arquivos ficam em <see cref="ParticipacaoAnexo"/>. A data de encerramento
/// não é gravada: a resposta de uma diligência em andamento não traz o campo, e nenhuma encerrada
/// foi vista ainda.
/// </summary>
public sealed class Diligencia
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    /// <summary>Identificador da diligência no portal; chave natural por processo.</summary>
    public long IdOrigem { get; set; }

    /// <summary>Mesmo número de <see cref="ProcessItem.Numero"/> (negativo = grupo).</summary>
    public int ItemNumero { get; set; }

    /// <summary>CNPJ/CPF do fornecedor, como em <see cref="Participant.Identificacao"/>.</summary>
    public required string ParticipanteIdentificacao { get; set; }

    public string? Motivo { get; set; }

    /// <summary>Código bruto. "A" = em andamento (confirmado na tela do portal em 28/12/2026).</summary>
    public string? Situacao { get; set; }

    /// <summary>Código bruto da última convocação de anexos: "E" observado depois do envio.</summary>
    public string? SituacaoUltimaSolicitacaoAnexos { get; set; }

    public DateTimeOffset? CriadaEm { get; set; }
    public DateTimeOffset CollectedAt { get; set; }
}
