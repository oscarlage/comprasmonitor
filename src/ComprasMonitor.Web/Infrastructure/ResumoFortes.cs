using System.Net;
using System.Text;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Resumo das oportunidades fortes por e-mail (configurado em Empresa → Resumo por e-mail).
/// 07h: lista completa das fortes a decidir; 12h e 16h: só se houver fortes que ainda não foram
/// enviadas, e só elas. O primeiro horário processado no dia vale como o das 07h (ex.: o
/// servidor ficou fora até 10h — sai a lista completa às 10h). Horários de Brasília.
/// </summary>
public sealed class ResumoFortes(ComprasMonitorDbContext db, IDataProtectionProvider dataProtection)
{
    public static readonly TimeOnly[] Horarios = [new(7, 0), new(12, 0), new(16, 0)];

    /// <summary>Mesmo propósito usado em Empresa → Canais de envio para proteger a senha.</summary>
    public const string ProtectorPurpose = "ComprasMonitor.CompanyNotificationSettings.v1";

    public sealed record Mensagem(string Assunto, string Html, IReadOnlyList<Guid> Oportunidades);

    /// <summary>Horário que deve ser processado agora (o mais recente já passado hoje que ainda não
    /// foi) e se ele é o primeiro do dia (lista completa). Nulo = nada a fazer.</summary>
    public static (DateTimeOffset Horario, bool Completo)? Devido(DateTimeOffset nowUtc, DateTimeOffset? ultimoUtc)
    {
        var hoje = BrasiliaTime.Date(nowUtc);
        var devido = Horarios
            .Select(h => BrasiliaTime.ToUtc(hoje.ToDateTime(h)))
            .LastOrDefault(h => h <= nowUtc);
        if (devido == default || ultimoUtc >= devido)
            return null;
        var primeiroDoDia = BrasiliaTime.ToUtc(hoje.ToDateTime(Horarios[0]));
        return (devido, ultimoUtc is null || ultimoUtc < primeiroDoDia);
    }

    /// <summary>Processa o horário devido da empresa do contexto: envia (se houver o que enviar),
    /// registra o que foi enviado e marca o horário. Retorna quantas oportunidades foram enviadas.</summary>
    public async Task<int> ExecutarAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        var settings = await db.CompanyNotificationSettings.FirstOrDefaultAsync(ct);
        if (settings is not { ResumoFortesAtivo: true } || Devido(nowUtc, settings.ResumoFortesUltimoHorario) is not { } devido)
            return 0;

        var mensagem = await MontarAsync(settings.ResumoFortesUrlBase, devido.Completo, nowUtc, ct);
        if (mensagem is not null)
        {
            await EnviarAsync(settings, mensagem, ct);
            Registrar(settings.CompanyId, mensagem.Oportunidades, nowUtc);
        }

