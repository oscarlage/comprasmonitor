using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities.PortalLicitacoes;

/// <summary>
/// Um site do "portal de licitações" em Django usado por várias federações (mesmo HTML, mesma API
/// /api/licitacoes/). Novo site = nova instância aqui + registro em OpportunityConnectorRegistry.
/// </summary>
public sealed record PortalLicitacoesSite(string Portal, string ConnectorId, string DisplayName, string BaseUrl)
{
    public static readonly PortalLicitacoesSite Fiepi = new(PortalIds.Fiepi, ConnectorIds.FiepiLicitacoes, "FIEPI - Licitações e Editais", "https://licitacao.fiepi.com.br");
    public static readonly PortalLicitacoesSite Fieam = new(PortalIds.Fieam, ConnectorIds.FieamLicitacoes, "FIEAM - Licitações e Editais", "https://licitacoes.fieam.com.br");
    public static readonly PortalLicitacoesSite Fiero = new(PortalIds.Fiero, ConnectorIds.FieroLicitacoes, "FIERO - Licitações e Editais", "https://licitacao.fiero.org.br");
}

/// <summary>
/// Coleta um site do portal de licitações Django (FIEPI, FIEAM, FIERO). A página é um shell que
/// carrega a lista via GET /api/licitacoes/?status=A&amp;page=N (Django REST Framework, sem
/// autenticação, 30 por página, envelope {count, next, results}) — confirmado por chamada real
/// nos três. status=A é o mesmo filtro "Em andamento" que a própria página aplica ao abrir.
///
/// A listagem já traz tudo o que o portal expõe (objeto, entidades, modalidade, abertura e os
/// documentos com link direto) — não existe página de detalhe, então EnrichDetailAsync não faz
/// requisição.
/// </summary>
public sealed class PortalLicitacoesConnector(HttpClient http, PortalLicitacoesSite site) : IOpportunityConnector
{
    private const string ListEndpoint = "/api/licitacoes/?status=A";
    private const int MaxPages = 30;
    private static readonly TimeSpan BrasiliaOffset = TimeSpan.FromHours(-3);

    // FIEPI devolve "30/09/2026"; FIEAM e FIERO, "2026-10-01".
    private static readonly string[] DateFormats = ["dd/MM/yyyy", "yyyy-MM-dd"];

    public ConnectorInfo Info { get; } = new(
        site.Portal, site.ConnectorId, site.DisplayName,
        new ConnectorCapabilities(ProcessDiscovery: true));

    public ConnectorMode Mode => ConnectorMode.LocalFilter;

    public async Task<IReadOnlyList<NormalizedOpportunity>> DiscoverAsync(
        IReadOnlyList<EffectiveKeyword> keywords, CancellationToken cancellationToken)
    {
        var results = new List<PortalLicitacoesItem>();
        for (var page = 1; page <= MaxPages; page++)
        {
            var payload = await http.GetFromJsonAsync<PortalLicitacoesPage>($"{site.BaseUrl}{ListEndpoint}&page={page}", cancellationToken);
            if (payload is null || payload.Results.Count == 0)
                break;

            results.AddRange(payload.Results);
            if (payload.Next is null || results.Count >= payload.Count)
                break;
        }

        return results.DistinctBy(r => r.Id).Select(ToNormalized).ToList();
    }

    public Task<NormalizedOpportunity> EnrichDetailAsync(NormalizedOpportunity opportunity, CancellationToken cancellationToken) =>
        Task.FromResult(opportunity);

    public async Task<ConnectorHealthResult> HealthCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var payload = await http.GetFromJsonAsync<PortalLicitacoesPage>($"{site.BaseUrl}{ListEndpoint}&page=1", cancellationToken);
            return payload is { Results.Count: > 0 }
                ? new ConnectorHealthResult(true, $"{payload.Count} licitação(ões) em andamento", payload.Count)
                : new ConnectorHealthResult(false, "API retornou vazia — possível mudança no portal", 0);
        }
        catch (Exception ex)
        {
            return new ConnectorHealthResult(false, ex.Message, null);
        }
    }

    private NormalizedOpportunity ToNormalized(PortalLicitacoesItem dto) => new()
    {
        Portal = site.Portal,
        Connector = site.ConnectorId,
        SourceType = OpportunitySourceType.Processo,
        ExternalId = dto.Id.ToString(CultureInfo.InvariantCulture),
        ProcessNumber = dto.Numero is { } numero ? $"{numero:000}/{dto.Ano}" : null,
        Title = dto.Titulo,
        Object = dto.Objeto,
        BuyerEntity = dto.Empresas is { Count: > 0 } empresas ? string.Join(", ", empresas.Select(e => e.Nome)) : null,
        Modality = dto.Modalidade,
        Status = dto.Status,
        SessionAt = ParseDate(dto.DataAbertura),
        SourceUrl = site.BaseUrl + "/",
        DetailUrl = null, // portal abre o processo em modal client-side, sem URL própria
        DiscoveryMethod = "LOCAL_FILTER",
        Documents = (dto.Documentos ?? [])
            .Where(d => !string.IsNullOrWhiteSpace(d.Arquivo))
            .Select(d => new NormalizedDocument(d.Descricao ?? d.Tipo ?? "Documento", d.Tipo, site.BaseUrl + d.Arquivo, null))
            .ToList()
    };

    private static DateTimeOffset? ParseDate(string? text) =>
        DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? new DateTimeOffset(parsed, BrasiliaOffset).ToUniversalTime()
            : null;
}

internal sealed record PortalLicitacoesPage(
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("next")] string? Next,
    [property: JsonPropertyName("results")] List<PortalLicitacoesItem> Results);

internal sealed record PortalLicitacoesItem(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("numero")] int? Numero,
    [property: JsonPropertyName("ano")] int? Ano,
    [property: JsonPropertyName("titulo")] string? Titulo,
    [property: JsonPropertyName("objeto")] string? Objeto,
    [property: JsonPropertyName("modalidade")] string? Modalidade,
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("data_abertura")] string? DataAbertura,
    [property: JsonPropertyName("empresas")] List<PortalLicitacoesEmpresa>? Empresas,
    [property: JsonPropertyName("documentos")] List<PortalLicitacoesDocumento>? Documentos);

internal sealed record PortalLicitacoesEmpresa([property: JsonPropertyName("nome")] string Nome);

internal sealed record PortalLicitacoesDocumento(
    [property: JsonPropertyName("descricao")] string? Descricao,
    [property: JsonPropertyName("arquivo")] string? Arquivo,
    [property: JsonPropertyName("tipo")] string? Tipo);
