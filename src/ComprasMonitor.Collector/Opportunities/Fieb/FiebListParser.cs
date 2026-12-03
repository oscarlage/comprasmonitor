using System.Globalization;
using HtmlAgilityPack;

namespace ComprasMonitor.Collector.Opportunities.Fieb;

/// <summary>
/// Parser da listagem de /processos e /cotacoes do SCA da FIEB — as duas páginas compartilham a
/// mesma marcação (linha com data-href, span.processo-numero, badge de status, div.processo-objeto
/// e dois blocos .data-info com as datas). Usa classes/atributos estáveis, nunca nth-child (ver
/// spec "identificar mudanças no layout" — se o portal mudar essas classes, o teste com a fixture
/// real aponta exatamente aqui, não silenciosamente).
/// </summary>
public static class FiebListParser
{
    // Datas do SCA são exibidas sem timezone explícito; o portal é operado no Brasil
    // (America/Sao_Paulo). Assumimos -03:00 de forma explícita em vez de inferir UTC.
    private static readonly TimeSpan BrasiliaOffset = TimeSpan.FromHours(-3);

    public static IReadOnlyList<FiebListRow> Parse(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var rows = doc.DocumentNode.SelectNodes("//tbody[@id='tableBody']/tr[@data-href]");
        if (rows is null)
            return [];

        var result = new List<FiebListRow>();
        foreach (var row in rows)
        {
            var detailPath = row.GetAttributeValue("data-href", null);
            if (string.IsNullOrWhiteSpace(detailPath))
                continue;

            var externalId = detailPath.TrimEnd('/').Split('/').Last();
            var number = row.SelectSingleNode(".//span[@class='processo-numero']")?.InnerText.Trim();
            var modality = row.SelectSingleNode(".//span[@class='processo-modalidade']")?.InnerText.Trim();
            var status = row.SelectSingleNode(".//span[contains(@class,'badge')]")?.InnerText.Trim();
            var objeto = HtmlEntity.DeEntitize(row.SelectSingleNode(".//div[@class='processo-objeto']")?.InnerText.Trim() ?? string.Empty);

            var dateSpans = row.SelectNodes(".//div[contains(@class,'data-info')]/span");
            var startAt = ParseDate(dateSpans?.ElementAtOrDefault(0)?.InnerText);
            var endAt = ParseDate(dateSpans?.ElementAtOrDefault(1)?.InnerText);

            result.Add(new FiebListRow(externalId, detailPath, number, string.IsNullOrWhiteSpace(modality) ? null : modality,
                status, objeto, startAt, endAt));
        }

        return result;
    }

    private static DateTimeOffset? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        // Convertida para UTC antes de sair do parser: Npgsql só aceita "timestamp with time
        // zone" com offset 0 (ver ComprasMonitorDbContext + Npgsql.Internal.Converters).
        return DateTime.TryParseExact(text.Trim(), "dd/MM/yy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? new DateTimeOffset(parsed, BrasiliaOffset).ToUniversalTime()
            : null;
    }
}