        settings.ResumoFortesUltimoHorario = devido.Horario;
        await db.SaveChangesAsync(ct);
        return mensagem?.Oportunidades.Count ?? 0;
    }

    /// <summary>Envio manual (botão "Enviar agora"): lista completa, sem mexer no agendamento.</summary>
    public async Task<int> EnviarAgoraAsync(CancellationToken ct)
    {
        var settings = await db.CompanyNotificationSettings.FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Configure o SMTP em Canais de envio.");
        var now = DateTimeOffset.UtcNow;
        var mensagem = await MontarAsync(settings.ResumoFortesUrlBase, completo: true, now, ct)
            ?? throw new InvalidOperationException("Não há oportunidades fortes a decidir agora — nada a enviar.");
        await EnviarAsync(settings, mensagem, ct);
        Registrar(settings.CompanyId, mensagem.Oportunidades, now);
        await db.SaveChangesAsync(ct);
        return mensagem.Oportunidades.Count;
    }

    /// <summary>Nulo quando não há o que enviar (nenhuma forte; ou, fora da lista completa, nenhuma nova).</summary>
    public async Task<Mensagem?> MontarAsync(string? urlBase, bool completo, DateTimeOffset nowUtc, CancellationToken ct)
    {
        var enviadas = (await db.OpportunityDigestEnvios.Select(e => e.OpportunityId).ToListAsync(ct)).ToHashSet();
        var fortes = await db.Opportunities.AsNoTracking().Pendentes(db, nowUtc)
            .OrderByDescending(o => o.RelevanceScore).ThenBy(o => o.SessionAt ?? o.ProposalEndAt)
            .ToListAsync(ct);
        return Montar(fortes, enviadas, urlBase, completo, nowUtc);
    }

    /// <summary>Parte pura de <see cref="MontarAsync"/>: <paramref name="fortes"/> já ordenadas.</summary>
    public static Mensagem? Montar(List<Opportunity> fortes, IReadOnlySet<Guid> enviadas, string? urlBase, bool completo, DateTimeOffset nowUtc)
    {
        var novas = fortes.Where(o => !enviadas.Contains(o.Id)).ToList();
        var lista = completo ? fortes : novas;
        if (lista.Count == 0)
            return null;

        var assunto = completo
            ? $"Oportunidades fortes: {fortes.Count} a decidir" + (novas.Count > 0 ? $" ({novas.Count} nova(s))" : "")
            : $"Oportunidades fortes: {novas.Count} nova(s)";
        return new Mensagem(assunto, Html(lista, novas.Select(o => o.Id).ToHashSet(), urlBase, completo, nowUtc), lista.Select(o => o.Id).ToList());
    }

    private void Registrar(Guid companyId, IReadOnlyList<Guid> oportunidades, DateTimeOffset now)
    {
        var registradas = db.OpportunityDigestEnvios.Where(e => oportunidades.Contains(e.OpportunityId)).Select(e => e.OpportunityId).ToHashSet();
        foreach (var id in oportunidades.Where(id => !registradas.Contains(id)))
            db.OpportunityDigestEnvios.Add(new OpportunityDigestEnvio { Id = Guid.NewGuid(), CompanyId = companyId, OpportunityId = id, EnviadoEm = now });
    }

    public static string Link(string? urlBase, Guid opportunityId) =>
        $"{(urlBase ?? "").TrimEnd('/')}/Oportunidades/Fortes#opp-{opportunityId}";

    private static string Html(List<Opportunity> lista, HashSet<Guid> novas, string? urlBase, bool completo, DateTimeOffset nowUtc)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "—");
        const string td = "padding:8px;border-bottom:1px solid #e5e7eb;vertical-align:top;font-size:13px";

        var sb = new StringBuilder();
        sb.Append("<div style=\"font-family:Segoe UI,Arial,sans-serif;color:#111827\">");
        sb.Append($"<h2 style=\"font-size:18px;margin:0 0 4px\">{(completo ? "Oportunidades fortes a decidir" : "Novas oportunidades fortes")}</h2>");
        sb.Append($"<p style=\"color:#6b7280;margin:0 0 16px;font-size:13px\">{BrasiliaTime.Format(nowUtc)} · relevância de {OpportunitySyncService.AlertThreshold}% ou mais, ainda abertas</p>");
        sb.Append("<table style=\"border-collapse:collapse;width:100%\"><thead><tr style=\"background:#f3f4f6;text-align:left;font-size:12px\">");
        foreach (var h in new[] { "Órgão", "UF", "Cidade", "Oportunidade", "Certame", "" })
            sb.Append($"<th style=\"padding:8px\">{h}</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var o in lista)
        {
            var nova = completo && novas.Contains(o.Id)
                ? " <span style=\"background:#dcfce7;color:#166534;border-radius:4px;padding:1px 6px;font-size:11px\">nova</span>" : "";
            var objeto = o.Object is { Length: > 220 } longo ? longo[..220] + "…" : o.Object;
            var certame = OpportunityFilters.CertameAt(o) is { } c ? BrasiliaTime.Format(c) : "não informado";
            sb.Append("<tr>");
            sb.Append($"<td style=\"{td}\">{E(o.BuyerEntity)}{(o.BuyerUnit is null ? "" : $"<br><span style=\"color:#6b7280\">{E(o.BuyerUnit)}</span>")}</td>");
            sb.Append($"<td style=\"{td}\">{E(o.Uf)}</td><td style=\"{td}\">{E(o.City)}</td>");
            sb.Append($"<td style=\"{td}\"><strong>{E(o.Title ?? o.ProcessNumber ?? o.ExternalId)}</strong>{nova}<br>{E(objeto)}<br><span style=\"color:#6b7280\">{o.RelevanceScore}% · {E(o.Portal.ToUpperInvariant())}</span></td>");
            sb.Append($"<td style=\"{td};white-space:nowrap\">{certame}</td>");
            sb.Append($"<td style=\"{td}\"><a href=\"{E(Link(urlBase, o.Id))}\" style=\"color:#2563eb\">Abrir</a></td>");
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table></div>");
        return sb.ToString();
    }

    private async Task EnviarAsync(CompanyNotificationSettings s, Mensagem mensagem, CancellationToken ct)
    {
        if (s.SmtpHost is null || s.SmtpRemetente is null || s.ResumoFortesEmails.Length == 0)
            throw new InvalidOperationException("Configure o SMTP (Canais de envio) e ao menos um destinatário.");

        var email = new MimeMessage();
        email.From.Add(MailboxAddress.Parse(s.SmtpRemetente));
        foreach (var destino in s.ResumoFortesEmails)
            email.To.Add(MailboxAddress.Parse(destino));
        email.Subject = mensagem.Assunto;
        email.Body = new TextPart("html") { Text = mensagem.Html };

        var porta = s.SmtpPorta ?? 587;
        var seguranca = !s.SmtpUsarSsl ? SecureSocketOptions.None
            : porta == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;

        using var smtp = new SmtpClient { Timeout = 30_000 };
        await smtp.ConnectAsync(s.SmtpHost, porta, seguranca, ct);
        if (s.SmtpUsuario is not null && s.SmtpSenhaProtegida is not null)
            await smtp.AuthenticateAsync(s.SmtpUsuario, dataProtection.CreateProtector(ProtectorPurpose).Unprotect(s.SmtpSenhaProtegida), ct);
        await smtp.SendAsync(email, ct);
        await smtp.DisconnectAsync(true, ct);
    }
}
