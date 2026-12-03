using ComprasMonitor.Domain;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Conectores;

/// <summary>
/// Abrangência da coleta (CollectionScope): regiões, UFs, cidades e esferas que os conectores
/// gravam. Uma por empresa (query filter), como as palavras-chave; a coleta usa a união das
/// empresas (AbrangenciaColeta). Mostra quanto do que já foi coletado fica de fora,
/// para calibrar — o que já está gravado não é apagado.
/// </summary>
public class AbrangenciaModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany) : PageModel
{
    [BindProperty] public string[] Regioes { get; set; } = [];
    [BindProperty] public string[] Ufs { get; set; } = [];
    [BindProperty] public string? Cidades { get; set; }
    [BindProperty] public string[] Esferas { get; set; } = [];
    [BindProperty] public bool IncluirSemEsfera { get; set; } = true;
    [BindProperty] public bool IncluirSemLocal { get; set; } = true;

    public List<string> CidadesConhecidas { get; set; } = [];
    public int TotalColetadas { get; set; }
    public int ForaDoEscopo { get; set; }
    public DateTimeOffset? AtualizadoEm { get; set; }

    [TempData]
    public string? Mensagem { get; set; }

    public async Task OnGetAsync()
    {
        var scope = await db.CollectionScopes.AsNoTracking().FirstOrDefaultAsync();
        if (scope is not null)
        {
            Regioes = scope.Regioes;
            Ufs = scope.Ufs;
            Cidades = string.Join('\n', scope.Cidades);
            Esferas = scope.Esferas;
            IncluirSemEsfera = scope.IncluirSemEsfera;
            IncluirSemLocal = scope.IncluirSemLocal;
            AtualizadoEm = scope.UpdatedAt;
        }

        await CarregarImpactoAsync(new CollectionScopeFilter(scope));
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var cidades = (Cidades ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var invalidas = cidades.Where(c => CollectionScopeFilter.ChaveCidade(c) is null).ToList();
        if (invalidas.Count > 0)
        {
            ModelState.AddModelError(nameof(Cidades), $"Use o formato Cidade/UF (uma por linha): {string.Join(", ", invalidas)}");
            await CarregarImpactoAsync(new CollectionScopeFilter(await db.CollectionScopes.AsNoTracking().FirstOrDefaultAsync()));
            return Page();
        }

        var scope = await db.CollectionScopes.FirstOrDefaultAsync();
        if (scope is null)
        {
            scope = new CollectionScope { Id = Guid.NewGuid(), CompanyId = currentCompany.CompanyId };
            db.CollectionScopes.Add(scope);
        }

        scope.Regioes = Regioes.Where(RegioesBrasil.Ufs.ContainsKey).Distinct().ToArray();
        scope.Ufs = Ufs.Select(u => u.ToUpperInvariant()).Where(RegioesBrasil.TodasUfs.Contains).Distinct().ToArray();
        scope.Cidades = cidades.Select(Formatar).DistinctBy(CollectionScopeFilter.ChaveCidade).ToArray();
        scope.Esferas = Esferas.Where(e => Enum.TryParse<OpportunitySphere>(e, out _)).Distinct().ToArray();
        scope.IncluirSemEsfera = IncluirSemEsfera;
        scope.IncluirSemLocal = IncluirSemLocal;
        scope.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();

        Mensagem = "Abrangência salva. Vale a partir da próxima execução de cada conector.";
        return RedirectToPage();
    }

    /// <summary>"curitiba / pr" → "curitiba/PR" (mantém a grafia digitada do nome).</summary>
    private static string Formatar(string cidadeUf)
    {
        var barra = cidadeUf.LastIndexOf('/');
        return $"{cidadeUf[..barra].Trim()}/{cidadeUf[(barra + 1)..].Trim().ToUpperInvariant()}";
    }

    private async Task CarregarImpactoAsync(CollectionScopeFilter filtro)
    {
        var grupos = await db.Opportunities.AsNoTracking()
            .GroupBy(o => new { o.Uf, o.City, o.Sphere })
            .Select(g => new { g.Key.Uf, g.Key.City, g.Key.Sphere, Total = g.Count() })
            .ToListAsync();

        TotalColetadas = grupos.Sum(g => g.Total);
        ForaDoEscopo = grupos.Where(g => !filtro.Permite(g.Uf, g.City, g.Sphere)).Sum(g => g.Total);
        CidadesConhecidas = grupos.Where(g => g.City is not null && g.Uf is not null)
            .Select(g => $"{g.City}/{g.Uf}").Distinct().Order().ToList();
    }
}
