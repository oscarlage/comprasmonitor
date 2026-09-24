using System.Net.Http.Json;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities.Fiemg;

/// <summary>
/// Coleta https://compras.fiemg.com.br/portal/Mural.aspx. A página é ASP.NET WebForms clássico,
/// mas a grade é carregada via um endpoint JSON interno sem autenticação — confirmado por chamada
/// real durante a investigação: POST .../WebService/Servicos.asmx/PesquisarProcessos com um corpo
/// {"dtoProcesso": {...}} devolve {"d": [...]} com todos os processos do mural. Não usa WebForms
/// postback nem browser — HTTP direto contra a API interna (prioridade 1 da hierarquia de coleta).
///
/// Limitação conhecida desta fase: o detalhe (PesquisarProcessoDetalhes) devolve campos
/// adicionais (situação, tipo de processo, datas de publicação/sessão) mas não itens — os itens
/// vêm de um endpoint de grid paginado à parte (PesquisarProcessoDetalheItemProduto, semântica de
/// paginação Kendo ainda não mapeada). EnrichDetailAsync atualiza os campos que o endpoint de
/// detalhe já cobre; itens ficam para uma fase seguinte (ver relatório de limitações).
/// </summary>
public sealed class FiemgConnector(HttpClient http) : IOpportunityConnector
{
    private const string BaseUrl = "https://compras.fiemg.com.br";
    private const string SearchEndpoint = "/portal/WebService/Servicos.asmx/PesquisarProcessos";
    private const string DetailEndpoint = "/portal/WebService/Servicos.asmx/PesquisarProcessoDetalhes";

    public ConnectorInfo Info { get; } = new(
        PortalIds.Fiemg, ConnectorIds.FiemgMural, "FIEMG - Mural de Compras",
        new ConnectorCapabilities(ProcessDiscovery: true));

    public ConnectorMode Mode => ConnectorMode.LocalFilter;

    public async Task<IReadOnlyList<NormalizedOpportunity>> DiscoverAsync(
        IReadOnlyList<EffectiveKeyword> keywords, CancellationToken cancellationToken)
    {
        var request = new FiemgPesquisarProcessosRequest
        {
            dtoProcesso = new FiemgPesquisarProcessosDto
            {
                dtoPaginacao = new FiemgPaginacaoDto { nPaginaDe = 1, nPaginaAte = 500 }
            }
        };

        using var response = await http.PostAsJsonAsync(BaseUrl + SearchEndpoint, request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<FiemgPesquisarProcessosResponse>(cancellationToken: cancellationToken);

        return (payload?.d ?? []).Select(ToNormalized).ToList();
    }

    public async Task<NormalizedOpportunity> EnrichDetailAsync(NormalizedOpportunity opportunity, CancellationToken cancellationToken)
    {
        if (!int.TryParse(opportunity.ExternalId, out var processoId))
            return opportunity;

        var request = new FiemgDetalheProcessoRequest
        {
            dtoProcesso = new FiemgDetalheProcessoDto { nCdProcesso = processoId }
        };

        using var response = await http.PostAsJsonAsync(BaseUrl + DetailEndpoint, request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return opportunity;

        var payload = await response.Content.ReadFromJsonAsync<FiemgDetalheProcessoResponse>(cancellationToken: cancellationToken);
        var detalhe = payload?.d;
        if (detalhe is null)
            return opportunity;

        return opportunity with
        {
            Object = detalhe.sDsObjeto ?? opportunity.Object,
            Status = detalhe.sDsSituacao ?? opportunity.Status,
            ProcessType = detalhe.sDsTipoProcesso ?? opportunity.ProcessType,
            Modality = detalhe.sNmModalidadeTipo ?? detalhe.sNmModalidade ?? opportunity.Modality,
            PublishedAt = FiemgDateParser.Parse(detalhe.tDtPublicacao) ?? opportunity.PublishedAt,
            SessionAt = FiemgDateParser.Parse(detalhe.tDtAberturaSessao) ?? opportunity.SessionAt,
            ProposalStartAt = FiemgDateParser.Parse(detalhe.tDtInicial) ?? opportunity.ProposalStartAt,
            ProposalEndAt = FiemgDateParser.Parse(detalhe.tDtFinal) ?? opportunity.ProposalEndAt
        };
    }

    public async Task<ConnectorHealthResult> HealthCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await DiscoverAsync([], cancellationToken);
            return result.Count > 0
                ? new ConnectorHealthResult(true, $"{result.Count} processo(s) no mural", result.Count)
                : new ConnectorHealthResult(false, "Mural retornou vazio — possível quebra de parser ou mudança na API", 0);
        }
        catch (Exception ex)
        {
            return new ConnectorHealthResult(false, ex.Message, null);
        }
    }

    private static NormalizedOpportunity ToNormalized(FiemgProcessoDto dto) => new()
    {
        Portal = PortalIds.Fiemg,
        Connector = ConnectorIds.FiemgMural,
        SourceType = OpportunitySourceType.Processo,
        ExternalId = dto.nCdProcesso.ToString(),
        ProcessNumber = dto.sNrProcessoDisplay,
        Object = dto.sDsObjeto,
        BuyerEntity = dto.sNmEmpresa,
        Modality = dto.sNmModalidadeTipo ?? dto.sNmModalidade,
        Status = dto.sDsSituacao,
        ProposalStartAt = FiemgDateParser.Parse(dto.tDtInicial),
        ProposalEndAt = FiemgDateParser.Parse(dto.tDtFinal),
        SourceUrl = BaseUrl + "/portal/Mural.aspx",
        DetailUrl = null, // detalhe é carregado via popup client-side, não uma URL própria
        DiscoveryMethod = "LOCAL_FILTER"
    };
}
