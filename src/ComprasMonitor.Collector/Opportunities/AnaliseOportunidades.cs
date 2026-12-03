using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector.Opportunities;

/// <summary>Dimensões que a tabela dinâmica da aba Análise cruza.</summary>
public enum DimensaoAnalise
{
    Nenhuma,
    Regiao,
    Uf,
    Portal,
    Esfera,
    Tipo,
    Modalidade,
    Mes,
    Relevancia,
}

public sealed record FiltroAnalise(
    DateTimeOffset? De = null, DateTimeOffset? AteExclusivo = null,
    IReadOnlyCollection<string>? Portais = null, IReadOnlyCollection<OpportunitySphere>? Esferas = null,
    IReadOnlyCollection<string>? Ufs = null, int RelevanciaMinima = 0);

public sealed record TabelaDinamica(
    IReadOnlyList<string> Linhas, IReadOnlyList<string> Colunas,
    IReadOnlyDictionary<(string Linha, string Coluna), int> Celulas,
    IReadOnlyDictionary<string, int> TotalLinha, IReadOnlyDictionary<string, int> TotalColuna, int Total);

/// <summary>
/// Tabela dinâmica sobre todas as oportunidades coletadas (globais). Agrupa no banco pelas
/// colunas brutas (UF, portal, esfera, modalidade, mês, nível) e só depois cruza em memória —
/// assim qualquer par de dimensões usa a mesma consulta, sem montar expressões dinâmicas, e o
/// volume que sai do banco é de grupos (milhares), não de oportunidades (dezenas de milhares).
/// "Tipo" é a palavra-chave encontrada: uma oportunidade com várias palavras conta em cada uma,
/// por isso os totais dessa dimensão contam oportunidades distintas e não somam as células.
/// O mês é o da primeira coleta (FirstSeenAt), em UTC — a diferença para Brasília é irrelevante
/// numa agregação mensal.
/// </summary>
public static class AnaliseOportunidades
{
    public const string Vazio = "(não informado)";

    private sealed record Grupo(Guid? Id, string? Uf, string Portal, OpportunitySphere? Esfera, string? Modalidade,
        int Ano, int Mes, RelevanceLevel Nivel, string? Tipo, int Quantidade);

    public static IQueryable<Opportunity> Filtrar(IQueryable<Opportunity> query, FiltroAnalise f)
    {
        if (f.De is { } de) query = query.Where(o => o.FirstSeenAt >= de);
        if (f.AteExclusivo is { } ate) query = query.Where(o => o.FirstSeenAt < ate);
        if (f.Portais is { Count: > 0 } portais) query = query.Where(o => portais.Contains(o.Portal));
        if (f.Esferas is { Count: > 0 } esferas) query = query.Where(o => o.Sphere != null && esferas.Contains(o.Sphere.Value));
        if (f.Ufs is { Count: > 0 } ufs) query = query.Where(o => o.Uf != null && ufs.Contains(o.Uf));
        if (f.RelevanciaMinima > 0) query = query.Where(o => o.RelevanceScore >= f.RelevanciaMinima);
        return query;
    }

