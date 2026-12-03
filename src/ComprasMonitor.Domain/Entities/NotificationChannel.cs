namespace ComprasMonitor.Domain.Entities;

public enum NotificationChannelType
{
    Telegram,
    Email,
    WhatsApp,
    /// <summary>In-app — sustenta o alerta crítico visual/sonoro na própria tela (ver
    /// AlertasEndpoint e wwwroot/js/alertas-criticos.js). Único canal com envio real hoje;
    /// os demais só têm a configuração salva, sem envio de verdade ainda.</summary>
    Sistema,
    /// <summary>Web Push (VAPID) num aparelho — sustenta as notificações do app Android (PWA/TWA).
    /// `Endereco` guarda a inscrição do navegador em JSON (endpoint + chaves); criado pelo próprio
    /// aparelho em /api/push/inscrever, já verificado. Recebe os mesmos alertas que a regra manda
    /// por e-mail (ver AlertEngine). Envio em PushEntregaBackgroundService.</summary>
    Push,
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
