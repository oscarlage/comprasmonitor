using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities.Fieb;

/// <summary>
/// Coleta https://sca.fieb.org.br/processos — a página devolve a tabela inteira já renderizada
/// no servidor (confirmado por inspeção real: sem paginação/AJAX no backend, o JS só pagina/
/// filtra client-side o que já veio no HTML). Por isso o modo é LocalFilter: não há pesquisa
/// remota por objeto disponível neste portal, então a classificação é sempre feita localmente
/// sobre o que a listagem trouxe (ver spec "não depender só da pesquisa remota").
/// </summary>
public sealed class FiebProcessosConnector(HttpClient http) : IOpportunityConnector
{
    private const string BaseUrl = "https://sca.fieb.org.br";
    private const string ListPath = "/processos";

    public ConnectorInfo Info { get; } = new(
        PortalIds.Fieb, ConnectorIds.FiebProcessos, "FIEB - Processos",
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
            Connector = ConnectorIds.FiebProcessos,
            SourceType = OpportunitySourceType.Processo,
            ExternalId = row.ExternalId,
            ProcessNumber = row.Number,
            Object = row.Object,
            Modality = row.Modality,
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
                ? new ConnectorHealthResult(true, $"{rows.Count} processo(s) na listagem", rows.Count)
                : new ConnectorHealthResult(false, "Listagem retornou vazia — possível quebra de parser ou mudança de layout", 0);
        }
        catch (Exception ex)
        {
            return new ConnectorHealthResult(false, ex.Message, null);
        }
    }
}
