namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Credenciais de envio por empresa (SMTP, bot do Telegram, WhatsApp) — diferente de
/// <see cref="NotificationChannel"/>, que guarda o ENDEREÇO de destino de cada usuário. Esta
/// entidade guarda o REMETENTE: o que o Monitor usa para enviar, uma vez configurado.
///
/// Segredos (senha SMTP, token do bot, access token do WhatsApp) são protegidos com
/// ASP.NET Core Data Protection antes de persistir — nunca em texto puro no banco. A tela
/// nunca reexibe o segredo salvo; um campo deixado em branco no formulário mantém o valor
/// atual.
///
/// Linha criada sob demanda (não semeada no Signup) — ausência de linha == "nada
/// configurado ainda". WhatsApp pensado para a Cloud API oficial da Meta (ou um BSP
/// homologado como Twilio/Zenvia/360dialog) — nunca um cliente não-oficial tipo
/// Evolution API/Baileys, que viola os termos do WhatsApp e arrisca banimento da conta.
/// </summary>
public sealed class CompanyNotificationSettings
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }

    public string? SmtpHost { get; set; }
    public int? SmtpPorta { get; set; }
    public string? SmtpUsuario { get; set; }
    public string? SmtpSenhaProtegida { get; set; }
    public string? SmtpRemetente { get; set; }
    public bool SmtpUsarSsl { get; set; } = true;

    public string? TelegramBotUsuario { get; set; }
    public string? TelegramBotTokenProtegido { get; set; }

    public string? WhatsAppPhoneNumberId { get; set; }
    public string? WhatsAppBusinessAccountId { get; set; }
    public string? WhatsAppAccessTokenProtegido { get; set; }

    /// <summary>Resumo diário de oportunidades fortes por e-mail (07h lista completa; 12h e 16h
    /// só se houver novas) — ver ResumoFortesBackgroundService. Usa o SMTP acima.</summary>
    public bool ResumoFortesAtivo { get; set; }
    public string[] ResumoFortesEmails { get; set; } = [];
    /// <summary>Endereço do Monitor usado nos links do e-mail (ex.: https://monitor.empresa.com.br).</summary>
    public string? ResumoFortesUrlBase { get; set; }
    /// <summary>Último horário do resumo já processado (UTC) — evita repetir e decide se o próximo
    /// é o primeiro do dia (lista completa).</summary>
    public DateTimeOffset? ResumoFortesUltimoHorario { get; set; }

    public DateTimeOffset AtualizadoEm { get; set; }
}
