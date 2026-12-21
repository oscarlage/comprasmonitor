using System.Globalization;
using System.Net;
using System.Text;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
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
/// Horários configuráveis pela empresa (padrão 07h, 12h e 16h, de Brasília): o primeiro
/// processado no dia leva a lista completa das fortes a decidir; os demais, só se houver fortes
/// ainda não enviadas, e só elas (ex.: o servidor ficou fora até 10h — a lista completa sai às 10h).
///
/// Um e-mail por <see cref="ResumoDestinatario"/>, cada um com seus filtros (UF, órgão,
/// palavra-chave) e seu controle de enviadas. Junto das fortes vai, se o destinatário quiser, a
/// contagem das abertas abaixo do limite de forte com os mesmos filtros — só informativa: sem
/// forte nenhuma, nada é enviado.
///
/// As duas listas saem agrupadas por esfera (<see cref="OpportunityFilters.PorEsfera"/>, a mesma
/// ordem das telas), por relevância dentro de cada grupo.
/// </summary>
public sealed class ResumoFortes(ComprasMonitorDbContext db, IDataProtectionProvider dataProtection, ResumoFortesFalhas falhas)
{
    public static readonly TimeOnly[] HorariosPadrao = [new(7, 0), new(12, 0), new(16, 0)];

    /// <summary>Quantas das "outras" (abaixo do limite) vão listadas no e-mail completo; o resto
    /// fica só na contagem, para o e-mail não virar a listagem inteira do Monitor.</summary>
    public const int MaxOutrasListadas = 15;

    /// <summary>Mesmo propósito usado em Empresa → Canais de envio para proteger a senha.</summary>
    public const string ProtectorPurpose = "ComprasMonitor.CompanyNotificationSettings.v1";

    public sealed record Mensagem(string Assunto, string Html, IReadOnlyList<Guid> Oportunidades);

    /// <summary>Resultado de um ciclo: oportunidades e e-mails enviados, e os destinatários que
    /// falharam (com o erro) — a empresa segue para os demais.</summary>
    public sealed record Resultado(int Oportunidades, int Emails, IReadOnlyList<(string Email, string Erro)> Falhas);

    /// <summary>Horários da empresa em ordem, ou o padrão quando não configurados.</summary>
    public static IReadOnlyList<TimeOnly> HorariosEfetivos(CompanyNotificationSettings? s) =>
        s?.ResumoFortesHorarios is { Length: > 0 } h ? h.Distinct().Order().ToArray() : HorariosPadrao;

