using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using ComprasMonitor.Domain.Connectors;
using HtmlAgilityPack;

namespace ComprasMonitor.Collector.Opportunities.CelicRs;

public sealed record CelicRsDetail(
    string? Situacao,
    string? Modalidade,
    bool RegistroPrecos,
    string? PncpId,
    string? PncpUrl,
    string? CriterioJulgamento,
    string? ModoDisputa,
    string? TipoObjeto,
    IReadOnlyList<string> OrgaosRequisitantes,
    string? Contato,
    IReadOnlyList<NormalizedDocument> Documentos);

/// <summary>
/// Página de detalhe do edital (/editais/{simplifiedIssuanceNumber}/{id}). A tabela
/// "IDENTIFICAÇÃO" e a de contato são pares &lt;th&gt;rótulo&lt;/th&gt;&lt;td&gt;valor&lt;/td&gt;;
/// os documentos ficam em table.documentList. A tabela de lotes vem vazia no HTML (é preenchida
/// por lotes.json — ver CelicRsConnector).
/// </summary>
public static class CelicRsDetailParser
{
    private static readonly Regex PncpRegex = new(@"pncp\.gov\.br/editais/(\d{14})/(\d{4})/(\d+)", RegexOptions.Compiled);

    public static CelicRsDetail Parse(string html, string baseUrl)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var campos = new Dictionary<string, HtmlNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var th in doc.DocumentNode.SelectNodes("//tr/th[following-sibling::td]") ?? Enumerable.Empty<HtmlNode>())
        {
            var rotulo = Texto(th)?.TrimEnd(':').Trim();
            if (rotulo is not null)
                campos.TryAdd(rotulo, th.SelectSingleNode("following-sibling::td[1]"));
        }

        string? Campo(string rotulo) => campos.TryGetValue(rotulo, out var td) ? Texto(td) : null;

        var modalidade = Campo("Modalidade");
        var (pncpId, pncpUrl) = Pncp(html);

        return new CelicRsDetail(
            Situacao: Campo("Situação"),
            Modalidade: modalidade,
            RegistroPrecos: modalidade?.Contains("Registro de Preço", StringComparison.OrdinalIgnoreCase) == true,
            PncpId: pncpId,
            PncpUrl: pncpUrl,
            CriterioJulgamento: Campo("Critério de julgamento"),
            ModoDisputa: Campo("Modo de disputa"),
            TipoObjeto: Campo("Tipo de objeto"),
            OrgaosRequisitantes: (Campo("Órgão Requisitante") ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            Contato: Campo("Contato"),
            Documentos: Documentos(doc, baseUrl));
    }

    /// <summary>Link PNCP do edital → número de controle PNCP ({cnpj}-1-{sequencial:000000}/{ano}),
    /// o mesmo ExternalId usado pelo conector PNCP.</summary>
    public static (string? Id, string? Url) Pncp(string html)
    {
        var m = PncpRegex.Match(html);
        if (!m.Success)
            return (null, null);
        var sequencial = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        return ($"{m.Groups[1].Value}-1-{sequencial:000000}/{m.Groups[2].Value}", "https://" + m.Value);
    }

    private static List<NormalizedDocument> Documentos(HtmlDocument doc, string baseUrl)
    {
        var documentos = new List<NormalizedDocument>();
        foreach (var tr in doc.DocumentNode.SelectNodes("//table[contains(@class,'documentList')]/tbody/tr") ?? Enumerable.Empty<HtmlNode>())
        {
            var tds = tr.SelectNodes("td");
            var link = tr.SelectSingleNode(".//a[starts-with(@href,'/anexos/')]");
            if (tds is not { Count: >= 2 } || link is null)
                continue;

            var badge = link.SelectSingleNode(".//span[contains(@class,'badge')]");
            badge?.Remove();
            var nome = Texto(link) ?? Texto(tds[0]) ?? "Documento";
            var publicado = tds.Count >= 3 && DateTime.TryParseExact(Texto(tds[2]), "dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var data)
                ? new DateTimeOffset(data, TimeSpan.FromHours(-3)).ToUniversalTime()
                : (DateTimeOffset?)null;
            documentos.Add(new NormalizedDocument(nome, Texto(tds[0]), baseUrl + link.GetAttributeValue("href", ""), publicado));
        }
        return documentos;
    }

    private static string? Texto(HtmlNode? node)
    {
        if (node is null)
            return null;
        var texto = Regex.Replace(WebUtility.HtmlDecode(node.InnerText), @"\s+", " ").Trim();
        return texto.Length == 0 ? null : texto;
    }
}
