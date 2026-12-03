using System.Security.Claims;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Oportunidades;

/// <summary>
/// Envios das participações ao LicitaCore: o que já virou Oportunidade lá, o que espera (CNPJ do órgão, nova
/// tentativa) e o que falhou. É aqui que se informa o CNPJ faltante e se manda tentar de novo. A tela só mostra; a
/// permissão e as regras ficam em <see cref="OportunidadeParticipar"/> (servidor).
/// </summary>
public class EnviosModel(ComprasMonitorDbContext db, OportunidadeParticipar participar, AcompanhamentoOptions opcoes) : PageModel
{
    private const int TamanhoPagina = 50;

    [BindProperty(SupportsGet = true)] public SituacaoEnvioCriacao? Situacao { get; set; }
    [BindProperty(SupportsGet = true, Name = "p")] public int Pagina { get; set; } = 1;

    public record Linha(Guid Id, Guid ProcessId, string Titulo, string? Orgao, SituacaoEnvioCriacao Situacao, EstadoAcompanhamento Estado,
        int Tentativas, DateTimeOffset? ProximaTentativaEm, string? Erro, string? RemotoUrl, string? OrgaoCnpj, DateTimeOffset CriadoEm);

    public bool Integra => opcoes.Ativo;
    public List<Linha> Linhas { get; set; } = [];
    public Dictionary<SituacaoEnvioCriacao, int> Contagens { get; set; } = [];
    public int Total { get; set; }
    public int TotalPaginas => Math.Max(1, (int)Math.Ceiling(Total / (double)TamanhoPagina));

    public async Task OnGetAsync(CancellationToken ct)
    {
        Contagens = await db.AcompanhamentosLicitaCore.AsNoTracking().GroupBy(a => a.EnvioCriacao)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var q = db.AcompanhamentosLicitaCore.AsNoTracking().AsQueryable();
        if (Situacao is { } s) q = q.Where(a => a.EnvioCriacao == s);
        Total = await q.CountAsync(ct);
        Pagina = Math.Clamp(Pagina, 1, TotalPaginas);
        Linhas = await q.OrderByDescending(a => a.CriadoEm).Skip((Pagina - 1) * TamanhoPagina).Take(TamanhoPagina)
            .Select(a => new Linha(a.Id, a.ProcessId, a.Process!.Title ?? a.Process.Object ?? "Processo", a.Process.OrgaoNome, a.EnvioCriacao, a.Estado,
                a.Tentativas, a.ProximaTentativaEm, a.Erro, a.RemotoUrl, a.OrgaoCnpj, a.CriadoEm))
            .ToListAsync(ct);
    }

    private Guid? UsuarioId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private bool Trial => User.HasClaim(c => c.Type == AppClaimTypes.TrialExpiresAt);

    public async Task<IActionResult> OnPostInformarCnpjAsync(Guid id, string? cnpj, CancellationToken ct)
    {
        if (UsuarioId is not { } uid) return Forbid();
        var r = await participar.InformarCnpjAsync(uid, Trial, id, cnpj, ct);
        TempData[r.Situacao is SituacaoParticipar.Bloqueado or SituacaoParticipar.CnpjInvalido or SituacaoParticipar.NaoEncontrada or SituacaoParticipar.Falha
            or SituacaoParticipar.Revisao ? "Erro" : "Ok"] = r.Situacao switch
        {
            SituacaoParticipar.Entregue => "CNPJ gravado e oportunidade criada no LicitaCore.",
            SituacaoParticipar.Aguardando => "CNPJ gravado. O envio ao LicitaCore será feito em instantes.",
            SituacaoParticipar.NaoEncontrada => "Participação não encontrada.",
            SituacaoParticipar.RequerCnpj => "CNPJ gravado.",
            _ => r.Erro ?? "Não foi possível concluir.",
        };
        return RedirectToPage(new { situacao = Situacao?.ToString() });
    }

    public async Task<IActionResult> OnPostTentarDeNovoAsync(Guid id, CancellationToken ct)
    {
        if (UsuarioId is not { } uid) return Forbid();
        var permissao = await participar.VerificarAsync(uid, Trial, ct);
        if (permissao.Erro is not null)
        {
            TempData["Erro"] = permissao.Erro;
            return RedirectToPage();
        }
        TempData[await participar.ReenviarAsync(id, ct) ? "Ok" : "Erro"] = await db.AcompanhamentosLicitaCore.AnyAsync(a => a.Id == id && a.EnvioCriacao == SituacaoEnvioCriacao.Pendente, ct)
            ? "Voltou para a fila: será enviado na próxima rodada."
            : "Só envios com falha ou em revisão, e com CNPJ do órgão, podem ser tentados de novo.";
        return RedirectToPage(new { situacao = Situacao?.ToString() });
    }

    public static string Rotulo(SituacaoEnvioCriacao s) => s switch
    {
        SituacaoEnvioCriacao.RequerCnpj => "Requer CNPJ do órgão",
        SituacaoEnvioCriacao.Pendente => "Aguardando envio",
        SituacaoEnvioCriacao.Entregue => "Criada no LicitaCore",
        SituacaoEnvioCriacao.Falha => "Falha",
        SituacaoEnvioCriacao.Revisao => "Em revisão",
        _ => "Desfeita",
    };
}
