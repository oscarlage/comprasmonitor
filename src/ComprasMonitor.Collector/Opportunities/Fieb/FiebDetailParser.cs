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
    IReadOnlyList<NormalizedDocument> Documents)
{
    /// <summary>Descrição longa do cabeçalho (atributo title do hero).</summary>
    public string? Objeto { get; init; }
    public string? NumeroEdital { get; init; }
    /// <summary>"Por Lote" | "Por Item" — texto cru do card "Critério".</summary>
    public string? Criterio { get; init; }
    /// <summary>Card "Valor Estimado" — o portal exibe arredondado ao real ("R$ 122.743").
    /// Ausente em processos sem valor divulgado.</summary>
    public decimal? ValorEstimado { get; init; }
    /// <summary>Datas como exibidas no portal (Brasília, sem fuso) — "dd/MM/yyyy HH:mm".</summary>
    public string? ProposalStartTexto { get; init; }
    public string? ProposalEndTexto { get; init; }
    /// <summary>Critério por lote: itens agrupados. Vazio quando o critério é por item.</summary>
    public IReadOnlyList<FiebLote> Lotes { get; init; } = [];
    /// <summary>Critério por item: itens sem lote. Vazio quando o critério é por lote.</summary>
    public IReadOnlyList<FiebItem> ItensAvulsos { get; init; } = [];
    public IReadOnlyList<FiebEsclarecimento> Esclarecimentos { get; init; } = [];
    /// <summary>Mesmos anexos de <see cref="Documents"/>, com o formato/tamanho exibido ("PDF • 2.5 MB").</summary>
    public IReadOnlyList<FiebDocumento> Documentos { get; init; } = [];
}

public sealed record FiebDocumento(string Nome, string Url, string? Info);

public sealed record FiebLote(string Codigo, string? Descricao, IReadOnlyList<FiebItem> Itens);

/// <param name="Codigo">Código do item no SCA (ex.: "23888", "10929023860").</param>
public sealed record FiebItem(string Codigo, string Descricao, decimal? Quantidade, string? Unidade);

/// <param name="DataHoraTexto">Como exibida no portal (Brasília, sem fuso) — "dd/MM/yyyy HH:mm".</param>
public sealed record FiebEsclarecimento(string Pergunta, string? DataHoraTexto, DateTime? DataHora, string? Resposta);

/// <summary>
/// Parser do detalhe de /processos/{id} e /cotacao/{id} — busca por rótulo (label) e classe
/// estável, nunca por posição/nth-child (ver spec "identificar mudanças no layout").
/// Itens aparecem em dois layouts conforme o critério: tabela "table-itens" (por item) ou
/// acordeão de lotes (botão "lote-toggle-btn" apontando, via data-lote-target, para a tabela
/// dos itens do lote).
/// </summary>
public static class FiebDetailParser
{
    private static readonly TimeSpan BrasiliaOffset = TimeSpan.FromHours(-3);
    private static readonly string[] FormatosData = ["dd/MM/yyyy HH:mm", "dd/MM/yy HH:mm"];

    public static FiebDetail Parse(string html, string baseUrl)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var modality = LabelValue(doc, "Modalidade");
        var processType = CleanWhitespace(LabelValue(doc, "Tipo de Compra"));
        var startTexto = LabelValue(doc, "Início das Propostas") ?? LabelValue(doc, "Data de abertura");
        var endTexto = LabelValue(doc, "Término das Propostas") ?? LabelValue(doc, "Data de encerramento");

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

        var itensAvulsos = ParseItens(doc.DocumentNode.SelectNodes("//table[contains(@class,'table-itens')]/tbody/tr"));
        var lotes = ParseLotes(doc);
        var items = lotes.SelectMany(l => l.Itens).Concat(itensAvulsos)
            .Select((i, n) => new NormalizedItem(n + 1, i.Descricao, i.Quantidade, i.Unidade))
            .ToList();

        var documents = new List<NormalizedDocument>();
        var documentos = new List<FiebDocumento>();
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

