using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Opportunities.CelicRs;

/// <summary>
/// Portal Compras Eletrônicas RS (CELIC / Governo do RS) — www.compras.rs.gov.br. Público, sem
/// login nem captcha. A pesquisa e os lotes são endpoints JSON internos no padrão DataTables
/// server-side; o detalhe do edital é HTML renderizado no servidor (ver CelicRsDetailParser).
///
/// Endpoints confirmados por chamada real em 05/10/2026:
/// - POST /editais/pesquisa.json — URL lida de search.js da página /editais/pesquisar. O servidor
///   ignora length &gt; 10 (sempre devolve 10 por página), por isso a paginação é de 10 em 10.
/// - Datas: até o fim de 2026 eram epoch em ms; em 28/12/2026 a pesquisa já devolvia texto ISO sem
///   fuso ("2027-02-24T09:00:00", horário de Brasília). CelicDataConverter lê os dois.
/// - POST /editais/internal/lotes.json — iTotalRecords vem 0 mesmo com dados; vale só o array data.
/// Nenhum dos dois exige o cookie JSESSIONID hoje; a renovação de sessão fica só como fallback
/// quando a resposta deixa de ser JSON.
///
/// Os lotes são buscados já na descoberta, para todo edital não descartado: objetos genéricos
/// ("aquisição de bens da família…") escondem os itens relevantes nos títulos dos lotes, e o
/// RelevanceEngine só vê o que vier em Items. O casamento de palavras-chave é o mesmo do PNCP
/// (núcleo), nunca aqui. Fora de escopo: a sessão de lances (sistema Banrisul, autenticado).
/// </summary>
public sealed class CelicRsConnector(HttpClient http, TimeSpan? pausaEntreRequisicoes = null) : IOpportunityConnector
{
    public const string BaseUrl = "https://www.compras.rs.gov.br";
    private const string PesquisaPage = BaseUrl + "/editais/pesquisar";
    private const string PesquisaEndpoint = BaseUrl + "/editais/pesquisa.json";
    private const string LotesEndpoint = BaseUrl + "/editais/internal/lotes.json";
    private const int PageSize = 10;
    private const int MaxPages = 60;
    private const int MaxTentativas = 3;

    /// <summary>Janela A (novidades): publicados nos últimos N dias.</summary>
    public int DiasPublicacao { get; init; } = 7;

    /// <summary>Janela B (disputas futuras): disputa entre hoje e hoje + M dias.</summary>
    public int DiasDisputa { get; init; } = 30;

    /// <summary>Modalidades descartadas — leilão é alienação, não compra.</summary>
    public IReadOnlySet<string> ModalidadesDescartadas { get; init; } = new HashSet<string> { "AUCTION" };

    private static readonly HashSet<string> ModalidadesConhecidas =
        ["TRADING_14133", "BIDING_DISPENSATION_WITH_DISPUTE", "COMPETITION_14133", "AUCTION", "INEXIGIBILITY"];

    private static readonly TimeZoneInfo Brasilia = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    private static readonly Regex FamiliaRegex = new(@"(\d{4})-([^;\n\r]+)", RegexOptions.Compiled);

    private readonly TimeSpan _pausa = pausaEntreRequisicoes ?? TimeSpan.FromSeconds(1);
    private int _draw;

    /// <summary>Modalidades fora da lista conhecida vistas no último ciclo — tratadas como
    /// válidas, expostas para log/diagnóstico.</summary>
    public HashSet<string> ModalidadesDesconhecidas { get; } = [];

    public ConnectorInfo Info { get; } = new(
        PortalIds.CelicRs, ConnectorIds.CelicRsEditais, "CELIC-RS - Compras Eletrônicas RS",
        new ConnectorCapabilities(ProcessDiscovery: true, Items: true));

    public ConnectorMode Mode => ConnectorMode.LocalFilter;

    public async Task<IReadOnlyList<NormalizedOpportunity>> DiscoverAsync(
        IReadOnlyList<EffectiveKeyword> keywords, CancellationToken cancellationToken)
    {
        var hoje = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Brasilia).Date;
        var editais = new Dictionary<long, CelicEdital>();
        foreach (var e in await PesquisarAsync(janelaPublicacao: (hoje.AddDays(-DiasPublicacao), hoje), janelaDisputa: null, cancellationToken))
            editais.TryAdd(e.Id, e);
        foreach (var e in await PesquisarAsync(janelaPublicacao: null, janelaDisputa: (hoje, hoje.AddDays(DiasDisputa)), cancellationToken))
            editais.TryAdd(e.Id, e);

