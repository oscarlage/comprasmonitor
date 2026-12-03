using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities.Fieg;

/// <summary>Uma das duas listagens do portal da FIEG — mesma marcação, URL e tipo de fonte
/// diferentes (ver FiegListParser).</summary>
public sealed record FiegListing(string ConnectorId, string DisplayName, OpportunitySourceType SourceType, string ListPath)
{
    public static readonly FiegListing Licitacoes = new(
        ConnectorIds.FiegLicitacoes, "FIEG - Licitações", OpportunitySourceType.Processo, "/licitacao/site/Licitacao.do?filtro.status=1");

    public static readonly FiegListing Cotacoes = new(
        ConnectorIds.FiegCotacoes, "FIEG - Dispensa/Cotações", OpportunitySourceType.Cotacao, "/licitacao/site/Cotacao.do?acao=listarCotacao&filtro.status=1");
}

/// <summary>
/// Coleta https://www.fieg.com.br/licitacao/site/ (Licitacao.do e Cotacao.do). As listagens são
/// renderizadas no servidor e paginadas pelo displaytag (20 por página, parâmetro page=N) — sem
/// API JSON. Ambas usam filtro.status=1 ("Em andamento"): sem ele a listagem de cotações devolve
/// todo o histórico finalizado, que não é oportunidade.
///
/// A página de detalhe (…Visualizar.do) só repete título/objeto/abertura já presentes na lista —
/// os arquivos exigem login no portal — então EnrichDetailAsync não faz requisição.
/// </summary>
public sealed class FiegConnector(HttpClient http, FiegListing listing) : IOpportunityConnector
{
    private const string BaseUrl = "https://www.fieg.com.br";
    private const string SitePath = "/licitacao/site/";
    private const int MaxPages = 30;

    public ConnectorInfo Info { get; } = new(
        PortalIds.Fieg, listing.ConnectorId, listing.DisplayName,
        new ConnectorCapabilities(ProcessDiscovery: true));

    public ConnectorMode Mode => ConnectorMode.LocalFilter;

    public async Task<IReadOnlyList<NormalizedOpportunity>> DiscoverAsync(
        IReadOnlyList<EffectiveKeyword> keywords, CancellationToken cancellationToken)
    {
        var first = FiegListParser.Parse(await http.GetStringAsync(BaseUrl + listing.ListPath, cancellationToken));
        var rows = new List<FiegListRow>(first.Rows);

        if (first.TotalItems is { } total && first.Rows.Count > 0)
        {
            var pages = Math.Min(MaxPages, (int)Math.Ceiling(total / (double)first.Rows.Count));
            for (var page = 2; page <= pages; page++)
            {
                var html = await http.GetStringAsync($"{BaseUrl}{listing.ListPath}&page={page}", cancellationToken);
                rows.AddRange(FiegListParser.Parse(html).Rows);
            }
        }

        return rows
            .DistinctBy(r => r.ExternalId)
            .Select(row => new NormalizedOpportunity
            {
                Portal = PortalIds.Fieg,
                Connector = listing.ConnectorId,
                SourceType = listing.SourceType,
                ExternalId = row.ExternalId,
                ProcessNumber = row.Number,
                Title = row.Title,
                Object = row.Object,
                BuyerEntity = row.Entity,
                Modality = row.Modality,
                Status = row.Status ?? "Em andamento",
                SessionAt = row.OpeningAt,
                SourceUrl = BaseUrl + listing.ListPath,
                DetailUrl = BaseUrl + SitePath + row.DetailPath,
                DiscoveryMethod = "LOCAL_FILTER"
            })
            .ToList();
    }

    public Task<NormalizedOpportunity> EnrichDetailAsync(NormalizedOpportunity opportunity, CancellationToken cancellationToken) =>
        Task.FromResult(opportunity);

    public async Task<ConnectorHealthResult> HealthCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var page = FiegListParser.Parse(await http.GetStringAsync(BaseUrl + listing.ListPath, cancellationToken));
            return page.Rows.Count > 0
                ? new ConnectorHealthResult(true, $"{page.TotalItems ?? page.Rows.Count} processo(s) em andamento", page.Rows.Count)
                : new ConnectorHealthResult(false, "Listagem retornou vazia — possível quebra de parser ou mudança de layout", 0);
        }
        catch (Exception ex)
        {
            return new ConnectorHealthResult(false, ex.Message, null);
        }
    }
}
