using System.Text;
using System.Text.RegularExpressions;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities;

public enum OpportunityPeriod
{
    Futuros,
    Historico,
    Todos
}

/// <summary>
/// Filtros da listagem de oportunidades, escritos como IQueryable para rodar no banco (Npgsql
/// traduz COALESCE e Regex.IsMatch com IgnoreCase para "~*").
/// </summary>
/// <summary>Origem das oportunidades: murais das federações (todo portal que não é o PNCP) ou PNCP.</summary>
public enum OpportunityOrigin
{
    Todas,
    Federacoes,
    Pncp
}

public static class OpportunityFilters
{
    private static readonly Dictionary<char, string> AccentClasses = new()
    {
        ['a'] = "aáàâãäAÁÀÂÃÄ",
        ['e'] = "eéèêëEÉÈÊË",
        ['i'] = "iíìîïIÍÌÎÏ",
        ['o'] = "oóòôõöOÓÒÔÕÖ",
        ['u'] = "uúùûüUÚÙÛÜ",
        ['c'] = "cçCÇ",
        ['n'] = "nñNÑ",
    };

    /// <summary>
    /// Futuros/histórico pela data que decide se ainda dá para participar: o prazo de proposta
    /// quando o portal informa, senão a abertura/sessão, senão o início do recebimento. Sem
    /// nenhuma data a oportunidade só aparece em "Todos" — não dá para afirmar em qual lado está.
    /// </summary>
    public static IQueryable<Opportunity> ByPeriod(this IQueryable<Opportunity> query, OpportunityPeriod period, DateTimeOffset now) =>
        period switch
        {
            OpportunityPeriod.Futuros => query.Where(o => (o.ProposalEndAt ?? o.SessionAt ?? o.ProposalStartAt) >= now),
            OpportunityPeriod.Historico => query.Where(o => (o.ProposalEndAt ?? o.SessionAt ?? o.ProposalStartAt) < now),
            _ => query
        };

    /// <summary>
    /// Filtro pela data do certame: abertura da sessão, ou o prazo final das propostas quando o
    /// portal não informa a sessão (ex.: FIEB) — mesma regra de <see cref="CertameAt"/>.
    /// Limites em UTC; <paramref name="toExclusive"/> é o início do dia seguinte ao "até".
    /// Sem data do certame, a oportunidade fica fora sempre que algum limite é informado.
    /// </summary>
    public static IQueryable<Opportunity> ByCertameDate(
        this IQueryable<Opportunity> query, DateTimeOffset? from, DateTimeOffset? toExclusive)
    {
        if (from is { } inicio)
            query = query.Where(o => (o.SessionAt ?? o.ProposalEndAt) >= inicio);
        if (toExclusive is { } fim)
            query = query.Where(o => (o.SessionAt ?? o.ProposalEndAt) < fim);
        return query;
    }

    /// <summary>Data do certame exibida na lista (ver <see cref="ByCertameDate"/>).</summary>
    public static DateTimeOffset? CertameAt(Opportunity opportunity) => opportunity.SessionAt ?? opportunity.ProposalEndAt;

    public static IQueryable<Opportunity> ByOrigin(this IQueryable<Opportunity> query, OpportunityOrigin origin) => origin switch
    {
        OpportunityOrigin.Federacoes => query.Where(o => o.Portal != Domain.Connectors.PortalIds.Pncp),
        OpportunityOrigin.Pncp => query.Where(o => o.Portal == Domain.Connectors.PortalIds.Pncp),
        _ => query
    };

    /// <summary>Esfera do órgão (só o PNCP informa) — filtrar por ela deixa de fora os murais.</summary>
    public static IQueryable<Opportunity> BySphere(this IQueryable<Opportunity> query, IReadOnlyCollection<OpportunitySphere>? spheres) =>
        spheres is not { Count: > 0 } ? query : query.Where(o => o.Sphere != null && spheres.Contains(o.Sphere.Value));

    public static IQueryable<Opportunity> ByUf(this IQueryable<Opportunity> query, IReadOnlyCollection<string>? ufs) =>
        ufs is not { Count: > 0 } ? query : query.Where(o => o.Uf != null && ufs.Contains(o.Uf));

