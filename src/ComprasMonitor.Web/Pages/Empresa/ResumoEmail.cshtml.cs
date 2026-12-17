using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Empresa;

/// <summary>Configuração do resumo de oportunidades fortes por e-mail (ver ResumoFortes): liga/
/// desliga, horários de envio, endereço do Monitor usado nos links e a lista de destinatários,
/// cada um com seus filtros (editados em ResumoDestinatario). O envio usa o SMTP de Canais de
/// envio.</summary>
public class ResumoEmailModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, ResumoFortes resumo, ResumoFortesFalhas falhas) : PageModel
{
    [BindProperty] public bool Ativo { get; set; }
    [BindProperty] public string? Horarios { get; set; }
    [BindProperty] public string? UrlBase { get; set; }

    public bool SmtpConfigurado { get; private set; }
    public IReadOnlyList<TimeOnly> HorariosEfetivos { get; private set; } = ResumoFortes.HorariosPadrao;
    public ResumoFortesFalhas.Falha? UltimaFalha { get; private set; }
    public List<Linha> Destinatarios { get; private set; } = [];

    public sealed record Linha(ResumoDestinatario Destinatario, string? Filtro, int JaEnviadas, ResumoFortesFalhas.Falha? Falha);

    [TempData] public string? Mensagem { get; set; }
    [TempData] public string? Erro { get; set; }

    public async Task OnGetAsync()
    {
        var s = await db.CompanyNotificationSettings.AsNoTracking().FirstOrDefaultAsync();
        Ativo = s?.ResumoFortesAtivo ?? false;
        Horarios = ResumoFortes.FormatarHorarios(ResumoFortes.HorariosEfetivos(s));
        UrlBase = s?.ResumoFortesUrlBase ?? $"https://{Request.Host}";
        await CarregarStatusAsync(s);
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ResumoFortes.TryParseHorarios(Horarios, out var horarios, out var erroHorarios))
            ModelState.AddModelError(nameof(Horarios), erroHorarios!);
        var url = UrlBase?.Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            ModelState.AddModelError(nameof(UrlBase), "Informe o endereço completo do Monitor, ex.: https://monitor.suaempresa.com.br");
        if (Ativo && !await db.ResumoDestinatarios.AnyAsync(d => d.Ativo))
            ModelState.AddModelError(nameof(Ativo), "Cadastre ao menos um destinatário ativo antes de ligar o resumo.");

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
        // Igual ao padrão = grava vazio: se o padrão mudar um dia, quem nunca mexeu acompanha.
        s.ResumoFortesHorarios = horarios.SequenceEqual(ResumoFortes.HorariosPadrao) ? [] : horarios;
        s.ResumoFortesUrlBase = url;
        s.AtualizadoEm = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        Mensagem = "Configuração salva.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostEnviarAgoraAsync(Guid id, CancellationToken ct)
    {
        try
        {
            var total = await resumo.EnviarAgoraAsync(id, ct);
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

    public async Task<IActionResult> OnPostExcluirAsync(Guid id)
    {
        var d = await db.ResumoDestinatarios.FirstOrDefaultAsync(x => x.Id == id);
        if (d is not null)
        {
            db.ResumoDestinatarios.Remove(d);
            await db.SaveChangesAsync();
            falhas.Limpar(d.Id);
            Mensagem = $"{d.Nome} não recebe mais o resumo.";
        }
        return RedirectToPage();
    }

    private async Task CarregarStatusAsync(CompanyNotificationSettings? s)
    {
        SmtpConfigurado = s?.SmtpHost is not null && s.SmtpRemetente is not null;
        HorariosEfetivos = ResumoFortes.HorariosEfetivos(s);
        UltimaFalha = falhas.Ultima(currentCompany.CompanyId);

        var destinatarios = await db.ResumoDestinatarios.AsNoTracking().OrderBy(d => d.Nome).ToListAsync();
        var palavraIds = destinatarios.SelectMany(d => d.PalavrasChave).Distinct().ToList();
        var palavras = await db.ConnectorKeywords.AsNoTracking().Where(k => palavraIds.Contains(k.Id))
            .ToDictionaryAsync(k => k.Id, k => new FiltroResumo.Palavra(k.Id, k.Keyword, []));
        var enviadas = await db.OpportunityDigestEnvios.GroupBy(e => e.DestinatarioId)
            .Select(g => new { g.Key, Total = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Total);
        Destinatarios = destinatarios
            .Select(d => new Linha(d, ResumoFortes.Filtro(d, palavras).Descricao(), enviadas.GetValueOrDefault(d.Id), falhas.Ultima(d.Id)))
            .ToList();
    }
}
