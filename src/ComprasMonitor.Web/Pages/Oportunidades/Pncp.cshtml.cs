using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Oportunidades;

public class PncpModel(PncpClient client, PncpImportService importer, ComprasMonitorDbContext db,
    KeywordService keywordService, ILogger<PncpModel> logger,
    ComprasMonitor.Web.Infrastructure.OportunidadeParticipar participar,
    ComprasMonitor.Collector.IntegracaoLicitaCore.AcompanhamentoOptions acompOpcoes) : PageModel
{
    [BindProperty(SupportsGet = true)] public PncpSearch Filtro { get; set; } = new();
    [BindProperty(SupportsGet = true)] public bool Buscar { get; set; }
    /// <summary>Mostra só as contratações em que alguma palavra-chave dos conectores bateu.</summary>
    [BindProperty(SupportsGet = true)] public bool SomentePalavrasChave { get; set; }
    /// <summary>Filtro local (na página retornada) — a API de propostas não filtra por esfera.</summary>
    [BindProperty(SupportsGet = true)] public Domain.Entities.OpportunitySphere? Esfera { get; set; }
    public int OcultasPorEsfera { get; set; }
    /// <summary>Filtro local por município, entre os presentes na página retornada.</summary>
    [BindProperty(SupportsGet = true)] public string? Cidade { get; set; }
    public List<string> CidadesDaPagina { get; set; } = [];

    /// <summary>Resultado da página agrupado por esfera do órgão.</summary>
    public IEnumerable<(string Titulo, List<PncpCompra> Itens)> PorEsfera =>
        (Resultado?.Data ?? []).GroupBy(x => x.OrgaoEntidade.Esfera)
            .OrderBy(g => g.Key is null ? int.MaxValue : (int)g.Key)
            .Select(g => (g.Key is null ? "Esfera não informada" : OpportunityFilters.SphereLabel(g.Key), g.ToList()));
    public Dictionary<string, RelevanceResult> Classificacao { get; set; } = [];
    public int OcultasSemPalavraChave { get; set; }
    public PncpPage? Resultado { get; set; }
    public Dictionary<string, Guid> Cadastrados { get; set; } = [];
    public string? Erro { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (!Buscar || !ModelState.IsValid) return;
        try
        {
            Resultado = await client.SearchAsync(Filtro, ct);
            await ClassificarAsync(Resultado, ct);
            var ids = Resultado.Data.Select(x => x.NumeroControlePNCP).ToArray();
            Cadastrados = await db.Processes.Where(p => p.PncpId != null && ids.Contains(p.PncpId))
                .ToDictionaryAsync(p => p.PncpId!, p => p.Id, ct);
        }
        catch (ValidationException ex) { ModelState.AddModelError(string.Empty, ex.Message); }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            logger.LogWarning(ex, "Falha na consulta PNCP, página {Pagina}", Filtro.Pagina);
            Erro = "Não foi possível consultar o PNCP agora. Tente novamente em alguns instantes.";
        }
    }

    /// <summary>
    /// Classifica com as mesmas palavras-chave (globais + específicas do conector PNCP) e o
    /// mesmo RelevanceEngine da coleta dos conectores. Nunca altera o resultado cacheado do
    /// PncpClient: trabalha sobre uma cópia da lista.
    /// </summary>
    private async Task ClassificarAsync(PncpPage pagina, CancellationToken ct)
    {
        var keywords = await keywordService.GetEffectiveKeywordsAsync(ConnectorIds.PncpApi, ct);
        foreach (var item in pagina.Data)
            Classificacao[item.NumeroControlePNCP] = RelevanceEngine.Score(ComprasMonitor.Collector.Opportunities.Pncp.PncpConnector.Normalizar(item), keywords);

        var itens = pagina.Data.OrderByDescending(x => Classificacao[x.NumeroControlePNCP].Score).ToList();
        CidadesDaPagina = itens.Select(x => x.UnidadeOrgao.MunicipioNome).Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c!.Trim()).Distinct().Order().ToList();
        if (!string.IsNullOrWhiteSpace(Cidade))
            itens = itens.Where(x => string.Equals(x.UnidadeOrgao.MunicipioNome?.Trim(), Cidade, StringComparison.OrdinalIgnoreCase)).ToList();
        if (Esfera is not null)
        {
            var antes = itens.Count;
            itens = itens.Where(x => x.OrgaoEntidade.Esfera == Esfera).ToList();
            OcultasPorEsfera = antes - itens.Count;
        }
        if (SomentePalavrasChave)
        {
            var total = itens.Count;
            itens = itens.Where(x => Classificacao[x.NumeroControlePNCP].Hits.Count > 0).ToList();
            OcultasSemPalavraChave = total - itens.Count;
        }
        Resultado = new PncpPage { Data = itens, TotalPaginas = pagina.TotalPaginas, TotalRegistros = pagina.TotalRegistros };
    }

    public async Task<IActionResult> OnPostAdicionarAsync(string pncpId, CancellationToken ct)
    {
        try
        {
            var id = await importer.ImportAsync(pncpId, ct);
            if (acompOpcoes.Ativo)
            {
                // Com a integração ligada, adicionar é participar (o CNPJ do órgão vem do próprio número de controle do PNCP).
                if (!Guid.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var uid)) return Forbid();
                var r = await participar.ParticiparProcessoAsync(
                    uid, User.HasClaim(c => c.Type == ComprasMonitor.Web.Infrastructure.AppClaimTypes.TrialExpiresAt), id, null, ct);
                if (r.Situacao == ComprasMonitor.Web.Infrastructure.SituacaoParticipar.Bloqueado)
                {
                    TempData["Erro"] = r.Erro;
                    return RedirectToPage("/Processos/Details", new { id });
                }
                return RedirectToPage("/Oportunidades/Envios");
            }
            return RedirectToPage("/Processos/Details", new { id });
        }
        catch (ValidationException ex) { ModelState.AddModelError(string.Empty, ex.Message); }
        catch (Exception ex) when (IsProviderFailure(ex, ct))
        {
            logger.LogWarning(ex, "Falha ao importar oportunidade PNCP {PncpId}", pncpId);
            Erro = "Não foi possível confirmar os dados no PNCP. A oportunidade não foi adicionada; tente novamente.";
        }
        return Page();
    }

    /// <summary>Datas do PNCP vêm como texto no horário local da fonte (sem offset), ex.:
    /// "2026-10-01T09:00:00" — só reformata, sem converter fuso.</summary>
    public static string FormatarData(string? valor) =>
        valor is null ? "não informada"
        : DateTime.TryParse(valor, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var data)
            ? data.ToString(data.TimeOfDay == TimeSpan.Zero ? "dd/MM/yyyy" : "dd/MM/yyyy HH:mm")
            : valor;

    private static bool IsProviderFailure(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or JsonException || ex is OperationCanceledException && !ct.IsCancellationRequested;

    public Dictionary<string, string> PageRoute(int page) => new()
    {
        ["Buscar"] = "true", ["Filtro.Pagina"] = page.ToString(), ["Filtro.DataFinal"] = Filtro.DataFinal,
        ["Filtro.DataInicial"] = Filtro.DataInicial,
        ["Filtro.Uf"] = Filtro.Uf ?? "", ["Filtro.Cnpj"] = Filtro.Cnpj ?? "", ["Filtro.Unidade"] = Filtro.Unidade ?? "",
        ["Filtro.Modalidade"] = Filtro.Modalidade?.ToString() ?? "", ["Filtro.Termo"] = Filtro.Termo ?? "",
        ["SomentePalavrasChave"] = SomentePalavrasChave ? "true" : "false",
        ["Esfera"] = Esfera?.ToString() ?? "",
        ["Cidade"] = Cidade ?? ""
    };
}
