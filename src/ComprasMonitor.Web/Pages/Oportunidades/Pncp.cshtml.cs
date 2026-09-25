using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ComprasMonitor.Collector;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Oportunidades;

public class PncpModel(PncpClient client, PncpImportService importer, ComprasMonitorDbContext db,
    ILogger<PncpModel> logger) : PageModel
{
    [BindProperty(SupportsGet = true)] public PncpSearch Filtro { get; set; } = new();
    [BindProperty(SupportsGet = true)] public bool Buscar { get; set; }
    public PncpPage? Resultado { get; set; }
    public Dictionary<string, Guid> Cadastrados { get; set; } = [];
    public string? Erro { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (!Buscar || !ModelState.IsValid) return;
        try
        {
            Resultado = await client.SearchAsync(Filtro, ct);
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

    public async Task<IActionResult> OnPostAdicionarAsync(string pncpId, CancellationToken ct)
    {
        try
        {
            var id = await importer.ImportAsync(pncpId, ct);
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
        ["Filtro.Modalidade"] = Filtro.Modalidade?.ToString() ?? "", ["Filtro.Termo"] = Filtro.Termo ?? ""
    };
}