    public static IQueryable<Opportunity> ByCity(this IQueryable<Opportunity> query, IReadOnlyCollection<string>? cities) =>
        cities is not { Count: > 0 } ? query : query.Where(o => o.City != null && cities.Contains(o.City));

    /// <summary>Agrupa por esfera na ordem Federal, Estadual, Municipal, Distrital e, por último,
    /// as sem esfera (murais) — a mesma nas telas e no resumo por e-mail. Mantém a ordem de
    /// <paramref name="items"/> dentro de cada grupo.</summary>
    public static IEnumerable<(string Titulo, List<Opportunity> Itens)> PorEsfera(IEnumerable<Opportunity> items) =>
        items.GroupBy(o => o.Sphere)
            .OrderBy(g => g.Key is null ? int.MaxValue : (int)g.Key)
            .Select(g => (SphereLabel(g.Key), g.ToList()));

    /// <summary>Subdivide por UF, em ordem alfabética e com as sem UF por último. Mantém a ordem de
    /// <paramref name="items"/> dentro de cada grupo.</summary>
    public static IEnumerable<(string Titulo, List<Opportunity> Itens)> PorUf(IEnumerable<Opportunity> items) =>
        items.GroupBy(o => string.IsNullOrWhiteSpace(o.Uf) ? null : o.Uf.Trim().ToUpperInvariant())
            .OrderBy(g => g.Key is null)
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (g.Key ?? "Sem UF informada", g.ToList()));

    public static string SphereLabel(OpportunitySphere? sphere) => sphere switch
    {
        OpportunitySphere.Federal => "Federal",
        OpportunitySphere.Estadual => "Estadual",
        OpportunitySphere.Municipal => "Municipal",
        OpportunitySphere.Distrital => "Distrital",
        _ => "Sem esfera informada"
    };

    /// <summary>Só oportunidades em que o RelevanceEngine encontrou alguma palavra-chave
    /// configurada (há OpportunityKeywordHit) — independe do score.</summary>
    public static IQueryable<Opportunity> ByKeywordHit(this IQueryable<Opportunity> query, bool onlyWithHits) =>
        onlyWithHits ? query.Where(o => o.KeywordHits.Any()) : query;

    /// <summary>
    /// Busca livre: cada termo (separado por espaço) precisa aparecer em algum dos campos de
    /// texto, sem diferenciar maiúsculas nem acentos ("camera" acha "Câmeras").
    /// </summary>
    public static IQueryable<Opportunity> BySearch(this IQueryable<Opportunity> query, string? text)
    {
        foreach (var term in (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pattern = AccentInsensitivePattern(term);
            if (pattern.Length == 0)
                continue;

            query = query.Where(o =>
                (o.Object != null && Regex.IsMatch(o.Object, pattern, RegexOptions.IgnoreCase)) ||
                (o.Title != null && Regex.IsMatch(o.Title, pattern, RegexOptions.IgnoreCase)) ||
                (o.Description != null && Regex.IsMatch(o.Description, pattern, RegexOptions.IgnoreCase)) ||
                (o.ProcessNumber != null && Regex.IsMatch(o.ProcessNumber, pattern, RegexOptions.IgnoreCase)) ||
                (o.BuyerEntity != null && Regex.IsMatch(o.BuyerEntity, pattern, RegexOptions.IgnoreCase)));
        }

        return query;
    }

    /// <summary>Regex que casa o termo com qualquer acentuação/caixa: "câmera" → "c[aá…]m[eé…]r[aá…]".
    /// Só usa classes de caracteres e escapes literais, compatível com .NET e com o regex do Postgres.</summary>
    public static string AccentInsensitivePattern(string term)
    {
        var sb = new StringBuilder();
        foreach (var c in KeywordNormalizer.Normalize(term))
        {
            if (AccentClasses.TryGetValue(c, out var variants))
                sb.Append('[').Append(variants).Append(']');
            else if (char.IsLetterOrDigit(c))
                sb.Append(c);
            else
                sb.Append('\\').Append(c);
        }

        return sb.ToString();
    }
}
