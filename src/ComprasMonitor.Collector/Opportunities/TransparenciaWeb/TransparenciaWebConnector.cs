using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities.TransparenciaWeb;

/// <summary>
/// Um portal de transparência de SESI/SENAI que publica as licitações pela API do "Sistema
/// Transparência Web". A API exige a combinação exata entidade/departamento regional
/// (ex.: SESI/SESI-RN); FIERN e IEL não estão nela. Novo regional = nova instância aqui +
/// registro em OpportunityConnectorRegistry.
/// </summary>
public sealed record TransparenciaWebSite(
    string Portal, string ConnectorId, string DisplayName, string SourceUrl,
    IReadOnlyList<(string Entidade, string Departamento)> Entidades)
{
    /// <summary>Prefixo do ExternalId quando o portal tem outro conector: a chave da oportunidade é
    /// portal + tipo + id, e o idLicitacao daqui pode coincidir com o nCdProcesso do mural.</summary>
    public string PrefixoId { get; init; } = "";

    public static readonly TransparenciaWebSite Fiern = new(
        PortalIds.Fiern, ConnectorIds.FiernTransparencia, "FIERN - Licitações (SESI/SENAI)",
        "https://transparencia.fiern.org.br/licitacoes_editais/index.php",
        [("SESI", "SESI-RN"), ("SENAI", "SENAI-RN")]);

    public static readonly TransparenciaWebSite SenaiSp = new(
        PortalIds.SenaiSp, ConnectorIds.SenaiSpTransparencia, "SENAI-SP - Licitações e Editais",
        "https://transparencia.sp.senai.br/licitacoes/licitacoes-editais",
        [("SENAI", "SENAI-SP")]);

    public static readonly TransparenciaWebSite SesiSp = new(
        PortalIds.SesiSp, ConnectorIds.SesiSpTransparencia, "SESI-SP - Licitações e Editais",
        "https://transparencia.sesisp.org.br/licitacoes/licitacoes-editais",
        [("SESI", "SESI-SP")]);

    // Mato Grosso e Rio Grande do Sul: os murais Paradigma não são legíveis (a FIEMT não abre
    // conexão e a FIERGS exige desafio do Cloudflare). Os dois regionais respondem nesta API,
    // confirmado por chamada real em 28/12/2026.
    public static readonly TransparenciaWebSite Fiemt = new(
        PortalIds.Fiemt, ConnectorIds.FiemtTransparencia, "FIEMT - Transparência (SESI/SENAI)",
        "https://transparencia.sesimt.ind.br/licitacoes-processos-de-selecao/",
        [("SESI", "SESI-MT"), ("SENAI", "SENAI-MT")]) { PrefixoId = "tw-" };

    public static readonly TransparenciaWebSite Fiergs = new(
        PortalIds.Fiergs, ConnectorIds.FiergsTransparencia, "FIERGS - Transparência (SESI/SENAI)",
        "https://www.sesirs.org.br/transparencia/sesi",
        [("SESI", "SESI-RS"), ("SENAI", "SENAI-RS")]) { PrefixoId = "tw-" };
}