        var resultado = new List<NormalizedOpportunity>();
        foreach (var edital in editais.Values)
        {
            if (edital.BiddingType is { } tipo && ModalidadesDescartadas.Contains(tipo))
                continue;
            if (edital.BiddingType is { } t && !ModalidadesConhecidas.Contains(t))
                ModalidadesDesconhecidas.Add(t);

            var lotes = await LotesAsync(edital, cancellationToken);
            resultado.Add(ToNormalized(edital, lotes));
        }
        return resultado;
    }

    public async Task<NormalizedOpportunity> EnrichDetailAsync(NormalizedOpportunity opportunity, CancellationToken cancellationToken)
    {
        if (opportunity.DetailUrl is null)
            return opportunity;

        var html = await EnviarAsync(() => new HttpRequestMessage(HttpMethod.Get, opportunity.DetailUrl), esperaJson: false, cancellationToken);
        var detalhe = CelicRsDetailParser.Parse(html, BaseUrl);

        var descricao = new List<string>();
        if (opportunity.Description is { Length: > 0 } atual)
            descricao.Add(atual);
        if (detalhe.PncpId is not null)
            descricao.Add($"PNCP: {detalhe.PncpId} ({detalhe.PncpUrl})");
        if (detalhe.CriterioJulgamento is not null)
            descricao.Add($"Critério de julgamento: {detalhe.CriterioJulgamento}");
        if (detalhe.ModoDisputa is not null)
            descricao.Add($"Modo de disputa: {detalhe.ModoDisputa}");
        if (detalhe.Contato is not null)
            descricao.Add($"Contato: {detalhe.Contato}");

        return opportunity with
        {
            Status = detalhe.Situacao ?? opportunity.Status,
            Modality = detalhe.Modalidade ?? opportunity.Modality,
            ProcessType = detalhe.TipoObjeto ?? opportunity.ProcessType,
            BuyerUnit = detalhe.OrgaosRequisitantes.Count > 0 ? string.Join("; ", detalhe.OrgaosRequisitantes) : opportunity.BuyerUnit,
            Description = string.Join("\n", descricao),
            Documents = detalhe.Documentos,
        };
    }

    public async Task<ConnectorHealthResult> HealthCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var hoje = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Brasilia).Date;
            var pagina = await PaginaAsync((hoje.AddDays(-DiasPublicacao), hoje), null, 0, cancellationToken);
            return pagina.Data.Count > 0
                ? new ConnectorHealthResult(true, $"{pagina.ITotalDisplayRecords} edital(is) publicados nos últimos {DiasPublicacao} dias", pagina.ITotalDisplayRecords)
                : new ConnectorHealthResult(false, "Pesquisa retornou vazia — possível mudança no portal", 0);
        }
        catch (Exception ex)
        {
            return new ConnectorHealthResult(false, ex.Message, null);
        }
    }

    // --- Pesquisa e lotes ---

    private async Task<List<CelicEdital>> PesquisarAsync(
        (DateTime De, DateTime Ate)? janelaPublicacao, (DateTime De, DateTime Ate)? janelaDisputa, CancellationToken ct)
    {
        var editais = new List<CelicEdital>();
        for (var pagina = 0; pagina < MaxPages; pagina++)
        {
            var resposta = await PaginaAsync(janelaPublicacao, janelaDisputa, pagina * PageSize, ct);
            editais.AddRange(resposta.Data);
            if (resposta.Data.Count == 0 || (pagina + 1) * PageSize >= resposta.ITotalDisplayRecords)
                break;
        }
        return editais;
    }

    private async Task<CelicPagina<CelicEdital>> PaginaAsync(
        (DateTime De, DateTime Ate)? janelaPublicacao, (DateTime De, DateTime Ate)? janelaDisputa, int start, CancellationToken ct)
    {
        var draw = Interlocked.Increment(ref _draw);
        var campos = new Dictionary<string, string>
        {
            ["draw"] = draw.ToString(CultureInfo.InvariantCulture),
            ["start"] = start.ToString(CultureInfo.InvariantCulture),
            ["length"] = PageSize.ToString(CultureInfo.InvariantCulture),
            ["issuanceNumber"] = "", ["processNumber"] = "", ["legalNormType"] = "", ["combinedBiddingType"] = "",
            ["status"] = "", ["tradeOffice"] = "", ["processingType"] = "", ["temporaryLawType"] = "",
            ["publicationStartDate"] = Data(janelaPublicacao?.De), ["publicationEndDate"] = Data(janelaPublicacao?.Ate),
            ["startDateFrom"] = Data(janelaDisputa?.De), ["startDateTo"] = Data(janelaDisputa?.Ate),
            ["objectType"] = "", ["judgmentType"] = "", ["classifications"] = "", ["description"] = "",
            ["action"] = "filter",
        };
        var json = await EnviarAsync(() => Post(PesquisaEndpoint, PesquisaPage, campos), esperaJson: true, ct);
        return JsonSerializer.Deserialize<CelicPagina<CelicEdital>>(json)!;
    }

    private async Task<IReadOnlyList<CelicLote>> LotesAsync(CelicEdital edital, CancellationToken ct)
    {
        var campos = new Dictionary<string, string>
        {
            ["issuanceNumber"] = edital.SimplifiedIssuanceNumber ?? "",
            ["procurementId"] = edital.Id.ToString(CultureInfo.InvariantCulture),
        };
        var json = await EnviarAsync(() => Post(LotesEndpoint, UrlDetalhe(edital), campos), esperaJson: true, ct);
        return JsonSerializer.Deserialize<CelicPagina<CelicLote>>(json)!.Data;
    }

    private static HttpRequestMessage Post(string url, string referer, Dictionary<string, string> campos)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(campos) };
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        request.Headers.Add("Accept", "application/json, text/javascript, */*; q=0.01");
        request.Headers.Add("Origin", BaseUrl);
        request.Headers.Referrer = new Uri(referer);
        return request;
    }

    /// <summary>Respeita a pausa entre requisições, repete até 3x com backoff exponencial em
    /// erro de rede/5xx e, se o portal devolver HTML (ou 401/403) onde se esperava JSON, renova
    /// a sessão uma vez. Persistindo, interrompe — pode ser captcha/bloqueio, e evasão está
    /// fora de questão.</summary>
    private async Task<string> EnviarAsync(Func<HttpRequestMessage> criar, bool esperaJson, CancellationToken ct)
    {
        var sessaoRenovada = false;
        for (var tentativa = 1; ; tentativa++)
        {
            if (_pausa > TimeSpan.Zero)
                await Task.Delay(_pausa, ct);

            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(criar(), ct);
            }
            catch (HttpRequestException) when (tentativa < MaxTentativas)
            {
                await Backoff(tentativa, ct);
                continue;
            }

            using (response)
            {
                if ((int)response.StatusCode >= 500 && tentativa < MaxTentativas)
                {
                    await Backoff(tentativa, ct);
                    continue;
                }

                var bloqueado = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
                var naoJson = esperaJson && response.Content.Headers.ContentType?.MediaType?.Contains("json") != true;
                if (bloqueado || naoJson)
                {
                    if (sessaoRenovada)
                        throw new InvalidOperationException(
                            $"CELIC-RS respondeu {(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType} em vez de JSON mesmo após renovar a sessão — possível captcha/bloqueio; coleta interrompida.");
                    sessaoRenovada = true;
                    using var _ = await http.GetAsync(PesquisaPage, ct);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(ct);
            }
        }
    }

    private Task Backoff(int tentativa, CancellationToken ct) =>
        _pausa > TimeSpan.Zero ? Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, tentativa)), ct) : Task.CompletedTask;

    // --- Normalização ---

    private static NormalizedOpportunity ToNormalized(CelicEdital e, IReadOnlyList<CelicLote> lotes)
    {
        var familias = Familias(e.Description);
        var inicioPropostas = lotes.Select(l => l.ProposalsReceiveStartDate).Where(d => d is not null).Min();
        var fimPropostas = lotes.Select(l => l.ProposalsReceiveEndDate).Where(d => d is not null).Max();

        return new NormalizedOpportunity
        {
            Portal = PortalIds.CelicRs,
            Connector = ConnectorIds.CelicRsEditais,
            SourceType = OpportunitySourceType.Processo,
            ExternalId = e.Id.ToString(CultureInfo.InvariantCulture),
            ProcessNumber = e.ProcessNumber,
            Title = $"{e.BiddingTypeName ?? e.BiddingType} {e.IssuanceNumber}".Trim(),
            Object = NormalizarTexto(e.Description),
            Description = familias.Count > 0
                ? "Famílias: " + string.Join("; ", familias.Select(f => $"{f.Codigo} {f.Nome}"))
                : null,
            BuyerEntity = e.TradeOffice,
            Sphere = OpportunitySphere.Estadual,
            Uf = "RS",
            Modality = e.BiddingTypeName,
            ProcessType = e.BiddingType,
            PublishedAt = e.PublishDate,
            ProposalStartAt = inicioPropostas,
            ProposalEndAt = fimPropostas,
            SessionAt = e.StartDate,
            SourceUrl = PesquisaPage,
            DetailUrl = UrlDetalhe(e),
            DiscoveryMethod = "LOCAL_FILTER",
            Items = lotes
                .OrderBy(l => l.Number)
                .Select(l => new NormalizedItem(l.Number, DescricaoLote(l), null, null))
                .ToList(),
        };
    }

    /// <summary>Título do lote com a marcação ME/EPP e a situação quando ela foge do normal —
    /// o texto do item é o que o RelevanceEngine e a tela de oportunidade mostram.</summary>
    public static string DescricaoLote(CelicLote lote)
    {
        var texto = NormalizarTexto(lote.Title) ?? $"Lote {lote.Number}";
        if (lote.ProcessingType == "EXCLUSIVE_TO_MEEPP")
            texto += " [Exclusivo ME/EPP]";
        if (lote.Status is { } status && status != "SCHEDULED" && lote.StatusDescription is { } situacao)
            texto += $" [{situacao}]";
        return texto;
    }

    public static IReadOnlyList<(string Codigo, string Nome)> Familias(string? objeto) =>
        objeto is null
            ? []
            : FamiliaRegex.Matches(objeto)
                .Select(m => (m.Groups[1].Value, m.Groups[2].Value.Trim().TrimEnd('.', ';').Trim()))
                .DistinctBy(f => f.Item1)
                .ToList();

    public static string UrlDetalhe(CelicEdital e) => $"{BaseUrl}/editais/{e.SimplifiedIssuanceNumber}/{e.Id}";

    private static string Data(DateTime? data) => data?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";

    private static string? NormalizarTexto(string? texto) =>
        string.IsNullOrWhiteSpace(texto) ? null : Regex.Replace(texto.Replace("\r\n", "\n"), @"[ \t]+", " ").Trim();
}