                var absoluteUrl = new Uri(new Uri(baseUrl), HtmlEntity.DeEntitize(href)).ToString();
                documents.Add(new NormalizedDocument(name, "Anexo", absoluteUrl, null));
                var info = CleanWhitespace(HtmlEntity.DeEntitize(link.SelectSingleNode(".//small")?.InnerText));
                documentos.Add(new FiebDocumento(name, absoluteUrl, info.Length == 0 ? null : info));
            }
        }

        var objeto = doc.DocumentNode.SelectSingleNode("//div[contains(@class,'processo-hero')]//p[@title]")
            ?.GetAttributeValue("title", null);

        return new FiebDetail(modality, buyerEntity, buyerUnit, processType, ParseDetailDate(startTexto), ParseDetailDate(endTexto), items, documents)
        {
            Objeto = string.IsNullOrWhiteSpace(objeto) ? null : CleanWhitespace(HtmlEntity.DeEntitize(objeto)),
            NumeroEdital = LabelValue(doc, "Número do Edital"),
            Criterio = CardValue(doc, "Critério"),
            ValorEstimado = ParseValor(CardValue(doc, "Valor Estimado")),
            ProposalStartTexto = startTexto,
            ProposalEndTexto = endTexto,
            Lotes = lotes,
            ItensAvulsos = itensAvulsos,
            Esclarecimentos = ParseEsclarecimentos(doc),
            Documentos = documentos,
        };
    }

    private static List<FiebLote> ParseLotes(HtmlDocument doc)
    {
        var lotes = new List<FiebLote>();
        var botoes = doc.DocumentNode.SelectNodes("//button[contains(@class,'lote-toggle-btn')]");
        if (botoes is null)
            return lotes;

        foreach (var botao in botoes)
        {
            var codigo = CleanWhitespace(botao.SelectSingleNode(".//span[contains(@class,'text-primary')]")?.InnerText);
            if (codigo.Length == 0)
                continue;
            var descricao = CleanWhitespace(HtmlEntity.DeEntitize(botao.SelectSingleNode(".//span[contains(@class,'flex-grow-1')]")?.InnerText));
            var alvo = botao.GetAttributeValue("data-lote-target", null);
            var linhas = alvo is null ? null : doc.DocumentNode.SelectNodes($"//div[@id='{alvo}']//table/tbody/tr");
            lotes.Add(new FiebLote(codigo, descricao.Length == 0 ? null : descricao, ParseItens(linhas)));
        }
        return lotes;
    }

    private static List<FiebItem> ParseItens(HtmlNodeCollection? linhas)
    {
        var itens = new List<FiebItem>();
        if (linhas is null)
            return itens;

        foreach (var row in linhas)
        {
            var cells = row.SelectNodes("./td");
            if (cells is not { Count: >= 4 })
                continue;

            var codigo = CleanWhitespace(cells[0].InnerText);
            var descriptionNode = cells[1].SelectSingleNode(".//span");
            var description = CleanWhitespace(HtmlEntity.DeEntitize(
                descriptionNode?.GetAttributeValue("title", null) ?? descriptionNode?.InnerText ?? cells[1].InnerText));

            var quantityText = CleanWhitespace(cells[2].InnerText).Replace(".", "").Replace(",", ".");
            decimal? quantity = decimal.TryParse(quantityText, NumberStyles.Any, CultureInfo.InvariantCulture, out var q) ? q : null;
            var unit = CleanWhitespace(cells[3].InnerText);

            itens.Add(new FiebItem(codigo.Length == 0 ? (itens.Count + 1).ToString(CultureInfo.InvariantCulture) : codigo,
                description, quantity, unit.Length == 0 ? null : unit));
        }
        return itens;
    }

    private static List<FiebEsclarecimento> ParseEsclarecimentos(HtmlDocument doc)
    {
        var result = new List<FiebEsclarecimento>();
        var itens = doc.DocumentNode.SelectNodes("//div[contains(@class,'mural-esclarecimentos-scroll')]//li");
        if (itens is null)
            return result;

        foreach (var li in itens)
        {
            var pergunta = TextoComQuebras(li.SelectSingleNode("./div[contains(@class,'fw-bold')]"));
            if (pergunta is null)
                continue;
            var dataTexto = CleanWhitespace(li.SelectSingleNode("./small")?.InnerText);
            DateTime? data = DateTime.TryParseExact(dataTexto, FormatosData, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
            var resposta = TextoComQuebras(li.SelectSingleNode(".//div[contains(@class,'forum-answer')]"));
            result.Add(new FiebEsclarecimento(pergunta, dataTexto.Length == 0 ? null : dataTexto, data, resposta));
        }
        return result;
    }

    /// <summary>Texto de um bloco livre preservando as quebras de linha (o portal manda \r\n como
    /// entidade), mas sem a indentação do HTML.</summary>
    private static string? TextoComQuebras(HtmlNode? node)
    {
        if (node is null)
            return null;
        var texto = HtmlEntity.DeEntitize(node.InnerText).Replace("\r\n", "\n").Replace('\r', '\n');
        var linhas = texto.Split('\n').Select(l => Regex.Replace(l, @"[ \t]+", " ").Trim());
        var limpo = Regex.Replace(string.Join("\n", linhas), @"\n{3,}", "\n\n").Trim();
        return limpo.Length == 0 ? null : limpo;
    }

    private static string? LabelValue(HtmlDocument doc, string labelText)
    {
        var label = doc.DocumentNode.SelectSingleNode($"//label[normalize-space(text())='{labelText}']");
        var valueNode = label?.SelectSingleNode("following-sibling::*[self::p or self::div][1]");
        var value = valueNode is null ? null : CleanWhitespace(HtmlEntity.DeEntitize(valueNode.InnerText));
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>Valor de um card de resumo (small com o rótulo, span irmão com o valor).</summary>
    private static string? CardValue(HtmlDocument doc, string rotulo)
    {
        var valor = doc.DocumentNode.SelectSingleNode($"//small[normalize-space(text())='{rotulo}']/following-sibling::span[1]");
        var texto = valor is null ? null : CleanWhitespace(HtmlEntity.DeEntitize(valor.InnerText));
        return string.IsNullOrEmpty(texto) ? null : texto;
    }

    /// <summary>"R$ 122.743" / "R$ 1.234,56" → decimal.</summary>
    private static decimal? ParseValor(string? texto)
    {
        if (texto is null)
            return null;
        var numero = texto.Replace("R$", "").Replace(" ", "").Replace(".", "").Replace(",", ".");
        return decimal.TryParse(numero, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static DateTimeOffset? ParseDetailDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        // Formatos observados: "dd/MM/yyyy HH:mm" no detalhe, "dd/MM/yy HH:mm" na listagem.
        // Convertida para UTC antes de sair do parser: Npgsql só aceita "timestamp with time
        // zone" com offset 0.
        return DateTime.TryParseExact(text, FormatosData, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? new DateTimeOffset(parsed, BrasiliaOffset).ToUniversalTime()
            : null;
    }

    private static string CleanWhitespace(string? text) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty : Regex.Replace(text.Trim(), @"\s+", " ");
}
