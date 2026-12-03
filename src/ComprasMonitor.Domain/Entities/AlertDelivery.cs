namespace ComprasMonitor.Domain.Entities;

public enum AlertDeliveryStatus
{
    Pendente,
    Enviado,
    Entregue,
    Falhou,
    Reconhecido
}

/// <summary>
/// Uma tentativa de entrega de um alerta a um usuário por um canal específico.
/// `TokenReconhecimento` sustenta o endpoint público de "ciente" (GET /ack/{token}),
/// sem exigir login — o vendedor pode estar no celular.
/// </summary>
public sealed class AlertDelivery
{
    public Guid Id { get; set; }
    public Guid AlertId { get; set; }
    public Alert? Alert { get; set; }

    public Guid UserId { get; set; }
    public User? User { get; set; }

    public Guid ChannelId { get; set; }
    public NotificationChannel? Channel { get; set; }

    public NotificationChannelType TipoCanal { get; set; }

    /// <summary>Nunca o endereço completo — mascarado para log/exibição.</summary>
    public required string EnderecoMascarado { get; set; }

    public AlertDeliveryStatus Status { get; set; } = AlertDeliveryStatus.Pendente;
    public int Tentativas { get; set; }
    public string? UltimoErro { get; set; }

    public DateTimeOffset? EnviadoEm { get; set; }
    public DateTimeOffset? EntregueEm { get; set; }
    public DateTimeOffset? ReconhecidoEm { get; set; }
    public DateTimeOffset? EscaladoEm { get; set; }

    /// <summary>Único, de uso único, com expiração — ver seção 8 do módulo de alertas.</summary>
    public required string TokenReconhecimento { get; set; }
}
