using System.Globalization;
using System.Text.Json;
using ComprasMonitor.Collector.Parsing;

namespace ComprasMonitor.Collector;

/// <summary>Página do chat já gravada em ApiRequests ("chat?page=N").</summary>
public sealed record PaginaChatCapturada(int Pagina, DateTimeOffset CapturadaEm, string Corpo);

/// <summary>
/// Trecho do chat sem captura. <see cref="De"/> nulo = do início do chat;
/// <see cref="Ate"/> nulo = até as mensagens mais recentes. <see cref="PaginaAproximada"/>
/// (contada a partir de 1) é onde o trecho começava na última captura vizinha — só uma
/// indicação, porque mensagem nova empurra todas as páginas.
/// </summary>
public sealed record LacunaChat(DateTimeOffset? De, DateTimeOffset? Ate, int? PaginaAproximada);

/// <summary>
/// Descobre quais trechos do chat ainda não foram capturados. Não basta comparar números de
/// página: a ordem é decrescente (page=0 é a mais recente, ver COMPRASGOV_API_MAPEADA.md §4.5),
/// então a "página 3" de ontem não é a de hoje. As páginas são agrupadas em blocos contíguos
/// — por mensagem em comum ou por paginação seguida na mesma visita — e o que sobra entre
/// blocos é lacuna.
/// Na dúvida acusa lacuna: por isso paginação de trás para frente só une páginas com mensagem
/// em comum (uma mensagem nova chegando no meio esconderia outra na divisa).
/// Limitação: chat filtrado por participante (<c>identificadorParticipante</c>) chega na mesma
/// rota e não é distinguido, pois a query não é gravada.
/// </summary>
public static class CoberturaChat
{
    /// <summary>Tempo máximo entre as páginas N e N+1 para valerem como a mesma leitura.</summary>
    private static readonly TimeSpan JanelaVisita = TimeSpan.FromMinutes(10);

    /// <summary>Tamanho de página observado no portal; menos que isso é a última página.</summary>
    private const int TamanhoPagina = 10;

    private sealed record Pagina(int Numero, DateTimeOffset Em, HashSet<string> Chaves, int Elementos, DateTimeOffset? Min, DateTimeOffset? Max);

    private sealed record Bloco(DateTimeOffset Min, DateTimeOffset Max, List<Pagina> Paginas);

    public static IReadOnlyList<LacunaChat> Lacunas(IEnumerable<PaginaChatCapturada> capturas)
    {
        var paginas = capturas.Select(Ler).OfType<Pagina>().OrderBy(p => p.Em).ToList();
        var blocos = Agrupar(paginas);
        if (blocos.Count == 0) return [];

        var lacunas = new List<LacunaChat>();
        if (!blocos[0].Paginas.Any(p => p.Numero == 0))
            lacunas.Add(new LacunaChat(blocos[0].Max, null, 1));

        for (var i = 0; i + 1 < blocos.Count; i++)
            lacunas.Add(new LacunaChat(blocos[i + 1].Max, blocos[i].Min, PaginaSeguinte(blocos[i])));

        var ultimo = blocos[^1];
        var chegouAoInicio = ultimo.Paginas.Any(p =>
            p.Elementos == 0 || (p.Min == ultimo.Min && p.Elementos < TamanhoPagina));
        if (!chegouAoInicio)
            lacunas.Add(new LacunaChat(null, ultimo.Min, PaginaSeguinte(ultimo)));

        return lacunas;
    }

    // Página 0-based que contém a mensagem mais antiga do bloco, +1 (a próxima), +1 (base 1).
    private static int PaginaSeguinte(Bloco bloco) =>
        bloco.Paginas.Where(p => p.Min == bloco.Min).MaxBy(p => p.Em)!.Numero + 2;

    private static Pagina? Ler(PaginaChatCapturada captura)
    {
        ChatPageParse lida;
        try { lida = ChatParser.Analisar(captura.Corpo); }
        catch (JsonException) { return null; }
        if (!lida.EstruturaReconhecida) return null;

        var datas = lida.Mensagens
            .Where(m => DateTime.TryParse(m.DataHoraTexto, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            .Select(m => new DateTimeOffset(ComprasGovIngestion.ParseBrasiliaDateTime(m.DataHoraTexto)))
            .ToList();
        // Com mensagens mas sem nenhuma data legível não há como posicionar a página.
        if (lida.Mensagens.Count > 0 && datas.Count == 0) return null;

        return new Pagina(captura.Pagina, captura.CapturadaEm,
            lida.Mensagens.Select(m => m.ChaveMensagemOrigem).ToHashSet(StringComparer.OrdinalIgnoreCase),
            lida.Mensagens.Count + lida.ElementosDescartados,
            datas.Count == 0 ? null : datas.Min(), datas.Count == 0 ? null : datas.Max());
    }

    /// <summary>Blocos contíguos, do mais recente para o mais antigo.</summary>
    private static List<Bloco> Agrupar(List<Pagina> paginas)
    {
        var pai = Enumerable.Range(0, paginas.Count).ToArray();
        int Raiz(int i) { while (pai[i] != i) i = pai[i] = pai[pai[i]]; return i; }

        var paginaPorChave = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ultimaPorNumero = new Dictionary<int, int>();
        for (var i = 0; i < paginas.Count; i++)
        {
            foreach (var chave in paginas[i].Chaves)
                if (!paginaPorChave.TryAdd(chave, i)) pai[Raiz(i)] = Raiz(paginaPorChave[chave]);

            if (ultimaPorNumero.TryGetValue(paginas[i].Numero - 1, out var anterior)
                && paginas[i].Em - paginas[anterior].Em <= JanelaVisita)
                pai[Raiz(i)] = Raiz(anterior);
            ultimaPorNumero[paginas[i].Numero] = i;
        }

        var blocos = new List<Bloco>();
        foreach (var grupo in paginas.Select((p, i) => (Pagina: p, Raiz: Raiz(i))).GroupBy(x => x.Raiz, x => x.Pagina)
                     .Where(g => g.Any(p => p.Min is not null))
                     .Select(g => new Bloco(g.Min(p => p.Min)!.Value, g.Max(p => p.Max)!.Value, g.ToList()))
                     .OrderByDescending(b => b.Max))
        {
            // Bloco contíguo que cobre um intervalo já contém o que outro traz dentro dele.
            if (blocos.Count > 0 && grupo.Max > blocos[^1].Min)
                blocos[^1] = new Bloco(
                    grupo.Min < blocos[^1].Min ? grupo.Min : blocos[^1].Min, blocos[^1].Max, [.. blocos[^1].Paginas, .. grupo.Paginas]);
            else
                blocos.Add(grupo);
        }
        return blocos;
    }
}
