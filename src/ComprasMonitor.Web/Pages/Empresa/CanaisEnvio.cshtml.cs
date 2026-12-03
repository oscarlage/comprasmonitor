using System.ComponentModel.DataAnnotations;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Empresa;

/// <summary>
/// Credenciais de ENVIO por empresa (SMTP/Telegram/WhatsApp) — diferente de
/// Usuarios/MeusCanais, que guarda o endereço de DESTINO de cada usuário. Nenhum envio real
/// acontece ainda (sem EmailSender/TelegramSender/WhatsAppSender implementados) — esta tela
/// só guarda a configuração, pronta para quando o envio for implementado.
///
/// Segredos nunca voltam para a tela: um campo de senha/token deixado em branco no submit
/// mantém o valor já salvo (protegido via Data Protection, nunca texto puro no banco).
/// </summary>
public class CanaisEnvioModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, IDataProtectionProvider dataProtectionProvider) : PageModel
{
    private readonly IDataProtector _protector = dataProtectionProvider.CreateProtector("ComprasMonitor.CompanyNotificationSettings.v1");

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool SmtpConfigurado { get; private set; }
    public bool TelegramConfigurado { get; private set; }
    public bool WhatsAppConfigurado { get; private set; }
    public string? StatusMessage { get; set; }

    public async Task OnGetAsync()
    {
        var settings = await db.CompanyNotificationSettings.FirstOrDefaultAsync(s => s.CompanyId == currentCompany.CompanyId);
        CarregarInput(settings);
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            var atual = await db.CompanyNotificationSettings.FirstOrDefaultAsync(s => s.CompanyId == currentCompany.CompanyId);
            CarregarInput(atual, manterInputSubmetido: true);
            return Page();
        }

        var settings = await db.CompanyNotificationSettings.FirstOrDefaultAsync(s => s.CompanyId == currentCompany.CompanyId);
        if (settings is null)
        {
            settings = new CompanyNotificationSettings { Id = Guid.NewGuid(), CompanyId = currentCompany.CompanyId };
            db.CompanyNotificationSettings.Add(settings);
        }

        settings.SmtpHost = string.IsNullOrWhiteSpace(Input.SmtpHost) ? null : Input.SmtpHost.Trim();
        settings.SmtpPorta = Input.SmtpPorta;
        settings.SmtpUsuario = string.IsNullOrWhiteSpace(Input.SmtpUsuario) ? null : Input.SmtpUsuario.Trim();
        settings.SmtpRemetente = string.IsNullOrWhiteSpace(Input.SmtpRemetente) ? null : Input.SmtpRemetente.Trim();
        settings.SmtpUsarSsl = Input.SmtpUsarSsl;
        if (!string.IsNullOrEmpty(Input.SmtpSenha))
            settings.SmtpSenhaProtegida = _protector.Protect(Input.SmtpSenha);

        settings.TelegramBotUsuario = string.IsNullOrWhiteSpace(Input.TelegramBotUsuario) ? null : Input.TelegramBotUsuario.Trim();
        if (!string.IsNullOrEmpty(Input.TelegramBotToken))
            settings.TelegramBotTokenProtegido = _protector.Protect(Input.TelegramBotToken);

        settings.WhatsAppPhoneNumberId = string.IsNullOrWhiteSpace(Input.WhatsAppPhoneNumberId) ? null : Input.WhatsAppPhoneNumberId.Trim();
        settings.WhatsAppBusinessAccountId = string.IsNullOrWhiteSpace(Input.WhatsAppBusinessAccountId) ? null : Input.WhatsAppBusinessAccountId.Trim();
        if (!string.IsNullOrEmpty(Input.WhatsAppAccessToken))
            settings.WhatsAppAccessTokenProtegido = _protector.Protect(Input.WhatsAppAccessToken);

        settings.AtualizadoEm = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        StatusMessage = "Configurações salvas.";
        CarregarInput(settings);
        return Page();
    }

    private void CarregarInput(CompanyNotificationSettings? settings, bool manterInputSubmetido = false)
    {
        SmtpConfigurado = settings?.SmtpHost is not null && settings.SmtpSenhaProtegida is not null;
        TelegramConfigurado = settings?.TelegramBotTokenProtegido is not null;
        WhatsAppConfigurado = settings?.WhatsAppAccessTokenProtegido is not null;

        if (manterInputSubmetido || settings is null)
            return;

        Input = new InputModel
        {
            SmtpHost = settings.SmtpHost,
            SmtpPorta = settings.SmtpPorta,
            SmtpUsuario = settings.SmtpUsuario,
            SmtpRemetente = settings.SmtpRemetente,
            SmtpUsarSsl = settings.SmtpUsarSsl,
            TelegramBotUsuario = settings.TelegramBotUsuario,
            WhatsAppPhoneNumberId = settings.WhatsAppPhoneNumberId,
            WhatsAppBusinessAccountId = settings.WhatsAppBusinessAccountId,
        };
    }

    public sealed class InputModel
    {
        [Display(Name = "Servidor SMTP")]
        public string? SmtpHost { get; set; }

        [Display(Name = "Porta")]
        public int? SmtpPorta { get; set; } = 587;

        [Display(Name = "Usuário")]
        public string? SmtpUsuario { get; set; }

        [Display(Name = "Senha")]
        [DataType(DataType.Password)]
        public string? SmtpSenha { get; set; }

        [Display(Name = "Remetente (e-mail que aparece para quem recebe)")]
        [EmailAddress(ErrorMessage = "E-mail inválido.")]
        public string? SmtpRemetente { get; set; }

        [Display(Name = "Usar SSL/TLS")]
        public bool SmtpUsarSsl { get; set; } = true;

        [Display(Name = "Usuário do bot (@nome, só para referência)")]
        public string? TelegramBotUsuario { get; set; }

        [Display(Name = "Token do bot")]
        [DataType(DataType.Password)]
        public string? TelegramBotToken { get; set; }

        [Display(Name = "Phone Number ID")]
        public string? WhatsAppPhoneNumberId { get; set; }

        [Display(Name = "Business Account ID")]
        public string? WhatsAppBusinessAccountId { get; set; }

        [Display(Name = "Access Token")]
        [DataType(DataType.Password)]
        public string? WhatsAppAccessToken { get; set; }
    }
}
