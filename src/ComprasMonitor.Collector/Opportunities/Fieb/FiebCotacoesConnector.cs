using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities.Fieb;

/// <summary>
/// Coleta https://sca.fieb.org.br/cotacoes — mesma marcação de /processos (ver FiebListParser),
/// mas cotações têm SourceType próprio: não devem ser tratadas como PROCESSO (podem conter
/// oportunidades comerciais tão importantes quanto os processos, ver spec §9).
/// </summary>
public sealed class FiebCotacoesConnector(HttpClient http) : IOpportunityConnector
{
    private const string BaseUrl = "https://sca.fieb.org.br";
    private const string ListPath = "/cotacoes";

    public ConnectorInfo Info { get; } = new(
        PortalIds.Fieb, ConnectorIds.FiebCotacoes, "FIEB - Cotações",
        new ConnectorCapabilities(ProcessDiscovery: true, Items: true));

    public ConnectorMode Mode => ConnectorMode.LocalFilter;

    public async Task<IReadOnlyList<NormalizedOpportunity>> DiscoverAsync(
        IReadOnlyList<EffectiveKeyword> keywords, CancellationToken cancellationToken)
    {
        var html = await http.GetStringAsync(BaseUrl + ListPath, cancellationToken);
        var rows = FiebListParser.Parse(html);

        return rows.Select(row => new NormalizedOpportunity
        {
            Portal = PortalIds.Fieb,
            Connector = ConnectorIds.FiebCotacoes,
            SourceType = OpportunitySourceType.Cotacao,
            ExternalId = row.ExternalId,
            ProcessNumber = row.Number,
            Object = row.Object,
            Status = row.Status,
            ProposalStartAt = row.StartAt,
            ProposalEndAt = row.EndAt,
            SourceUrl = BaseUrl + ListPath,
            DetailUrl = BaseUrl + row.DetailPath,
            DiscoveryMethod = "LOCAL_FILTER"
        }).ToList();
    }

    public async Task<NormalizedOpportunity> EnrichDetailAsync(NormalizedOpportunity opportunity, CancellationToken cancellationToken)
    {
        if (opportunity.DetailUrl is null)
            return opportunity;

        var html = await http.GetStringAsync(opportunity.DetailUrl, cancellationToken);
        var detail = FiebDetailParser.Parse(html, opportunity.DetailUrl);

        return opportunity with
        {
            Modality = detail.Modality ?? opportunity.Modality,
            BuyerEntity = detail.BuyerEntity,
            BuyerUnit = detail.BuyerUnit,
            ProcessType = detail.ProcessType,
            ProposalStartAt = detail.ProposalStartAt ?? opportunity.ProposalStartAt,
            ProposalEndAt = detail.ProposalEndAt ?? opportunity.ProposalEndAt,
            Items = detail.Items,
            Documents = detail.Documents
        };
    }

    public async Task<ConnectorHealthResult> HealthCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var html = await http.GetStringAsync(BaseUrl + ListPath, cancellationToken);
            var rows = FiebListParser.Parse(html);
            return rows.Count > 0
                ? new ConnectorHealthResult(true, $"{rows.Count} cotação(ões) na listagem", rows.Count)
                : new ConnectorHealthResult(false, "Listagem retornou vazia — possível quebra de parser ou mudança de layout", 0);
        }
        catch (Exception ex)
        {
            return new ConnectorHealthResult(false, ex.Message, null);
        }
    }
}