public sealed record CelicPagina<T>(
    [property: JsonPropertyName("iTotalDisplayRecords")] int ITotalDisplayRecords,
    [property: JsonPropertyName("data")] List<T> Data);

public sealed record CelicEdital(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("biddingType")] string? BiddingType,
    [property: JsonPropertyName("biddingTypeName")] string? BiddingTypeName,
    [property: JsonPropertyName("issuanceNumber")] string? IssuanceNumber,
    [property: JsonPropertyName("simplifiedIssuanceNumber")] string? SimplifiedIssuanceNumber,
    [property: JsonPropertyName("processNumber")] string? ProcessNumber,
    [property: JsonPropertyName("tradeOffice")] string? TradeOffice,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("legalNormType")] string? LegalNormType,
    [property: JsonPropertyName("startDate"), JsonConverter(typeof(CelicDataConverter))] DateTimeOffset? StartDate,
    [property: JsonPropertyName("publishDate"), JsonConverter(typeof(CelicDataConverter))] DateTimeOffset? PublishDate);

public sealed record CelicLote(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("processingType")] string? ProcessingType,
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("statusDescription")] string? StatusDescription,
    [property: JsonPropertyName("proposalsReceiveStartDate"), JsonConverter(typeof(CelicDataConverter))] DateTimeOffset? ProposalsReceiveStartDate,
    [property: JsonPropertyName("proposalsReceiveEndDate"), JsonConverter(typeof(CelicDataConverter))] DateTimeOffset? ProposalsReceiveEndDate,
    [property: JsonPropertyName("proposalsOpenDate"), JsonConverter(typeof(CelicDataConverter))] DateTimeOffset? ProposalsOpenDate,
    [property: JsonPropertyName("startDate"), JsonConverter(typeof(CelicDataConverter))] DateTimeOffset? StartDate);

/// <summary>Data do portal em UTC: epoch em ms ou ISO sem fuso (horário de Brasília). Formato
/// desconhecido lança com o valor recebido, para a próxima mudança do portal aparecer no log.</summary>
public sealed class CelicDataConverter : JsonConverter<DateTimeOffset?>
{
    private static readonly TimeZoneInfo Brasilia = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var epoch))
            return DateTimeOffset.FromUnixTimeMilliseconds(epoch);
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"CELIC-RS: data em formato desconhecido ({reader.TokenType}).");

        var texto = reader.GetString();
        if (string.IsNullOrWhiteSpace(texto))
            return null;
        if (!DateTime.TryParseExact(texto, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var data))
            throw new JsonException($"CELIC-RS: data em formato desconhecido: \"{texto}\".");
        return new DateTimeOffset(data.Kind == DateTimeKind.Unspecified
            ? TimeZoneInfo.ConvertTimeToUtc(data, Brasilia)
            : data.ToUniversalTime(), TimeSpan.Zero);
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options) =>
        throw new NotSupportedException();
}
