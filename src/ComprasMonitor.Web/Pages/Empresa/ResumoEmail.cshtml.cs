using System.Net.Mail;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Empresa;

/// <summary>Configuração do resumo de oportunidades fortes por e-mail (ver ResumoFortes): liga/
/// desliga, destinatários e o endereço do Monitor usado nos links. O envio usa o SMTP de
/// Canais de envio.</summary>
public class ResumoEmailModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, ResumoFortes resumo, ResumoFortesFalhas falhas) : PageModel
{
    [BindProperty] public bool Ativo { get; set; }
    [BindProperty] public string? Emails { get; set; }
    [BindProperty] public string? UrlBase { get; set; }

    public bool SmtpConfigurado { get; private set; }
    public DateTimeOffset? UltimoHorario { get; private set; }
    public int JaEnviadas { get; private set; }
    public ResumoFortesFalhas.Falha? UltimaFalha { get; private set; }

    [TempData] public string? Mensagem { get; set; }
    [TempData] public string? Erro { get; set; }

    public async Task OnGetAsync()
    {
        var s = await db.CompanyNotificationSettings.AsNoTracking().FirstOrDefaultAsync();
        Ativo = s?.ResumoFortesAtivo ?? false;
        Emails = string.Join('\n', s?.ResumoFortesEmails ?? []);
        UrlBase = s?.ResumoFortesUrlBase ?? $"https://{Request.Host}";
        await CarregarStatusAsync(s);
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var emails = (Emails ?? "").Split(['\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var invalidos = emails.Where(e => !MailAddress.TryCreate(e, out _)).ToList();
        if (invalidos.Count > 0)
            ModelState.AddModelError(nameof(Emails), $"E-mail inválido: {string.Join(", ", invalidos)}");
        if (Ativo && emails.Count == 0)
            ModelState.AddModelError(nameof(Emails), "Informe ao menos um destinatário.");
        var url = UrlBase?.Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            ModelState.AddModelError(nameof(UrlBase), "Informe o endereço completo do Monitor, ex.: https://monitor.suaempresa.com.br");

        var s = await db.CompanyNotificationSettings.FirstOrDefaultAsync();
        if (!ModelState.IsValid)
        {
            await CarregarStatusAsync(s);
            return Page();
        }

        if (s is null)
        {
            s = new CompanyNotificationSettings { Id = Guid.NewGuid(), CompanyId = currentCompany.CompanyId };
            db.CompanyNotificationSettings.Add(s);
        }
        s.ResumoFortesAtivo = Ativo;
        s.ResumoFortesEmails = emails.ToArray();
        s.ResumoFortesUrlBase = url;
        s.AtualizadoEm = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        Mensagem = "Configuração salva.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostEnviarAgoraAsync(CancellationToken ct)
    {
        try
        {
            var total = await resumo.EnviarAgoraAsync(ct);
            // Envio manual bem-sucedido prova que o SMTP voltou — o automático não precisa esperar.
            falhas.Limpar(currentCompany.CompanyId);
            Mensagem = $"Resumo enviado com {total} oportunidade(s).";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Erro = $"Não foi possível enviar: {ex.Message}";
        }
        return RedirectToPage();
    }

    private async Task CarregarStatusAsync(CompanyNotificationSettings? s)
    {
        SmtpConfigurado = s?.SmtpHost is not null && s.SmtpRemetente is not null;
        UltimoHorario = s?.ResumoFortesUltimoHorario;
        JaEnviadas = await db.OpportunityDigestEnvios.CountAsync();
        UltimaFalha = falhas.Ultima(currentCompany.CompanyId);
    }
}
