namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Arquivo que um fornecedor enviou para um item/grupo do certame (proposta ajustada,
/// habilitação), como listado no quadro "Anexos" do Compras.gov.br. Guarda nome e horário, não o
/// arquivo. Append-only: anexo excluído no portal continua registrado. Item e fornecedor ficam
/// pelo número/documento da rota, sem FK, porque a lista pode ser capturada antes deles.
/// </summary>
public sealed class ParticipacaoAnexo
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    /// <summary>Mesmo número de <see cref="ProcessItem.Numero"/> (negativo = grupo).</summary>
    public int ItemNumero { get; set; }

    /// <summary>CNPJ/CPF do fornecedor, só dígitos, como em <see cref="Participant.Identificacao"/>.</summary>
    public required string ParticipanteIdentificacao { get; set; }

    /// <summary><see cref="Diligencia.IdOrigem"/> quando o arquivo é de uma diligência; nulo no quadro geral.</summary>
    public long? DiligenciaIdOrigem { get; set; }

    /// <summary>Arquivo que o próprio órgão anexou à diligência, e não o fornecedor.</summary>
    public bool DoOrgao { get; set; }

    public required string Nome { get; set; }

    /// <summary>Horário do envio em UTC. Nulo se o portal não informar ou mudar o formato.</summary>
    public DateTimeOffset? EnviadoEm { get; set; }

    /// <summary>Hash de origem + nome + horário como vieram: o mesmo nome reenviado depois é outro anexo.</summary>
    public required string ContentHash { get; set; }

    public DateTimeOffset CollectedAt { get; set; }
}
