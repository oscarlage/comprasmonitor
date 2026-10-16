using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Oportunidades;

/// <summary>
/// Tabela dinâmica sobre todas as oportunidades coletadas: o usuário escolhe a dimensão das
/// linhas e a das colunas e filtra por período de coleta, portal, esfera, UF e relevância.
/// Cálculo em <see cref="AnaliseOportunidades"/>.
/// </summary>
public class AnaliseModel(ComprasMonitorDbContext db) : PageModel
{
    /// <summary>Colunas além disso viram tabela ilegível; o resto é somado em "Outros".</summary>
    public const int MaxColunas = 15;

    [BindProperty(SupportsGet = true)] public DimensaoAnalise Linhas { get; set; } = DimensaoAnalise.Uf;
    [BindProperty(SupportsGet = true)] public DimensaoAnalise Colunas { get; set; } = DimensaoAnalise.Nenhuma;
    [BindProperty(SupportsGet = true)] public DateOnly? De { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? Ate { get; set; }
    [BindProperty(SupportsGet = true)] public List<string> Portal { get; set; } = [];
    [BindProperty(SupportsGet = true)] public List<OpportunitySphere> Esfera { get; set; } = [];
    [BindProperty(SupportsGet = true)] public List<string> Uf { get; set; } = [];
    [BindProperty(SupportsGet = true)] public int RelevanciaMinima { get; set; }

    public List<string> PortaisDisponiveis { get; set; } = [];
    public TabelaDinamica Tabela { get; set; } = null!;
    /// <summary>Colunas exibidas (as <see cref="MaxColunas"/> maiores; o restante vira "Outros").</summary>
    public List<string> ColunasVisiveis { get; set; } = [];
    public bool TemOutros { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (Linhas == DimensaoAnalise.Nenhuma) Linhas = DimensaoAnalise.Uf;
        if (Colunas == Linhas) Colunas = DimensaoAnalise.Nenhuma;
        PortaisDisponiveis = await db.Opportunities.AsNoTracking().Select(o => o.Portal).Distinct().OrderBy(p => p).ToListAsync(ct);

        var filtro = new FiltroAnalise(
            De is { } de ? BrasiliaTime.ToUtc(de.ToDateTime(TimeOnly.MinValue)) : null,
            Ate is { } ate ? BrasiliaTime.ToUtc(ate.AddDays(1).ToDateTime(TimeOnly.MinValue)) : null,
            Portal, Esfera, Uf, RelevanciaMinima);
        Tabela = await AnaliseOportunidades.CalcularAsync(
            db.Opportunities.AsNoTracking(), db.OpportunityKeywordHits.AsNoTracking(), filtro, Linhas, Colunas, ct);
        ColunasVisiveis = Tabela.Colunas.Take(MaxColunas).ToList();
        TemOutros = Tabela.Colunas.Count > MaxColunas;
    }

    public int Outros(string linha) =>
        Tabela.Colunas.Skip(MaxColunas).Sum(c => Tabela.Celulas.GetValueOrDefault((linha, c)));

    /// <summary>Exporta a tabela atual em CSV (separador ";" para abrir direto no Excel em pt-BR).</summary>
    public async Task<IActionResult> OnGetCsvAsync(CancellationToken ct)
    {
        await OnGetAsync(ct);
        var sb = new System.Text.StringBuilder();
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        sb.AppendLine(string.Join(';', new[] { Q(AnaliseOportunidades.Label(Linhas)) }
            .Concat(Colunas == DimensaoAnalise.Nenhuma ? [] : Tabela.Colunas.Select(Q)).Append("Total")));
        foreach (var l in Tabela.Linhas)
        {
            var valores = Colunas == DimensaoAnalise.Nenhuma ? [] : Tabela.Colunas.Select(c => Tabela.Celulas.GetValueOrDefault((l, c)).ToString());
            sb.AppendLine(string.Join(';', new[] { Q(l) }.Concat(valores).Append(Tabela.TotalLinha[l].ToString())));
        }
        var bytes = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv", $"analise-oportunidades-{DateTime.UtcNow:yyyyMMdd}.csv");
    }
}