    public static async Task<TabelaDinamica> CalcularAsync(
        IQueryable<Opportunity> oportunidades, IQueryable<OpportunityKeywordHit> hits, FiltroAnalise filtro,
        DimensaoAnalise linha, DimensaoAnalise coluna, CancellationToken ct = default)
    {
        var filtradas = Filtrar(oportunidades, filtro);
        var usaTipo = linha == DimensaoAnalise.Tipo || coluna == DimensaoAnalise.Tipo;
        // Ano/mês só entram no agrupamento quando pedidos: multiplicam os grupos (e o SQLite dos
        // testes não traduz DateTimeOffset.Year).
        var usaMes = linha == DimensaoAnalise.Mes || coluna == DimensaoAnalise.Mes;
        List<Grupo> grupos;
        if (!usaTipo)
        {
            grupos = usaMes
                ? (await filtradas
                    .GroupBy(o => new { o.Uf, o.Portal, o.Sphere, o.Modality, o.FirstSeenAt.Year, o.FirstSeenAt.Month, o.RelevanceLevel })
                    .Select(g => new { g.Key, N = g.Count() })
                    .ToListAsync(ct))
                    .Select(g => new Grupo(null, g.Key.Uf, g.Key.Portal, g.Key.Sphere, g.Key.Modality, g.Key.Year, g.Key.Month, g.Key.RelevanceLevel, null, g.N))
                    .ToList()
                : (await filtradas
                    .GroupBy(o => new { o.Uf, o.Portal, o.Sphere, o.Modality, o.RelevanceLevel })
                    .Select(g => new { g.Key, N = g.Count() })
                    .ToListAsync(ct))
                    .Select(g => new Grupo(null, g.Key.Uf, g.Key.Portal, g.Key.Sphere, g.Key.Modality, 0, 0, g.Key.RelevanceLevel, null, g.N))
                    .ToList();
        }
        else
        {
            // Uma linha por (oportunidade, palavra): o Id é preciso para contar distintas nos totais.
            grupos = usaMes
                ? (await hits
                    .Join(filtradas, h => h.OpportunityId, o => o.Id, (h, o) => new
                    {
                        o.Id, o.Uf, o.Portal, o.Sphere, o.Modality, o.FirstSeenAt.Year, o.FirstSeenAt.Month, o.RelevanceLevel, h.Keyword,
                    })
                    .Distinct()
                    .ToListAsync(ct))
                    .Select(g => new Grupo(g.Id, g.Uf, g.Portal, g.Sphere, g.Modality, g.Year, g.Month, g.RelevanceLevel, g.Keyword, 1))
                    .ToList()
                : (await hits
                    .Join(filtradas, h => h.OpportunityId, o => o.Id, (h, o) => new
                    {
                        o.Id, o.Uf, o.Portal, o.Sphere, o.Modality, o.RelevanceLevel, h.Keyword,
                    })
                    .Distinct()
                    .ToListAsync(ct))
                    .Select(g => new Grupo(g.Id, g.Uf, g.Portal, g.Sphere, g.Modality, 0, 0, g.RelevanceLevel, g.Keyword, 1))
                    .ToList();
        }

        var celulas = new Dictionary<(string, string), int>();
        var idsLinha = new Dictionary<string, HashSet<Guid>>();
        var idsColuna = new Dictionary<string, HashSet<Guid>>();
        var somaLinha = new Dictionary<string, int>();
        var somaColuna = new Dictionary<string, int>();
        var idsTotal = new HashSet<Guid>();
        var somaTotal = 0;
        foreach (var g in grupos)
        {
            var l = Chave(g, linha);
            var c = Chave(g, coluna);
            celulas[(l, c)] = celulas.GetValueOrDefault((l, c)) + g.Quantidade;
            somaLinha[l] = somaLinha.GetValueOrDefault(l) + g.Quantidade;
            somaColuna[c] = somaColuna.GetValueOrDefault(c) + g.Quantidade;
            somaTotal += g.Quantidade;
            if (g.Id is { } id)
            {
                Adicionar(idsLinha, l, id);
                Adicionar(idsColuna, c, id);
                idsTotal.Add(id);
            }
        }

        if (usaTipo)
        {
            // Células e totais contam oportunidades distintas; a dimensão Tipo repete a oportunidade.
            celulas = grupos.GroupBy(g => (Chave(g, linha), Chave(g, coluna)))
                .ToDictionary(x => x.Key, x => x.Select(g => g.Id).Distinct().Count());
            somaLinha = idsLinha.ToDictionary(x => x.Key, x => x.Value.Count);
            somaColuna = idsColuna.ToDictionary(x => x.Key, x => x.Value.Count);
            somaTotal = idsTotal.Count;
        }

        return new TabelaDinamica(
            Ordenar(somaLinha, linha), Ordenar(somaColuna, coluna), celulas, somaLinha, somaColuna, somaTotal);
    }

    private static void Adicionar(Dictionary<string, HashSet<Guid>> mapa, string chave, Guid id)
    {
        if (!mapa.TryGetValue(chave, out var set)) mapa[chave] = set = [];
        set.Add(id);
    }

    /// <summary>Mês e relevância seguem a ordem natural; as demais, do maior total para o menor.</summary>
    private static List<string> Ordenar(Dictionary<string, int> totais, DimensaoAnalise d) => d switch
    {
        DimensaoAnalise.Mes => totais.Keys.Order().ToList(),
        DimensaoAnalise.Relevancia => totais.Keys
            .OrderByDescending(k => Enum.GetValues<RelevanceLevel>().Select(NivelLabel).ToList().IndexOf(k)).ToList(),
        _ => totais.OrderByDescending(x => x.Value).ThenBy(x => x.Key).Select(x => x.Key).ToList(),
    };

    private static string Chave(Grupo g, DimensaoAnalise d) => d switch
    {
        DimensaoAnalise.Nenhuma => "Total",
        DimensaoAnalise.Regiao => Regiao(g.Uf),
        DimensaoAnalise.Uf => g.Uf ?? Vazio,
        DimensaoAnalise.Portal => g.Portal,
        DimensaoAnalise.Esfera => OpportunityFilters.SphereLabel(g.Esfera),
        DimensaoAnalise.Tipo => g.Tipo ?? Vazio,
        DimensaoAnalise.Modalidade => string.IsNullOrWhiteSpace(g.Modalidade) ? Vazio : g.Modalidade.Trim(),
        DimensaoAnalise.Mes => $"{g.Ano:0000}-{g.Mes:00}",
        DimensaoAnalise.Relevancia => NivelLabel(g.Nivel),
        _ => Vazio,
    };

    public static string NivelLabel(RelevanceLevel n) => n switch
    {
        RelevanceLevel.MuitoAlta => "Muito alta",
        RelevanceLevel.Alta => "Alta",
        RelevanceLevel.Analisar => "Analisar",
        _ => "Baixa",
    };

    public static string Regiao(string? uf) =>
        uf is null ? Vazio : RegioesBrasil.Ufs.FirstOrDefault(r => r.Value.Contains(uf)).Key ?? Vazio;

    public static string Label(DimensaoAnalise d) => d switch
    {
        DimensaoAnalise.Nenhuma => "(nenhuma)",
        DimensaoAnalise.Regiao => "Região",
        DimensaoAnalise.Uf => "UF",
        DimensaoAnalise.Portal => "Portal",
        DimensaoAnalise.Esfera => "Esfera",
        DimensaoAnalise.Tipo => "Tipo de item (palavra-chave)",
        DimensaoAnalise.Modalidade => "Modalidade",
        DimensaoAnalise.Mes => "Mês da coleta",
        DimensaoAnalise.Relevancia => "Relevância",
        _ => d.ToString(),
    };
}
