using System.Globalization;
using System.Text.RegularExpressions;
using ComprasMonitor.Domain.Connectors;
using HtmlAgilityPack;

namespace ComprasMonitor.Collector.Opportunities.Fieb;

public sealed record FiebDetail(
    string? Modality,
    string? BuyerEntity,
    string? BuyerUnit,
    string? ProcessType,
    DateTimeOffset? ProposalStartAt,
    DateTimeOffset? ProposalEndAt,
    IReadOnlyList<NormalizedItem> Items,
    IReadOnlyList<NormalizedDocument> Documents);

/// <summary>
/// Parser do detalhe de /processos/{id} e /cotacao/{id} — busca por rótulo (label) e classe
/// estável, nunca por posição/nth-child (ver spec "identificar mudanças no layout").
/// </summary>
public static class FiebDetailParser
{
    private static readonly TimeSpan BrasiliaOffset = TimeSpan.FromHours(-3);

    public static FiebDetail Parse(string html, string baseUrl)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var modality = LabelValue(doc, "Modalidade");
        var processType = CleanWhitespace(LabelValue(doc, "Tipo de Compra"));
        var start = ParseDetailDate(LabelValue(doc, "Início das Propostas") ?? LabelValue(doc, "Data de abertura"));
        var end = ParseDetailDate(LabelValue(doc, "Término das Propostas") ?? LabelValue(doc, "Data de encerramento"));

        string? buyerEntity = null;
        string? buyerUnit = null;
        var buyerLi = doc.DocumentNode.SelectSingleNode(
            "//label[contains(text(),'Entidade') and contains(text(),'Unidade Compradora')]/following-sibling::ul//li[1]");
        if (buyerLi is not null)
        {
            var spans = buyerLi.SelectNodes(".//span");
            if (spans is { Count: > 0 })
            {
                buyerEntity = CleanWhitespace(spans[0].InnerText);
                buyerUnit = spans.Count > 1 ? CleanWhitespace(HtmlEntity.DeEntitize(spans[^1].InnerText)) : null;
            }
        }

        var items = new List<NormalizedItem>();
        var itemRows = doc.DocumentNode.SelectNodes("//table[contains(@class,'table-itens')]/tbody/tr");
        if (itemRows is not null)
        {
            var number = 1;
            foreach (var row in itemRows)
            {
                var cells = row.SelectNodes("./td");
                if (cells is not { Count: >= 4 })
                    continue;

                var descriptionNode = cells[1].SelectSingleNode(".//span");
                var description = HtmlEntity.DeEntitize(
                    descriptionNode?.GetAttributeValue("title", null) ?? descriptionNode?.InnerText ?? cells[1].InnerText);
                description = CleanWhitespace(description);

                var quantityText = CleanWhitespace(cells[2].InnerText).Replace(".", "").Replace(",", ".");
                decimal.TryParse(quantityText, NumberStyles.Any, CultureInfo.InvariantCulture, out var quantity);
                var unit = CleanWhitespace(cells[3].InnerText);

                items.Add(new NormalizedItem(number++, description, quantity, string.IsNullOrWhiteSpace(unit) ? null : unit));
            }
        }

        var documents = new List<NormalizedDocument>();
        var anexoLinks = doc.DocumentNode.SelectNodes("//a[contains(@href,'handler=DownloadAnexo')]");
        if (anexoLinks is not null)
        {
            foreach (var link in anexoLinks)
            {
                var name = CleanWhitespace(HtmlEntity.DeEntitize(
                    link.SelectSingleNode(".//span")?.InnerText ?? link.InnerText));
                var href = link.GetAttributeValue("href", null);
                if (string.IsNullOrWhiteSpace(href))
                    continue;

                var absoluteUrl = new Uri(new Uri(baseUrl), href).ToString();
                documents.Add(new NormalizedDocument(name, "Anexo", absoluteUrl, null));
            }
        }

        return new FiebDetail(modality, buyerEntity, buyerUnit, processType, start, end, items, documents);
    }

    private static string? LabelValue(HtmlDocument doc, string labelText)
    {
        var label = doc.DocumentNode.SelectSingleNode($"//label[normalize-space(text())='{labelText}']");
        var valueNode = label?.SelectSingleNode("following-sibling::*[self::p or self::div][1]");
        return valueNode is null ? null : CleanWhitespace(HtmlEntity.DeEntitize(valueNode.InnerText));
    }

    private static DateTimeOffset? ParseDetailDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        // Formatos observados: "dd/MM/yyyy HH:mm" no detalhe, "dd/MM/yy HH:mm" na listagem.
        // Convertida para UTC antes de sair do parser: Npgsql só aceita "timestamp with time
        // zone" com offset 0.
        return DateTime.TryParseExact(text, ["dd/MM/yyyy HH:mm", "dd/MM/yy HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? new DateTimeOffset(parsed, BrasiliaOffset).ToUniversalTime()
            : null;
    }

    private static string CleanWhitespace(string? text) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty : Regex.Replace(text.Trim(), @"\s+", " ");
}
