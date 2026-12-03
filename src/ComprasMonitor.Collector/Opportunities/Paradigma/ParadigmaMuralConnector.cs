using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities.Paradigma;

/// <summary>
/// Um portal hospedado na plataforma Paradigma WBC ("/portal/Mural.aspx"). Várias federações
/// usam a mesma plataforma com o mesmo contrato de API — só muda o host. Novo portal Paradigma =
/// nova instância aqui + registro em OpportunityConnectorRegistry, sem código novo.
/// </summary>
public sealed record ParadigmaPortal(string Portal, string ConnectorId, string DisplayName, string BaseUrl)
{
    public static readonly ParadigmaPortal Fiemg = new(PortalIds.Fiemg, ConnectorIds.FiemgMural, "FIEMG - Mural de Compras", "https://compras.fiemg.com.br");
    // Portal de compras do sistema FIEB (SENAI CIMATEC, PARK, SESI/SENAI/IEL BA) — processos
    // distintos dos do SCA (sca.fieb.org.br), que tem conectores próprios no mesmo portal "fieb".
    public static readonly ParadigmaPortal Fieb = new(PortalIds.Fieb, ConnectorIds.FiebMural, "FIEB - Mural de Compras", "https://compras.fieb.org.br");
    public static readonly ParadigmaPortal Fiemt = new(PortalIds.Fiemt, ConnectorIds.FiemtMural, "FIEMT - Mural de Compras", "https://compras.sfiemt.ind.br");
    public static readonly ParadigmaPortal Fiec = new(PortalIds.Fiec, ConnectorIds.FiecMural, "FIEC - Mural de Compras", "https://portaldecompras.sfiec.org.br");
    public static readonly ParadigmaPortal Findes = new(PortalIds.Findes, ConnectorIds.FindesMural, "FINDES - Mural de Compras", "https://portaldecompras.findes.org.br");
    public static readonly ParadigmaPortal Firjan = new(PortalIds.Firjan, ConnectorIds.FirjanMural, "FIRJAN - Mural de Compras", "https://portaldecompras.firjan.com.br");
    public static readonly ParadigmaPortal Fiesc = new(PortalIds.Fiesc, ConnectorIds.FiescMural, "FIESC - Mural de Compras", "https://portaldecompras.fiesc.com.br");
    public static readonly ParadigmaPortal Fiergs = new(PortalIds.Fiergs, ConnectorIds.FiergsMural, "FIERGS - Mural de Compras", "https://compras.sistemafiergs.org.br");
    public static readonly ParadigmaPortal Fiems = new(PortalIds.Fiems, ConnectorIds.FiemsMural, "FIEMS - Mural de Compras", "https://compras.fiems.com.br");
}

/// <summary>
/// Coleta o mural de um portal Paradigma (ex.: https://compras.fiemg.com.br/portal/Mural.aspx).
/// A página é ASP.NET WebForms clássico, mas a grade é carregada via um endpoint JSON interno sem
/// autenticação — confirmado por chamada real durante a investigação: POST
/// .../WebService/Servicos.asmx/PesquisarProcessos com um corpo {"dtoProcesso": {...}} devolve
/// {"d": [...]} com os processos do mural. Não usa WebForms postback nem browser — HTTP direto
/// contra a API interna (prioridade 1 da hierarquia de coleta).
///
/// A consulta ordena por data inicial decrescente (como a própria página): os 500 primeiros
/// cobrem os processos em andamento, o resto é histórico finalizado.
///
/// O detalhe (PesquisarProcessoDetalhes) só responde com o nCdModulo correto do processo (com 0
/// devolve {"d": null}); o módulo vem na listagem e fica guardado por instância entre
/// DiscoverAsync e EnrichDetailAsync — o conector é criado por ciclo de sincronização.
///
/// Limitação conhecida: o detalhe devolve campos adicionais (situação, tipo de processo, datas de
/// publicação/sessão) mas não itens — os itens vêm de um endpoint de grid paginado à parte
/// (PesquisarProcessoDetalheItemProduto, semântica de paginação Kendo ainda não mapeada).
/// </summary>
public sealed class ParadigmaMuralConnector(HttpClient http, ParadigmaPortal portal) : IOpportunityConnector
{
    private const string MuralPath = "/portal/Mural.aspx";
    private const string SearchEndpoint = "/portal/WebService/Servicos.asmx/PesquisarProcessos";
    private const string DetailEndpoint = "/portal/WebService/Servicos.asmx/PesquisarProcessoDetalhes";

    private readonly Dictionary<int, int> _modulosPorProcesso = [];

    public ConnectorInfo Info { get; } = new(
        portal.Portal, portal.ConnectorId, portal.DisplayName,
        new ConnectorCapabilities(ProcessDiscovery: true));

    public ConnectorMode Mode => ConnectorMode.LocalFilter;

