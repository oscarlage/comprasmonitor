namespace ComprasMonitor.Domain.Entities;

public enum NotificationChannelType
{
    Telegram,
    Email,
    WhatsApp
}

/// <summary>Onde falar com um usuário. Um usuário pode ter vários canais simultâneos.</summary>
public sealed class NotificationChannel
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public User? User { get; set; }

    public NotificationChannelType Tipo { get; set; }

    /// <summary>chat_id (Telegram) | e-mail | telefone E.164 (WhatsApp).</summary>
    public required string Endereco { get; set; }

    public bool Verificado { get; set; }
    public bool Ativo { get; set; } = true;

    public TimeOnly? SilencioInicio { get; set; }
    public TimeOnly? SilencioFim { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
