using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities.Fieac;

public sealed record FieacListRow(
    string Number, string? Modality, string? Entity, string? Status, string? Object, DateTimeOffset? OpeningAt,
    IReadOnlyList<NormalizedDocument> Documents)
{
    /// <summary>O portal não expõe id por edital — número + modalidade + entidade contratante é o
    /// que distingue os editais (ex.: "008/2026" existe no SESI e no SENAI).</summary>
    public string ExternalId => $"{Number}|{Modality}|{Entity}";
}

/// <summary>
/// Parser da listagem https://transparencia.fieac.org/editais_transparencia/ (PHP legado, HTML
/// malformado: um documento HTML inteiro aninhado dentro da página e tags fechadas fora de ordem).
/// Por isso não usa DOM: separa por "&lt;article class="edital" e lê cada bloco como texto pelos
/// rótulos fixos ("Edital Número:", "Fase:", "Abertura:", "Objeto:"). O último article de cada
/// página é um template Handlebars sem dados ("{{ numero }}") e é ignorado.
/// </summary>
public static partial class FieacListParser
{
    private static readonly TimeSpan BrasiliaOffset = TimeSpan.FromHours(-5); // Rio Branco (UTC-5)

    [GeneratedRegex(@"Edital Número:\s*(?<numero>\S+)\s*\|\s*Modalidade:\s*(?<modalidade>[^|]+?)\s*\|")]
    private static partial Regex HeaderPattern();

    [GeneratedRegex(@"Entidade Contratante:\s*(?<entidade>.+?)\s+Fase:")]
    private static partial Regex EntityPattern();

    [GeneratedRegex(@"Fase:\s*(?<fase>.+?)\s+Abertura:")]
    private static partial Regex PhasePattern();

    [GeneratedRegex(@"Abertura:\s*(?<data>\d{2}/\d{2}/\d{4})\s*-\s*(?<hora>\d{2}:\d{2})")]
    private static partial Regex OpeningPattern();

    [GeneratedRegex(@"Objeto:\s*(?<objeto>.+)$")]
    private static partial Regex ObjectPattern();

    [GeneratedRegex(@"<a href='(?<url>[^']+)'[^>]*>(?:<[^>]+>)*(?<nome>[^<]+)")]
    private static partial Regex DocumentPattern();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static IReadOnlyList<FieacListRow> Parse(string html)
    {
        var rows = new List<FieacListRow>();
        foreach (var block in html.Split("<article class=\"edital").Skip(1))
        {
            var docsStart = block.IndexOf("<h4", StringComparison.Ordinal);
            var dados = docsStart >= 0 ? block[..docsStart] : block;
            var text = Whitespace().Replace(WebUtility.HtmlDecode(Tags().Replace(dados, " ")), " ").Trim();

            var header = HeaderPattern().Match(text);
            if (!header.Success)
                continue; // template Handlebars / bloco sem dados

            var opening = OpeningPattern().Match(text);
            var objeto = ObjectPattern().Match(text);

            var documents = docsStart < 0
                ? []
                : DocumentPattern().Matches(block[docsStart..])
                    .Select(m => new NormalizedDocument(
                        WebUtility.HtmlDecode(m.Groups["nome"].Value).Trim(), null,
                        WebUtility.HtmlDecode(m.Groups["url"].Value).Trim().Replace(" ", "%20"), null))
                    .DistinctBy(d => d.Url)
                    .ToList();

            rows.Add(new FieacListRow(
                Number: header.Groups["numero"].Value,
                Modality: header.Groups["modalidade"].Value,
                Entity: Group(EntityPattern().Match(text), "entidade"),
                Status: Group(PhasePattern().Match(text), "fase"),
                Object: objeto.Success ? objeto.Groups["objeto"].Value.Trim() : null,
                OpeningAt: opening.Success ? ParseDate(opening.Groups["data"].Value, opening.Groups["hora"].Value) : null,
                Documents: documents));
        }

        return rows;
    }

    private static string? Group(Match match, string name) => match.Success ? match.Groups[name].Value.Trim() : null;

    private static DateTimeOffset? ParseDate(string day, string hour) =>
        DateTime.TryParseExact($"{day} {hour}", "dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? new DateTimeOffset(parsed, BrasiliaOffset).ToUniversalTime()
            : null;
}

/// <summary>
/// Coleta https://transparencia.fieac.org/editais_transparencia/ — sem API (a exportação XLSX do
/// portal parou em 2024), só a listagem HTML paginada (14 editais por página, parâmetro pagina=N,
/// mais recentes primeiro). Lê as primeiras páginas, que cobrem cerca de seis meses; o resto é
/// histórico encerrado. A listagem já traz objeto, fase, abertura e documentos com link direto —
/// EnrichDetailAsync não faz requisição.
/// </summary>
public sealed class FieacConnector(HttpClient http) : IOpportunityConnector
{
    private const string ListUrl = "https://transparencia.fieac.org/editais_transparencia/index.php?Casa=&modalidade=&fase=&escolhe=0&pagina=";
    private const int Pages = 3;

    public ConnectorInfo Info { get; } = new(
        PortalIds.Fieac, ConnectorIds.FieacEditais, "FIEAC - Editais",
        new ConnectorCapabilities(ProcessDiscovery: true));

    public ConnectorMode Mode => ConnectorMode.LocalFilter;

    public async Task<IReadOnlyList<NormalizedOpportunity>> DiscoverAsync(
        IReadOnlyList<EffectiveKeyword> keywords, CancellationToken cancellationToken)
    {
        var rows = new List<FieacListRow>();
        for (var page = 1; page <= Pages; page++)
        {
            var pageRows = FieacListParser.Parse(await http.GetStringAsync(ListUrl + page, cancellationToken));
            if (pageRows.Count == 0)
                break;
            rows.AddRange(pageRows);
        }

        return rows
            .DistinctBy(r => r.ExternalId)
            .Select(row => new NormalizedOpportunity
            {
                Portal = PortalIds.Fieac,
                Connector = ConnectorIds.FieacEditais,
                SourceType = OpportunitySourceType.Processo,
                ExternalId = row.ExternalId,
                ProcessNumber = row.Number,
                Object = row.Object,
                BuyerEntity = row.Entity,
                Modality = row.Modality,
                Status = row.Status,
                SessionAt = row.OpeningAt,
                SourceUrl = ListUrl + "1",
                DetailUrl = null, // não há página de detalhe por edital
                DiscoveryMethod = "LOCAL_FILTER",
                Documents = row.Documents
            })
            .ToList();
    }

    public Task<NormalizedOpportunity> EnrichDetailAsync(NormalizedOpportunity opportunity, CancellationToken cancellationToken) =>
        Task.FromResult(opportunity);

    public async Task<ConnectorHealthResult> HealthCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var rows = FieacListParser.Parse(await http.GetStringAsync(ListUrl + "1", cancellationToken));
            return rows.Count > 0
                ? new ConnectorHealthResult(true, $"{rows.Count} edital(is) na primeira página", rows.Count)
                : new ConnectorHealthResult(false, "Listagem retornou vazia — possível quebra de parser ou mudança de layout", 0);
        }
        catch (Exception ex)
        {
            return new ConnectorHealthResult(false, ex.Message, null);
        }
    }
}