/// <summary>
/// Coleta as licitações de um portal de transparência SESI/SENAI. As páginas (PHP na FIERN,
/// ASP.NET MVC em SP) são só uma casca sobre a API pública do "Sistema Transparência Web"
/// (sistematransparenciaweb.com.br/api-licitacoes), que devolve JSON por (ano, departamento,
/// entidade) sem autenticação — confirmado por chamada real (é a mesma URL dos botões "Salvar
/// XLSX/ODS" das páginas).
///
/// Busca o ano corrente e o anterior: o "ano" da API é o do processo, e um processo aberto no
/// fim do ano continua relevante em janeiro. A API não tem filtro de situação, então vem o
/// histórico do período (homologados, encerrados, ...) — a classificação decide o que importa.
/// A listagem já é tudo o que a API expõe (itensLotes só traz lotes/participantes, sem descrição),
/// então EnrichDetailAsync não faz requisição.
///
/// Identidade = idLicitacao, não codigoLicitacao. Confirmado em chamada real (SESI-SP, nov/2026):
/// o mesmo processo vem com um codigoLicitacao por ano consultado e um por sessão/reabertura
/// (mesmo idLicitacao, dataAbertura diferente), e os códigos mudam entre coletas — usar o
/// codigoLicitacao gerou dezenas de milhares de oportunidades duplicadas. Das linhas do mesmo
/// processo fica a de sessão mais recente.
/// </summary>
public sealed class TransparenciaWebConnector(HttpClient http, TransparenciaWebSite site, TimeProvider? timeProvider = null)
    : IOpportunityConnector
{
    private const string ApiUrl = "https://sistematransparenciaweb.com.br/api-licitacoes/publico/licitacoes";
    private static readonly TimeSpan BrasiliaOffset = TimeSpan.FromHours(-3);

    public ConnectorInfo Info { get; } = new(
        site.Portal, site.ConnectorId, site.DisplayName,
        new ConnectorCapabilities(ProcessDiscovery: true));

    public ConnectorMode Mode => ConnectorMode.LocalFilter;

    public async Task<IReadOnlyList<NormalizedOpportunity>> DiscoverAsync(
        IReadOnlyList<EffectiveKeyword> keywords, CancellationToken cancellationToken)
    {
        var anoAtual = (timeProvider ?? TimeProvider.System).GetUtcNow().ToOffset(BrasiliaOffset).Year;
        var result = new List<TransparenciaWebLicitacao>();

        foreach (var (entidade, departamento) in site.Entidades)
        {
            foreach (var ano in new[] { anoAtual, anoAtual - 1 })
            {
                var url = $"{ApiUrl}?ano={ano}&departamento={departamento}&entidade={entidade}";
                var licitacoes = await http.GetFromJsonAsync<List<TransparenciaWebLicitacao>>(url, cancellationToken) ?? [];
                result.AddRange(licitacoes);
            }
        }

        return result
            .GroupBy(l => l.IdLicitacao)
            .Select(g => g
                .OrderByDescending(l => ParseDate(l.DataAbertura) ?? DateTimeOffset.MinValue)
                .ThenByDescending(l => l.CodigoLicitacao)
                .First())
            .Select(ToNormalized)
            .ToList();
    }

    public Task<NormalizedOpportunity> EnrichDetailAsync(NormalizedOpportunity opportunity, CancellationToken cancellationToken) =>
        Task.FromResult(opportunity);

    public async Task<ConnectorHealthResult> HealthCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await DiscoverAsync([], cancellationToken);
            return result.Count > 0
                ? new ConnectorHealthResult(true, $"{result.Count} licitação(ões) no ano corrente e anterior", result.Count)
                : new ConnectorHealthResult(false, "API retornou vazia — possível mudança no portal", 0);
        }
        catch (Exception ex)
        {
            return new ConnectorHealthResult(false, ex.Message, null);
        }
    }

    private NormalizedOpportunity ToNormalized(TransparenciaWebLicitacao dto) => new()
    {
        Portal = site.Portal,
        Connector = site.ConnectorId,
        SourceType = OpportunitySourceType.Processo,
        ExternalId = site.PrefixoId + dto.IdLicitacao.ToString(CultureInfo.InvariantCulture),
        ProcessNumber = dto.Numero,
        Title = dto.Titulo,
        Object = dto.Objeto,
        BuyerEntity = dto.EntidadeRegional ?? dto.NmEmpresa,
        Modality = dto.Modalidade,
        Status = dto.StatusLicitacao,
        // dataPublicacao não é usada: a API devolve o mesmo valor fixo ("01/01/AAAA 11:00:00")
        // para todos os processos do ano.
        SessionAt = ParseDate(dto.DataAbertura),
        SourceUrl = site.SourceUrl,
        DetailUrl = null, // não há página de detalhe pública por processo
        DiscoveryMethod = "LOCAL_FILTER"
    };

    private static DateTimeOffset? ParseDate(string? text) =>
        DateTime.TryParseExact(text, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? new DateTimeOffset(parsed, BrasiliaOffset).ToUniversalTime()
            : null;
}

internal sealed record TransparenciaWebLicitacao(
    [property: JsonPropertyName("codigoLicitacao")] long CodigoLicitacao,
    [property: JsonPropertyName("idLicitacao")] long IdLicitacao,
    [property: JsonPropertyName("numero")] string? Numero,
    [property: JsonPropertyName("titulo")] string? Titulo,
    [property: JsonPropertyName("dataAbertura")] string? DataAbertura,
    [property: JsonPropertyName("nmEmpresa")] string? NmEmpresa,
    [property: JsonPropertyName("modalidade")] string? Modalidade,
    [property: JsonPropertyName("objeto")] string? Objeto,
    [property: JsonPropertyName("statusLicitacao")] string? StatusLicitacao,
    [property: JsonPropertyName("entidadeRegional")] string? EntidadeRegional);
