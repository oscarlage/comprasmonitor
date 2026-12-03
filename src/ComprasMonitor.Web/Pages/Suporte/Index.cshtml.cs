using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using ComprasMonitor.Collector.Integracao3ip;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure.Integracao3ip;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Suporte;

/// <summary>
/// Abertura de chamado pelo usuário (dúvida, sugestão, funcionalidade, erro) para o SupportCore.
/// O chamado é gravado antes de enviar: com o SupportCore fora do ar ou ainda não configurado
/// (pacote do BillingCore sem a seção supportcore) ele fica pendente e o
/// SupportCoreBackgroundService reenvia.
/// </summary>
public class IndexModel(ComprasMonitorDbContext db, IDataProtectionProvider dataProtection, IHttpClientFactory httpFactory, IHostEnvironment env) : PageModel
{
    [BindProperty] public InputModel Input { get; set; } = new();
    public List<ChamadoSuporte> Chamados { get; set; } = [];

    public async Task OnGetAsync(string? pagina, CancellationToken ct)
    {
        Input.Pagina = pagina;
        await CarregarAsync(ct);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!SupportCore.Categorias.Contains(Input.Categoria))
            ModelState.AddModelError("Input.Categoria", "Escolha o tipo do chamado.");
        if (!ModelState.IsValid)
        {
            await CarregarAsync(ct);
            return Page();
        }

        var chamado = new ChamadoSuporte
        {
            Id = Guid.NewGuid(),
            CompanyId = Guid.Parse(User.FindFirstValue(Infrastructure.AppClaimTypes.CompanyId)!),
            UsuarioId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),
            Categoria = Input.Categoria,
            Titulo = Input.Titulo.Trim(),
            Descricao = Input.Descricao.Trim(),
            Pagina = Input.Pagina is { Length: > 300 } p ? p[..300] : Input.Pagina,
            CriadoEm = DateTimeOffset.UtcNow,
            Situacao = SituacaoChamado.Pendente,
        };
        db.ChamadosSuporte.Add(chamado);
        await db.SaveChangesAsync(ct);

        var cfg = await new Integracao3ipService(db, dataProtection, null).LerAsync<ConfigSupportcore>("supportcore", ct);
        var enviado = cfg is not null && await SuporteChamados.EnviarAsync(db, httpFactory.CreateClient(SupportCoreBackgroundService.HttpClientName),
            cfg, chamado.Id, env.IsProduction() ? "production" : "development", DateTimeOffset.UtcNow, ct);
        TempData["Info"] = enviado
            ? "Chamado enviado ao suporte. O retorno chega por e-mail."
            : "Chamado registrado. O envio ao suporte será feito automaticamente em instantes.";
        return RedirectToPage();
    }

    private async Task CarregarAsync(CancellationToken ct) =>
        Chamados = await db.ChamadosSuporte.AsNoTracking().OrderByDescending(c => c.CriadoEm).Take(50).ToListAsync(ct);

    public static string Categoria(string c) => c switch
    {
        "duvida" => "Dúvida",
        "sugestao" => "Sugestão",
        "funcionalidade" => "Nova funcionalidade",
        "erro" => "Erro / problema",
        _ => c
    };

    public static string Situacao(SituacaoChamado s) => s switch
    {
        SituacaoChamado.Enviado => "Enviado ao suporte",
        SituacaoChamado.Falha => "Envio pendente (nova tentativa automática)",
        _ => "Aguardando envio"
    };

    public sealed class InputModel
    {
        public string Categoria { get; set; } = "duvida";

        [Required(ErrorMessage = "Informe um título.")]
        [StringLength(200, MinimumLength = 5, ErrorMessage = "O título deve ter entre 5 e 200 caracteres.")]
        public string Titulo { get; set; } = "";

        [Required(ErrorMessage = "Descreva o que precisa.")]
        [StringLength(5000, MinimumLength = 10, ErrorMessage = "A descrição deve ter entre 10 e 5000 caracteres.")]
        public string Descricao { get; set; } = "";

        public string? Pagina { get; set; }
    }
}
