using System.Globalization;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace ComprasMonitor.Collector.Opportunities.Fieg;

public sealed record FiegListRow(
    string ExternalId, string DetailPath, string Title, string? Modality, string? Number, string? Entity,
    string? Status, string Object, DateTimeOffset? OpeningAt);

public sealed record FiegListPage(IReadOnlyList<FiegListRow> Rows, int? TotalItems);

/// <summary>
/// Parser das listagens Licitacao.do e Cotacao.do do portal da FIEG (Java/Struts + displaytag,
/// Simber Tecnologia). As duas páginas compartilham a mesma marcação: ul.licitacoesLista com um
/// li por processo, div.data com a abertura, span.titu com "Modalidade nº 000/0000 - Entidade" e
/// um link a.visualizarLic com vo.codigo (id estável do processo). O total vem no banner do
/// displaytag ("36 itens encontrado(s), mostrando 1 a 20." ou "10 itens encontrados, mostrando
/// todos.") — é ele que diz quantas páginas buscar.
/// </summary>
public static partial class FiegListParser
{
    // Datas do portal são exibidas sem timezone; o portal é operado em Goiânia (-03:00).
    private static readonly TimeSpan BrasiliaOffset = TimeSpan.FromHours(-3);

    [GeneratedRegex(@"(\d+)\s+ite(?:ns|m)\s+encontrado")]
    private static partial Regex TotalPattern();

    // "RCA Disputa Aberta nº 008/2026 - Conjunto", "Cotação nº 026/0000 - SESI (Finalizada)"
    [GeneratedRegex(@"^(?<modalidade>.+?)\s+n[ºo°]\s*(?<numero>\S+)\s+-\s+(?<entidade>[^(]+?)\s*(?:\((?<status>[^)]+)\))?$")]
    private static partial Regex TitlePattern();

    [GeneratedRegex(@"vo\.codigo=(\d+)")]
    private static partial Regex CodigoPattern();

    [GeneratedRegex(@"(\d{2}:\d{2})")]
    private static partial Regex HourPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static FiegListPage Parse(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var banner = doc.DocumentNode.SelectSingleNode("//span[@class='pagebanner']")?.InnerText;
        var totalMatch = banner is null ? null : TotalPattern().Match(banner);
        int? total = totalMatch is { Success: true } ? int.Parse(totalMatch.Groups[1].Value) : null;

        var items = doc.DocumentNode.SelectNodes("//ul[contains(@class,'licitacoesLista')]/li");
        if (items is null)
            return new FiegListPage([], total);

        var rows = new List<FiegListRow>();
        foreach (var li in items)
        {
            var detailPath = HtmlEntity.DeEntitize(li.SelectSingleNode(".//a[contains(@class,'visualizarLic')]")?.GetAttributeValue("href", null) ?? string.Empty);
            var codigo = CodigoPattern().Match(detailPath);
            if (!codigo.Success)
                continue;

            var title = Clean(li.SelectSingleNode(".//span[@class='titu']")?.InnerText) ?? string.Empty;
            var objeto = Clean(li.SelectSingleNode(".//div[@class='tituDesc']/p")?.InnerText) ?? string.Empty;

            var titleMatch = TitlePattern().Match(title);
            var status = titleMatch.Success && titleMatch.Groups["status"].Success
                ? titleMatch.Groups["status"].Value.Trim()
                : null;

            var dataNode = li.SelectSingleNode(".//div[@class='data']");
            var day = Clean(dataNode?.SelectSingleNode(".//span[@class='maior']")?.InnerText);
            var hour = dataNode is null ? null : HourPattern().Match(HtmlEntity.DeEntitize(dataNode.InnerText));

            rows.Add(new FiegListRow(
                ExternalId: codigo.Groups[1].Value,
                DetailPath: detailPath,
                Title: status is null ? title : title[..title.LastIndexOf('(')].TrimEnd(),
                Modality: titleMatch.Success ? titleMatch.Groups["modalidade"].Value : null,
                Number: titleMatch.Success ? titleMatch.Groups["numero"].Value : null,
                Entity: titleMatch.Success ? titleMatch.Groups["entidade"].Value.Trim() : null,
                Status: status,
                Object: objeto,
                OpeningAt: ParseDate(day, hour is { Success: true } ? hour.Value : null)));
        }

        return new FiegListPage(rows, total);
    }

    private static string? Clean(string? text)
    {
        if (text is null)
            return null;
        var value = Whitespace().Replace(HtmlEntity.DeEntitize(text).Replace(' ', ' '), " ").Trim();
        return value.Length == 0 ? null : value;
    }

    private static DateTimeOffset? ParseDate(string? day, string? hour)
    {
        if (day is null)
            return null;

        // Convertida para UTC antes de sair do parser: Npgsql só aceita "timestamp with time
        // zone" com offset 0 (mesma regra do FiebListParser).
        return DateTime.TryParseExact($"{day} {hour ?? "00:00"}", "dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? new DateTimeOffset(parsed, BrasiliaOffset).ToUniversalTime()
            : null;
    }
}
