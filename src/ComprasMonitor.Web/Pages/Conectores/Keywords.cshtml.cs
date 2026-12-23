using ComprasMonitor.Domain;
using System.ComponentModel.DataAnnotations;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Conectores;

/// <summary>
/// CRUD de palavras-chave por conector — o pedido central do spec: nada fica hardcoded em código
/// de conector, tudo vem daqui via KeywordService.GetEffectiveKeywordsAsync. ConnectorId vazio =
/// palavra global (vale para todo conector, salvo override específico). Cada empresa edita só as
/// suas (query filter); a gravação usa a empresa da sessão, nunca um parâmetro da requisição.
/// </summary>
public class KeywordsModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany) : PageModel
{
    public List<ConnectorKeyword> Keywords { get; set; } = [];

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public async Task OnGetAsync() => Keywords = await CarregarAsync();

    public async Task<IActionResult> OnPostAdicionarAsync()
    {
        if (!ModelState.IsValid)
        {
            Keywords = await CarregarAsync();
            return Page();
        }

        var now = DateTimeOffset.UtcNow;
        var keyword = new ConnectorKeyword
        {
            Id = Guid.NewGuid(),
            CompanyId = currentCompany.CompanyId,
            ConnectorId = string.IsNullOrWhiteSpace(Input.ConnectorId) ? null : Input.ConnectorId,
            Keyword = Input.Keyword.Trim(),
            NormalizedKeyword = KeywordNormalizer.Normalize(Input.Keyword),
            Active = true,
            KeywordType = Input.KeywordType,
            MatchType = Input.MatchType,
            Weight = Input.Weight,
            SearchRemote = Input.SearchRemote,
            ClassifyLocal = true,
            ScopeObject = Input.ScopeObject,
            ScopeTitle = Input.ScopeTitle,
            ScopeDescription = Input.ScopeDescription,
            ScopeItems = Input.ScopeItems,
            ScopeDocuments = Input.ScopeDocuments,
            ContextoConfirma = Limpar(Input.ContextoConfirma),
            ContextoDescarta = Limpar(Input.ContextoDescarta),
            ExigeContexto = Input.ExigeContexto && !string.IsNullOrWhiteSpace(Input.ContextoConfirma),
            CreatedAt = now,
            UpdatedAt = now
        };

        foreach (var alias in SplitAliases(Input.Aliases))
            keyword.Aliases.Add(new ConnectorKeywordAlias { Id = Guid.NewGuid(), Alias = alias, NormalizedAlias = KeywordNormalizer.Normalize(alias), Active = true });

        db.ConnectorKeywords.Add(keyword);
        await db.SaveChangesAsync();
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAlternarAsync(Guid id)
    {
        var keyword = await db.ConnectorKeywords.FindAsync(id);
        if (keyword is not null)
        {
            keyword.Active = !keyword.Active;
            keyword.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        return RedirectToPage();
    }

    /// <summary>Edita só o contexto de uma palavra já cadastrada (ex.: refinar "Wi-Fi" sem
    /// recriá-la e perder aliases e escopos).</summary>
    public async Task<IActionResult> OnPostContextoAsync(Guid id, string? contextoConfirma, string? contextoDescarta, bool exigeContexto)
    {
        var keyword = await db.ConnectorKeywords.FindAsync(id);
        if (keyword is not null)
        {
            keyword.ContextoConfirma = Limpar(contextoConfirma);
            keyword.ContextoDescarta = Limpar(contextoDescarta);
            keyword.ExigeContexto = exigeContexto && keyword.ContextoConfirma is not null;
            keyword.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        return RedirectToPage();
    }

    /// <summary>Guarda os termos como o usuário digitou, um por linha, sem vazios nem repetidos.</summary>
    private static string? Limpar(string? raw)
    {
        var termos = (raw ?? "").Split([',', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .DistinctBy(KeywordNormalizer.Normalize).Where(t => KeywordNormalizer.Normalize(t).Length > 0).ToList();
        return termos.Count == 0 ? null : string.Join("\n", termos);
    }

    public async Task<IActionResult> OnPostExcluirAsync(Guid id)
    {
        var keyword = await db.ConnectorKeywords.Include(k => k.Aliases).FirstOrDefaultAsync(k => k.Id == id);
        if (keyword is not null)
        {
            db.ConnectorKeywords.Remove(keyword);
            await db.SaveChangesAsync();
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCopiarAsync(string origemConnectorId, string destinoConnectorId)
    {
        if (string.IsNullOrWhiteSpace(destinoConnectorId))
            return RedirectToPage();

        var origem = string.IsNullOrWhiteSpace(origemConnectorId) ? null : origemConnectorId;
        var origens = await db.ConnectorKeywords.Include(k => k.Aliases).Where(k => k.ConnectorId == origem).ToListAsync();
        var now = DateTimeOffset.UtcNow;

        foreach (var keyword in origens)
        {
            var copia = new ConnectorKeyword
            {
                Id = Guid.NewGuid(),
                CompanyId = currentCompany.CompanyId,
                ConnectorId = destinoConnectorId,
                Keyword = keyword.Keyword,
                NormalizedKeyword = keyword.NormalizedKeyword,
                Active = keyword.Active,
                KeywordType = keyword.KeywordType,
                MatchType = keyword.MatchType,
                Weight = keyword.Weight,
                SearchRemote = keyword.SearchRemote,
                ClassifyLocal = keyword.ClassifyLocal,
                ScopeObject = keyword.ScopeObject,
                ScopeTitle = keyword.ScopeTitle,
                ScopeDescription = keyword.ScopeDescription,
                ScopeItems = keyword.ScopeItems,
                ScopeDocuments = keyword.ScopeDocuments,
                ContextoConfirma = keyword.ContextoConfirma,
                ContextoDescarta = keyword.ContextoDescarta,
                ExigeContexto = keyword.ExigeContexto,
                CreatedAt = now,
                UpdatedAt = now
            };
            foreach (var alias in keyword.Aliases)
                copia.Aliases.Add(new ConnectorKeywordAlias { Id = Guid.NewGuid(), Alias = alias.Alias, NormalizedAlias = alias.NormalizedAlias, Active = alias.Active });

            db.ConnectorKeywords.Add(copia);
        }

        await db.SaveChangesAsync();
        return RedirectToPage();
    }

    private async Task<List<ConnectorKeyword>> CarregarAsync() =>
        await db.ConnectorKeywords.Include(k => k.Aliases)
            .OrderBy(k => k.ConnectorId == null ? 0 : 1).ThenByDescending(k => k.Weight)
            .ToListAsync();

    private static IEnumerable<string> SplitAliases(string? raw) =>
        (raw ?? "").Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Informe a palavra-chave.")]
        [Display(Name = "Palavra-chave")]
        public string Keyword { get; set; } = "";

        [Display(Name = "Conector (vazio = perfil global)")]
        public string? ConnectorId { get; set; }

        [Display(Name = "Tipo")]
        public KeywordType KeywordType { get; set; } = KeywordType.Include;

        [Display(Name = "Tipo de busca")]
        public KeywordMatchType MatchType { get; set; } = KeywordMatchType.Word;

        [Range(0, 100)]
        [Display(Name = "Peso")]
        public int Weight { get; set; } = 30;

        [Display(Name = "Pesquisar no portal quando possível")]
        public bool SearchRemote { get; set; }

        [Display(Name = "Objeto")]
        public bool ScopeObject { get; set; } = true;
        [Display(Name = "Título")]
        public bool ScopeTitle { get; set; } = true;
        [Display(Name = "Descrição")]
        public bool ScopeDescription { get; set; } = true;
        [Display(Name = "Itens")]
        public bool ScopeItems { get; set; } = true;
        [Display(Name = "Documentos")]
        public bool ScopeDocuments { get; set; }

        [Display(Name = "Aliases (separados por vírgula ou linha)")]
        public string? Aliases { get; set; }

        [Display(Name = "Confirma (no mesmo trecho, conta sempre)")]
        public string? ContextoConfirma { get; set; }

        [Display(Name = "Descarta (no mesmo trecho, não conta)")]
        public string? ContextoDescarta { get; set; }

        [Display(Name = "Exigir um termo de confirmação")]
        public bool ExigeContexto { get; set; }
    }
}