    /// <summary>Lê "07:00, 12:00 16h30" (separados por vírgula, ponto e vírgula, espaço ou linha;
    /// "7", "7h", "07:00" e "16h30" valem). Vazio = padrão. Entre 1 e 12 horários por dia.</summary>
    public static bool TryParseHorarios(string? texto, out TimeOnly[] horarios, out string? erro)
    {
        horarios = [];
        erro = null;
        var partes = (texto ?? "").Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (partes.Length == 0)
            return true;

        var lidos = new List<TimeOnly>();
        foreach (var parte in partes)
        {
            var p = parte.Trim().ToLowerInvariant().Replace('h', ':').TrimEnd(':');
            if (!p.Contains(':'))
                p += ":00";
            if (!TimeOnly.TryParseExact(p, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            {
                erro = $"Horário inválido: {parte}. Use o formato 07:00.";
                return false;
            }
            lidos.Add(t);
        }
        horarios = lidos.Distinct().Order().ToArray();
        if (horarios.Length > 12)
        {
            erro = "No máximo 12 envios por dia.";
            return false;
        }
        return true;
    }

    public static string FormatarHorarios(IEnumerable<TimeOnly> horarios) =>
        string.Join(", ", horarios.Select(h => h.ToString("HH:mm", CultureInfo.InvariantCulture)));

    /// <summary>Horário que deve ser processado agora (o mais recente já passado hoje que ainda não
    /// foi) e se ele é o primeiro do dia (lista completa). Nulo = nada a fazer.</summary>
    public static (DateTimeOffset Horario, bool Completo)? Devido(DateTimeOffset nowUtc, DateTimeOffset? ultimoUtc, IReadOnlyList<TimeOnly> horarios)
    {
        if (horarios.Count == 0)
            return null;
        var hoje = BrasiliaTime.Date(nowUtc);
        var devido = horarios
            .Select(h => BrasiliaTime.ToUtc(hoje.ToDateTime(h)))
            .LastOrDefault(h => h <= nowUtc);
        if (devido == default || ultimoUtc >= devido)
            return null;
        var primeiroDoDia = BrasiliaTime.ToUtc(hoje.ToDateTime(horarios[0]));
        return (devido, ultimoUtc is null || ultimoUtc < primeiroDoDia);
    }

    /// <summary>Processa o horário devido de cada destinatário ativo da empresa do contexto: envia
    /// (se houver o que enviar), registra o que foi enviado e marca o horário. Falha de conexão ou
    /// login no SMTP lança (vale para a empresa toda); falha no envio a um destinatário fica nele
    /// (<see cref="ResumoFortesFalhas"/>, pelo id do destinatário) e os demais seguem.</summary>
    public async Task<Resultado> ExecutarAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        var settings = await db.CompanyNotificationSettings.FirstOrDefaultAsync(ct);
        if (settings is not { ResumoFortesAtivo: true })
            return new Resultado(0, 0, []);

        var horarios = HorariosEfetivos(settings);
        var devidos = (await db.ResumoDestinatarios.Where(d => d.Ativo).ToListAsync(ct))
            .Select(d => (Destinatario: d, Devido: Devido(nowUtc, d.UltimoHorario, horarios)))
            .Where(x => x.Devido is not null && falhas.PodeTentar(x.Destinatario.Id, nowUtc))
            .Select(x => (x.Destinatario, x.Devido!.Value.Horario, x.Devido.Value.Completo))
            .ToList();
        if (devidos.Count == 0)
            return new Resultado(0, 0, []);

        var dados = await CarregarAsync(devidos.Select(x => x.Destinatario).ToList(), nowUtc, ct);
        var envios = devidos
            .Select(x => (x.Destinatario, x.Horario, Mensagem: Montar(x.Destinatario, dados, settings.ResumoFortesUrlBase, x.Completo, nowUtc)))
            .ToList();

        using var smtp = envios.Any(e => e.Mensagem is not null) ? await ConectarAsync(settings, ct) : null;
        int oportunidades = 0, emails = 0;
        var falhasDoCiclo = new List<(string, string)>();
        foreach (var (destinatario, horario, mensagem) in envios)
        {
            try
            {
                if (mensagem is not null)
                {
                    await smtp!.SendAsync(Email(settings, destinatario, mensagem), ct);
                    Registrar(destinatario, mensagem.Oportunidades, nowUtc);
                    oportunidades += mensagem.Oportunidades.Count;
                    emails++;
                }
                destinatario.UltimoHorario = horario;
                await db.SaveChangesAsync(ct);
                falhas.Limpar(destinatario.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                falhas.RegistrarFalha(destinatario.Id, ex.Message, nowUtc);
                falhasDoCiclo.Add((destinatario.Email, ex.Message));
            }
        }
        if (smtp is { IsConnected: true })
            await smtp.DisconnectAsync(true, ct);
        return new Resultado(oportunidades, emails, falhasDoCiclo);
    }

    /// <summary>Envio manual a um destinatário (botão "Enviar agora"): lista completa com os
    /// filtros dele, sem mexer no agendamento.</summary>
    public async Task<int> EnviarAgoraAsync(Guid destinatarioId, CancellationToken ct)
    {
        var settings = await db.CompanyNotificationSettings.FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Configure o SMTP em Canais de envio.");
        var destinatario = await db.ResumoDestinatarios.FirstOrDefaultAsync(d => d.Id == destinatarioId, ct)
            ?? throw new InvalidOperationException("Destinatário não encontrado.");
        var now = DateTimeOffset.UtcNow;
        var dados = await CarregarAsync([destinatario], now, ct);
        var mensagem = Montar(destinatario, dados, settings.ResumoFortesUrlBase, completo: true, now)
            ?? throw new InvalidOperationException(destinatario.TemFiltro
                ? "Não há oportunidades fortes a decidir dentro dos filtros deste destinatário — nada a enviar."
                : "Não há oportunidades fortes a decidir agora — nada a enviar.");

        using var smtp = await ConectarAsync(settings, ct);
        await smtp.SendAsync(Email(settings, destinatario, mensagem), ct);
        await smtp.DisconnectAsync(true, ct);
        Registrar(destinatario, mensagem.Oportunidades, now);
        await db.SaveChangesAsync(ct);
        falhas.Limpar(destinatario.Id);
        return mensagem.Oportunidades.Count;
    }

    /// <summary>O que é comum a todos os destinatários da empresa, carregado uma vez por ciclo.</summary>
    public sealed record Dados(
        List<Opportunity> Fortes,
        List<Opportunity> Outras,
        ILookup<Guid, FiltroResumo.Hit> Hits,
        IReadOnlyDictionary<Guid, FiltroResumo.Palavra> Palavras,
        ILookup<Guid, Guid> Enviadas);

    private async Task<Dados> CarregarAsync(IReadOnlyCollection<ResumoDestinatario> destinatarios, DateTimeOffset nowUtc, CancellationToken ct)
    {
        var fortes = await db.Opportunities.AsNoTracking().Pendentes(db, nowUtc)
            .OrderByDescending(o => o.RelevanceScore).ThenBy(o => o.SessionAt ?? o.ProposalEndAt)
            .ToListAsync(ct);

        // Só as colunas usadas no e-mail: podem ser centenas, e Description/itens pesam.
        var outras = !destinatarios.Any(d => d.IncluirOutras) ? [] : await db.Opportunities.AsNoTracking().PendentesAbaixoDoLimite(db, nowUtc)
            .OrderByDescending(o => o.RelevanceScore).ThenBy(o => o.SessionAt ?? o.ProposalEndAt)
            .Select(o => new Opportunity
            {
                Id = o.Id, Portal = o.Portal, Connector = o.Connector, ExternalId = o.ExternalId, ProcessNumber = o.ProcessNumber,
                Title = o.Title, Object = o.Object, BuyerEntity = o.BuyerEntity, BuyerUnit = o.BuyerUnit, Uf = o.Uf, City = o.City, Sphere = o.Sphere,
                SessionAt = o.SessionAt, ProposalEndAt = o.ProposalEndAt, PublishedAt = o.PublishedAt, ProposalStartAt = o.ProposalStartAt, RelevanceScore = o.RelevanceScore,
                DetailUrl = o.DetailUrl, SourceUrl = o.SourceUrl
            })
            .ToListAsync(ct);

        var palavraIds = destinatarios.SelectMany(d => d.PalavrasChave).Distinct().ToList();
        var palavras = palavraIds.Count == 0 ? new Dictionary<Guid, FiltroResumo.Palavra>() : (await db.ConnectorKeywords.AsNoTracking()
                .Where(k => palavraIds.Contains(k.Id))
                .Select(k => new { k.Id, k.Keyword, k.NormalizedKeyword, Aliases = k.Aliases.Select(a => a.NormalizedAlias).ToList() })
                .ToListAsync(ct))
            .ToDictionary(k => k.Id, k => new FiltroResumo.Palavra(k.Id, k.Keyword, [k.NormalizedKeyword, .. k.Aliases]));

        ILookup<Guid, FiltroResumo.Hit> hits = Array.Empty<FiltroResumo.Hit>().ToLookup(h => h.OpportunityId);
        if (palavraIds.Count > 0)
        {
            var ids = fortes.Select(o => o.Id).Concat(outras.Select(o => o.Id)).ToList();
            hits = (await db.OpportunityKeywordHits.AsNoTracking()
                    .Where(h => ids.Contains(h.OpportunityId))
                    .Select(h => new { h.OpportunityId, h.ConnectorKeywordId, h.NormalizedKeyword })
                    .ToListAsync(ct))
                .Select(h => new FiltroResumo.Hit(h.OpportunityId, h.ConnectorKeywordId, h.NormalizedKeyword))
                .ToLookup(h => h.OpportunityId);
        }

        var destinatarioIds = destinatarios.Select(d => d.Id).ToList();
        var enviadas = (await db.OpportunityDigestEnvios.AsNoTracking()
                .Where(e => destinatarioIds.Contains(e.DestinatarioId))
                .Select(e => new { e.DestinatarioId, e.OpportunityId })
                .ToListAsync(ct))
            .ToLookup(e => e.DestinatarioId, e => e.OpportunityId);

        return new Dados(fortes, outras, hits, palavras, enviadas);
    }

    /// <summary>Filtro do destinatário. Palavra escolhida e depois excluída continua no filtro
    /// (sem texto, só pelo id, que não bate mais): sumir dele faria o vendedor passar a receber
    /// tudo sem ninguém ter pedido.</summary>
    public static FiltroResumo Filtro(ResumoDestinatario d, IReadOnlyDictionary<Guid, FiltroResumo.Palavra> palavras) =>
        new(d.Ufs, d.Orgaos, d.PalavrasChave.Select(id => palavras.GetValueOrDefault(id) ?? new FiltroResumo.Palavra(id, "(palavra excluída)", [])));

    public static Mensagem? Montar(ResumoDestinatario d, Dados dados, string? urlBase, bool completo, DateTimeOffset nowUtc)
    {
        var filtro = Filtro(d, dados.Palavras);
        var fortes = dados.Fortes.Where(o => filtro.Atende(o, dados.Hits[o.Id].ToList())).ToList();
        var outras = d.IncluirOutras ? dados.Outras.Where(o => filtro.Atende(o, dados.Hits[o.Id].ToList())).ToList() : null;
        return Montar(fortes, dados.Enviadas[d.Id].ToHashSet(), outras, filtro.Descricao(), urlBase, completo, nowUtc);
    }

    /// <summary>Parte pura: <paramref name="fortes"/> e <paramref name="outras"/> já filtradas e
    /// ordenadas; <paramref name="outras"/> nulo = destinatário não quer a seção. Nulo quando não
    /// há o que enviar (nenhuma forte; ou, fora da lista completa, nenhuma nova).</summary>
    public static Mensagem? Montar(List<Opportunity> fortes, IReadOnlySet<Guid> enviadas, List<Opportunity>? outras, string? filtro,
        string? urlBase, bool completo, DateTimeOffset nowUtc)
    {
        var novas = fortes.Where(o => !enviadas.Contains(o.Id)).ToList();
        var lista = completo ? fortes : novas;
        if (lista.Count == 0)
            return null;

        var assunto = completo
            ? $"Oportunidades fortes: {fortes.Count} a decidir" + (novas.Count > 0 ? $" ({novas.Count} nova(s))" : "")
            : $"Oportunidades fortes: {novas.Count} nova(s)";
        var html = Html(lista, novas.Select(o => o.Id).ToHashSet(), outras, filtro, urlBase, completo, nowUtc);
        return new Mensagem(assunto, html, lista.Select(o => o.Id).ToList());
    }

    private void Registrar(ResumoDestinatario d, IReadOnlyList<Guid> oportunidades, DateTimeOffset now)
    {
        var registradas = db.OpportunityDigestEnvios
            .Where(e => e.DestinatarioId == d.Id && oportunidades.Contains(e.OpportunityId))
            .Select(e => e.OpportunityId).ToHashSet();
        foreach (var id in oportunidades.Where(id => !registradas.Contains(id)))
            db.OpportunityDigestEnvios.Add(new OpportunityDigestEnvio
            {
                Id = Guid.NewGuid(), CompanyId = d.CompanyId, DestinatarioId = d.Id, OpportunityId = id, EnviadoEm = now
            });
    }

    /// <summary>" · publicado em 17/12/2026" quando o portal informa a data de publicação (no PNCP,
    /// a "Data de divulgação no PNCP"); sem ela, " · propostas desde 17/12/2026" (início do
    /// recebimento de propostas), que dá a mesma noção de quão recente é o edital. Vazio quando o
    /// portal não informa nenhuma das duas — a maioria dos murais.</summary>
    public static string Publicacao(Opportunity o) =>
        o.PublishedAt is { } p ? $" · publicado em {BrasiliaTime.Format(p, "dd/MM/yyyy")}"
        : o.ProposalStartAt is { } i ? $" · propostas desde {BrasiliaTime.Format(i, "dd/MM/yyyy")}"
        : "";

    /// <summary>Link para a página do edital onde ele foi coletado (no PNCP, a página
    /// pncp.gov.br/app/editais/...), rotulado "PNCP" ou "Portal". Vazio quando o conector não tem
    /// URL http(s) — o vendedor ainda chega por "Abrir" no Monitor.</summary>
    public static string LinkPortal(Opportunity o)
    {
        var url = o.DetailUrl ?? o.SourceUrl;
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return "";
        var rotulo = o.Portal == PortalIds.Pncp ? "PNCP" : "Portal";
        return $"<a href=\"{WebUtility.HtmlEncode(url)}\" style=\"color:#2563eb\">{rotulo}</a>";
    }

    public static string Link(string? urlBase, Guid opportunityId) =>
        $"{(urlBase ?? "").TrimEnd('/')}/Oportunidades/Fortes#opp-{opportunityId}";

    private static string Html(List<Opportunity> lista, HashSet<Guid> novas, List<Opportunity>? outras, string? filtro,
        string? urlBase, bool completo, DateTimeOffset nowUtc)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "—");
        const string td = "padding:8px;border-bottom:1px solid #e5e7eb;vertical-align:top;font-size:13px";
        // Linha de título do grupo dentro da própria tabela, para as colunas seguirem alinhadas.
        static string Esfera(string titulo, int quantidade, int colunas) =>
            $"<tr><td colspan=\"{colunas}\" style=\"padding:14px 8px 6px;border-bottom:2px solid #d1d5db;font-size:14px;font-weight:600\">{WebUtility.HtmlEncode(titulo)} <span style=\"color:#6b7280;font-weight:400\">({quantidade})</span></td></tr>";
        var limite = OpportunitySyncService.AlertThreshold;

        var sb = new StringBuilder();
        sb.Append("<div style=\"font-family:Segoe UI,Arial,sans-serif;color:#111827\">");
        sb.Append($"<h2 style=\"font-size:18px;margin:0 0 4px\">{(completo ? "Oportunidades fortes a decidir" : "Novas oportunidades fortes")}</h2>");
        sb.Append($"<p style=\"color:#6b7280;margin:0 0 4px;font-size:13px\">{BrasiliaTime.Format(nowUtc)} · relevância de {limite}% ou mais, ainda abertas</p>");
        if (filtro is not null)
            sb.Append($"<p style=\"color:#6b7280;margin:0 0 4px;font-size:13px\">Seus filtros — {E(filtro)}</p>");
        sb.Append("<div style=\"height:12px\"></div>");
        sb.Append("<table style=\"border-collapse:collapse;width:100%\"><thead><tr style=\"background:#f3f4f6;text-align:left;font-size:12px\">");
        foreach (var h in new[] { "Órgão", "UF", "Cidade", "Oportunidade", "Certame", "" })
            sb.Append($"<th style=\"padding:8px\">{h}</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var (titulo, itens) in OpportunityFilters.PorEsfera(lista))
        {
            sb.Append(Esfera(titulo, itens.Count, 6));
            foreach (var o in itens)
            {
                var nova = completo && novas.Contains(o.Id)
                    ? " <span style=\"background:#dcfce7;color:#166534;border-radius:4px;padding:1px 6px;font-size:11px\">nova</span>" : "";
                var objeto = o.Object is { Length: > 220 } longo ? longo[..220] + "…" : o.Object;
                var certame = OpportunityFilters.CertameAt(o) is { } c ? BrasiliaTime.Format(c) : "não informado";
                sb.Append("<tr>");
                sb.Append($"<td style=\"{td}\">{E(o.BuyerEntity)}{(o.BuyerUnit is null ? "" : $"<br><span style=\"color:#6b7280\">{E(o.BuyerUnit)}</span>")}</td>");
                sb.Append($"<td style=\"{td}\">{E(o.Uf)}</td><td style=\"{td}\">{E(o.City)}</td>");
                sb.Append($"<td style=\"{td}\"><strong>{E(o.Title ?? o.ProcessNumber ?? o.ExternalId)}</strong>{nova}<br>{E(objeto)}<br><span style=\"color:#6b7280\">{o.RelevanceScore}% · {E(o.Portal.ToUpperInvariant())}{Publicacao(o)}</span></td>");
                sb.Append($"<td style=\"{td};white-space:nowrap\">{certame}</td>");
                var portal = LinkPortal(o);
                sb.Append($"<td style=\"{td};white-space:nowrap\"><a href=\"{E(Link(urlBase, o.Id))}\" style=\"color:#2563eb\">Abrir</a>{(portal == "" ? "" : $"<br>{portal}")}</td>");
                sb.Append("</tr>");
            }
        }
        sb.Append("</tbody></table>");

        if (outras is { Count: > 0 })
        {
            var todas = $"{(urlBase ?? "").TrimEnd('/')}/Oportunidades";
            sb.Append($"<h3 style=\"font-size:15px;margin:24px 0 4px\">Outras oportunidades abertas: {outras.Count}</h3>");
            sb.Append($"<p style=\"color:#6b7280;margin:0 0 8px;font-size:13px\">Relevância abaixo de {limite}%{(filtro is null ? "" : ", dentro dos seus filtros")} — não são fortes, mas bateram em alguma palavra-chave.");
            if (completo && outras.Count > MaxOutrasListadas)
                sb.Append($" As {MaxOutrasListadas} de maior relevância:");
            sb.Append($" <a href=\"{E(todas)}\" style=\"color:#2563eb\">Ver todas no Monitor</a></p>");
            if (completo)
            {
                sb.Append("<table style=\"border-collapse:collapse;width:100%\"><tbody>");
                foreach (var (titulo, itens) in OpportunityFilters.PorEsfera(outras.Take(MaxOutrasListadas)))
                {
                    sb.Append(Esfera(titulo, itens.Count, 4));
                    foreach (var o in itens)
                    {
                        var certame = OpportunityFilters.CertameAt(o) is { } c ? BrasiliaTime.Format(c) : "não informado";
                        sb.Append("<tr>");
                        sb.Append($"<td style=\"{td}\">{E(o.BuyerEntity)} · {E(o.Uf)}</td>");
                        sb.Append($"<td style=\"{td}\">{E(o.Title ?? o.ProcessNumber ?? o.ExternalId)} <span style=\"color:#6b7280\">{o.RelevanceScore}% · {E(o.Portal.ToUpperInvariant())}{Publicacao(o)}</span></td>");
                        sb.Append($"<td style=\"{td};white-space:nowrap\">{certame}</td>");
                        sb.Append($"<td style=\"{td}\">{LinkPortal(o)}</td>");
                        sb.Append("</tr>");
                    }
                }
                sb.Append("</tbody></table>");
            }
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    private static MimeMessage Email(CompanyNotificationSettings s, ResumoDestinatario d, Mensagem mensagem)
    {
        var email = new MimeMessage();
        email.From.Add(MailboxAddress.Parse(s.SmtpRemetente!)); // ConectarAsync já exigiu o remetente
        email.To.Add(new MailboxAddress(d.Nome, d.Email));
        email.Subject = mensagem.Assunto;
        email.Body = new TextPart("html") { Text = mensagem.Html };
        return email;
    }

    private async Task<SmtpClient> ConectarAsync(CompanyNotificationSettings s, CancellationToken ct)
    {
        if (s.SmtpHost is null || s.SmtpRemetente is null)
            throw new InvalidOperationException("Configure o SMTP em Canais de envio.");

        var porta = s.SmtpPorta ?? 587;
        var seguranca = !s.SmtpUsarSsl ? SecureSocketOptions.None
            : porta == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;

        var smtp = new SmtpClient { Timeout = 30_000 };
        try
        {
            await smtp.ConnectAsync(s.SmtpHost, porta, seguranca, ct);
            if (s.SmtpUsuario is not null && s.SmtpSenhaProtegida is not null)
                await smtp.AuthenticateAsync(s.SmtpUsuario, dataProtection.CreateProtector(ProtectorPurpose).Unprotect(s.SmtpSenhaProtegida), ct);
            return smtp;
        }
        catch
        {
            smtp.Dispose();
            throw;
        }
    }
}