    public async Task<IReadOnlyList<NormalizedOpportunity>> DiscoverAsync(
        IReadOnlyList<EffectiveKeyword> keywords, CancellationToken cancellationToken)
    {
        var request = new ParadigmaPesquisarProcessosRequest
        {
            dtoProcesso = new ParadigmaPesquisarProcessosDto
            {
                // Mesma ordenação que o Mural.aspx envia. Sem ela a API ordena por módulo e, em
                // portais como FIERGS/FIESC, os 500 primeiros são só histórico de anos atrás.
                sOrdenarPor = "TDTINICIAL",
                sOrdenarPorDirecao = "DESC",
                dtoPaginacao = new ParadigmaPaginacaoDto { nPaginaDe = 1, nPaginaAte = 500 }
            }
        };

        using var response = await PostJsonAsync(SearchEndpoint, request, cancellationToken);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<ParadigmaPesquisarProcessosResponse>(cancellationToken: cancellationToken);

        var processos = payload?.d ?? [];
        foreach (var dto in processos)
            _modulosPorProcesso[dto.nCdProcesso] = dto.nCdModulo;

        return processos.Select(ToNormalized).ToList();
    }

    public async Task<NormalizedOpportunity> EnrichDetailAsync(NormalizedOpportunity opportunity, CancellationToken cancellationToken)
    {
        if (!int.TryParse(opportunity.ExternalId, out var processoId))
            return opportunity;

        var request = new ParadigmaDetalheProcessoRequest
        {
            dtoProcesso = new ParadigmaDetalheProcessoDto
            {
                nCdProcesso = processoId,
                nCdModulo = _modulosPorProcesso.GetValueOrDefault(processoId)
            }
        };

        using var response = await PostJsonAsync(DetailEndpoint, request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return opportunity;

        var payload = await response.Content.ReadFromJsonAsync<ParadigmaDetalheProcessoResponse>(cancellationToken: cancellationToken);
        var detalhe = payload?.d;
        if (detalhe is null || detalhe.nCdProcesso != processoId)
            return opportunity;

        return opportunity with
        {
            Object = ParadigmaText.Clean(detalhe.sDsObjeto) ?? opportunity.Object,
            Status = ParadigmaText.Clean(detalhe.sDsSituacao) ?? opportunity.Status,
            ProcessType = ParadigmaText.Clean(detalhe.sDsTipoProcesso) ?? opportunity.ProcessType,
            Modality = ParadigmaText.Clean(detalhe.sNmModalidadeTipo) ?? ParadigmaText.Clean(detalhe.sNmModalidade) ?? opportunity.Modality,
            PublishedAt = ParadigmaDateParser.Parse(detalhe.tDtPublicacao) ?? opportunity.PublishedAt,
            SessionAt = ParadigmaDateParser.Parse(detalhe.tDtAberturaSessao) ?? opportunity.SessionAt,
            ProposalStartAt = ParadigmaDateParser.Parse(detalhe.tDtInicial) ?? opportunity.ProposalStartAt,
            ProposalEndAt = ParadigmaDateParser.Parse(detalhe.tDtFinal) ?? opportunity.ProposalEndAt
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

    /// <summary>
    /// POST com o JSON já serializado (Content-Length) — nunca PostAsJsonAsync. JsonContent envia
    /// o corpo em streaming (Transfer-Encoding: chunked), e algum cache na frente do Servicos.asmx
    /// ignora esse corpo e devolve a resposta guardada para a URL: todo detalhe de um ciclo voltava
    /// com os dados do primeiro processo consultado (reproduzido na FIEC em 24/09/2026; com
    /// Content-Length cada processo volta correto).
    /// </summary>
    private Task<HttpResponseMessage> PostJsonAsync<T>(string endpoint, T body, CancellationToken cancellationToken) =>
        http.PostAsync(portal.BaseUrl + endpoint,
            new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), cancellationToken);

    private NormalizedOpportunity ToNormalized(ParadigmaProcessoDto dto) => new()
    {
        Portal = portal.Portal,
        Connector = portal.ConnectorId,
        SourceType = OpportunitySourceType.Processo,
        ExternalId = dto.nCdProcesso.ToString(),
        ProcessNumber = ParadigmaText.Clean(dto.sNrProcessoDisplay),
        Object = ParadigmaText.Clean(dto.sDsObjeto),
        BuyerEntity = ParadigmaText.Clean(dto.sNmEmpresa),
        Modality = ParadigmaText.Clean(dto.sNmModalidadeTipo) ?? ParadigmaText.Clean(dto.sNmModalidade),
        Status = ParadigmaText.Clean(dto.sDsSituacao),
        ProposalStartAt = ParadigmaDateParser.Parse(dto.tDtInicial),
        ProposalEndAt = ParadigmaDateParser.Parse(dto.tDtFinal),
        SourceUrl = portal.BaseUrl + MuralPath,
        DetailUrl = null, // detalhe é carregado via popup client-side, não uma URL própria
        DiscoveryMethod = "LOCAL_FILTER"
    };
}

/// <summary>A API Paradigma serializa string "sem valor" como o sentinela U+0013 U+0012 U+0012
/// U+0013 (e às vezes como ""), nunca como null — ambos viram null aqui.</summary>
public static class ParadigmaText
{
    public const string Empty = "\u0013\u0012\u0012\u0013";

    public static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) || value == Empty ? null : value.Trim();
}
