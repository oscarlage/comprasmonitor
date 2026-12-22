using System.Globalization;
using ComprasMonitor.Domain;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using ComprasMonitor.Web.Infrastructure.Relatorio;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ComprasMonitor.Web.Pages.Processos;

/// <summary>Relatório consolidado do processo — página para impressão/PDF e planilha Excel.
/// Ver <see cref="ProcessoRelatorioBuilder"/>.</summary>
public class RelatorioModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany) : PageModel
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public ProcessoRelatorio Relatorio { get; private set; } = null!;

    /// <summary>Só os itens que a empresa disputa (<see cref="ItensFavoritos"/>) — página e Excel.</summary>
    [BindProperty(SupportsGet = true)] public bool SoFavoritos { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var relatorio = await ProcessoRelatorioBuilder.BuildAsync(db, id, currentCompany.CompanyId, SoFavoritos, ct);
        if (relatorio is null) return NotFound();
        Relatorio = relatorio;
        return Page();
    }

    public async Task<IActionResult> OnGetExcelAsync(Guid id, CancellationToken ct)
    {
        var relatorio = await ProcessoRelatorioBuilder.BuildAsync(db, id, currentCompany.CompanyId, SoFavoritos, ct);
        if (relatorio is null) return NotFound();
        var bytes = ProcessoRelatorioExcel.Gerar(relatorio);
        var p = relatorio.Processo;
        var nome = p.ComprasGovId is not null ? $"{p.Numero}-{p.Ano}-uasg{p.Uasg}" : p.Id.ToString("N")[..8];
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"relatorio-{nome}{(SoFavoritos ? "-favoritos" : "")}.xlsx");
    }

    public static string Moeda(decimal? v) => v?.ToString("C2", PtBr) ?? "—";
    public static string Pct(decimal? v) => v?.ToString("P1", PtBr) ?? "—";
    /// <summary>Diferença com sinal: "0,0%" na referência, "+12,3%" acima dela.</summary>
    public static string Diferenca(decimal? v) => v switch
    {
        null => "—",
        0 => "0,0%",
        > 0 => "+" + v.Value.ToString("P1", PtBr),
        _ => v.Value.ToString("P1", PtBr),
    };
    public static string Hora(DateTimeOffset? v) => v is { } d ? BrasiliaTime.Format(d) : "—";

    public static string Quando(EventoRelatorio e) =>
        e.QuandoEmUtc ? BrasiliaTime.Format(e.Quando) : e.Quando.ToString("dd/MM/yyyy HH:mm");

    public static string Licitante(Domain.Entities.Participant l) => $"{l.Nome} ({FormatarDocumento(l.Identificacao)})";

    public static string FormatarDocumento(string documento)
    {
        var d = new string(documento.Where(char.IsDigit).ToArray());
        return d.Length == 14 ? $"{d[..2]}.{d[2..5]}.{d[5..8]}/{d[8..12]}-{d[12..]}"
            : d.Length == 11 ? $"{d[..3]}.{d[3..6]}.{d[6..9]}-{d[9..]}"
            : documento;
    }

    public static string ItemRotulo(Domain.Entities.ProcessItem i) => ProcessoRelatorioExcel.ItemRotulo(i);
}
