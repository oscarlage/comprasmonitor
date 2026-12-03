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

    /// <summary>Fatias da pizza; o resto vira "Outros" para a pizza continuar legível.</summary>
    public const int MaxFatias = 8;
    public const int MaxBarras = 20;
    /// <summary>Séries do gráfico de barras empilhado (colunas da tabela cruzada).</summary>
    public const int MaxSeries = 8;

    /// <summary>
    /// Dados dos gráficos (nomes em minúsculas, lidos pelo script da página). Pizza: total de cada
    /// linha. Barras: as <see cref="MaxBarras"/> maiores linhas, empilhadas pelas colunas quando há
    /// cruzamento (as menores colunas somadas em "Outros").
    /// </summary>
    public object DadosGraficos()
    {
        var t = Tabela;
        var fatias = t.Linhas.Take(MaxFatias).Select(l => (l, t.TotalLinha[l])).ToList();
        if (t.Linhas.Count > MaxFatias) fatias.Add(("Outros", t.Linhas.Skip(MaxFatias).Sum(l => t.TotalLinha[l])));

        var linhas = t.Linhas.Take(MaxBarras).ToList();
        object[] series;
        if (Colunas == DimensaoAnalise.Nenhuma)
            series = [new { nome = "Oportunidades", valores = linhas.Select(l => t.TotalLinha[l]) }];
        else
        {
            var cols = t.Colunas.Take(MaxSeries).ToList();
            var resto = t.Colunas.Skip(MaxSeries).ToList();
            series = cols.Select(c => (object)new { nome = c, valores = linhas.Select(l => t.Celulas.GetValueOrDefault((l, c))) })
                .Concat(resto.Count == 0 ? [] : [new { nome = "Outros", valores = linhas.Select(l => resto.Sum(c => t.Celulas.GetValueOrDefault((l, c)))) }])
                .ToArray();
        }

        return new
        {
            pizza = new { rotulos = fatias.Select(f => f.Item1), valores = fatias.Select(f => f.Item2) },
            barras = new { rotulos = linhas, series },
        };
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
