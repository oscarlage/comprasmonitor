namespace ComprasMonitor.Domain.Entities;

public enum AgendaEventoStatus
{
    Agendado,
    Reagendado,
    Realizado,
    Cancelado,
}

/// <summary>Tipos de evento de agenda conhecidos. Só um implementado por ora — os demais do
/// motor de eventos (seção 14 do documento de arquitetura) esperam exemplo real de texto do
/// portal antes de ganhar extração própria. String livre, não enum: cresce sem migration.</summary>
public static class AgendaEventoTipos
{
    public const string SessionReopening = "SESSION_REOPENING";

    /// <summary>Evento criado manualmente pelo usuário, sem mensagem de origem.</summary>
    public const string Manual = "MANUAL";
}

/// <summary>
/// Evento de agenda de um processo — extraído automaticamente de uma mensagem do chat (ver
/// SessaoEventoExtractor, <see cref="OrigemMensagemId"/> preenchido) ou criado manualmente
/// pelo usuário (<see cref="OrigemMensagemId"/> nulo, <see cref="TrechoOriginal"/> guarda a
/// descrição digitada). Nunca apagado ao ser reagendado — o registro antigo vira
/// <see cref="AgendaEventoStatus.Reagendado"/> e aponta para o novo via
/// <see cref="SubstituidoPorId"/>, preservando o histórico.
/// </summary>
public sealed class AgendaEvento
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    public required string Tipo { get; set; }
    public DateTimeOffset DataHoraEvento { get; set; }
    public required string TrechoOriginal { get; set; }

    /// <summary>Nulo para eventos criados manualmente.</summary>
    public Guid? OrigemMensagemId { get; set; }
    public Message? OrigemMensagem { get; set; }

    /// <summary>Preenchido quando o evento foi criado manualmente (não pela detecção
    /// automática) — quem criou.</summary>
    public Guid? CriadoPorUserId { get; set; }
    public User? CriadoPorUser { get; set; }

    public AgendaEventoStatus Status { get; set; }
    public Guid? SubstituidoPorId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
