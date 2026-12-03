using System.Security.Claims;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
using ComprasMonitor.Domain;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Oportunidades;

/// <summary>
/// Teste K2 da integração: POST assinado real com simulacao=true ao LicitaCore, mostrando o responsável que ele
/// resolveria, possíveis duplicatas e erros. Não grava nada aqui nem lá, e funciona com LICITACORE_PROCESSOS_ATIVO
/// desligada (é o teste que se faz antes de ligar). Só administrador, fora de demonstração.
/// </summary>
[Authorize(Roles = "Admin")]
public class DiagnosticoModel(
    ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, ExtracaoOptions extracao, IHttpClientFactory httpFactory) : PageModel
{
    [BindProperty] public string? Cnpj { get; set; }
    public ResultadoDiagnostico? Resultado { get; set; }
    public string? Bloqueio { get; set; }
    public bool Executado { get; set; }

    public async Task OnGetAsync(CancellationToken ct) => Bloqueio = (await PrepararAsync(ct)).Erro;

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var (erro, destino) = await PrepararAsync(ct);
        Bloqueio = erro;
        if (erro is not null || destino is null) return Page();
        var usuario = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == UsuarioId, ct);
        var clientes = ClientesLicitaCore.Criar(httpFactory.CreateClient(LicitaCoreClient.HttpClientName), extracao);
        if (clientes is null || usuario is null)
        {
            Bloqueio = "A integração com o LicitaCore não está configurada neste ambiente.";
            return Page();
        }
        var identidade = OportunidadeParticipar.IdentidadeValida(usuario.AuthcoreIdentityId) ? usuario.AuthcoreIdentityId : null;
        Resultado = await DiagnosticoCertames.ExecutarAsync(
            clientes.Criacao, currentCompany.CompanyId, destino.LocalTenantId, usuario.Email, identidade, usuario.Name, Cnpj, DateTimeOffset.UtcNow, ct);
        Executado = true;
        return Page();
    }

    private Guid? UsuarioId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private async Task<(string? Erro, DestinoEntrega? Destino)> PrepararAsync(CancellationToken ct)
    {
        if (User.HasClaim(c => c.Type == AppClaimTypes.TrialExpiresAt))
            return ("Acesso de demonstração: somente leitura.", null);
        var empresa = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == currentCompany.CompanyId, ct);
        if (empresa is null || empresa.DemoOfCompanyId is not null)
            return ("Empresas de demonstração não usam o LicitaCore.", null);
        var assinatura = await db.AssinaturasEmpresas.AsNoTracking().FirstOrDefaultAsync(ct);
        var destino = assinatura is not null && DestinosEntrega.Ativa(assinatura) ? DestinosEntrega.Escolher(assinatura) : null;
        if (destino is null || destino.Sistema != DestinosEntrega.LicitaCore)
            return (OportunidadeParticipar.MensagemSemLicitaCore, null);
        if (!extracao.LicitaCoreConfigurado)
            return ("A integração com o LicitaCore não está configurada neste ambiente.", null);
        return (null, destino);
    }
}
