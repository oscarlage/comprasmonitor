using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ComprasMonitor.Collector;

/// <summary>
/// Cliente da API oficial de dados abertos do Compras.gov.br (dadosabertos.compras.gov.br,
/// módulo 07 - Contratações/PNCP 14133/2021). Pública, sem captcha, sem autenticação nas
/// consultas de leitura — diferente do sistema cnetmobile que a extensão observa. Cobre só
/// itens e resultado final (fornecedor vencedor); NÃO cobre propostas de todos os
/// participantes durante a disputa nem mensagens/chat — essas continuam exclusivas da
/// extensão. Ver ItemOficial para o porquê de não tentar casar a numeração desta API com
/// ProcessItem.
/// </summary>
public sealed class ComprasApiClient(HttpClient http)
{
    private const string BaseUrl = "https://dadosabertos.compras.gov.br";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const int MaxAttempts = 3;
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

    public sealed record Contratacao(
        [property: JsonPropertyName("idCompra")] string IdCompra,
        [property: JsonPropertyName("numeroCompra")] string? NumeroCompra,
        [property: JsonPropertyName("anoCompraPncp")] int? AnoCompraPncp,
        [property: JsonPropertyName("unidadeOrgaoCodigoUnidade")] string? UnidadeOrgaoCodigoUnidade,
        [property: JsonPropertyName("codigoModalidade")] int? CodigoModalidade,
        [property: JsonPropertyName("modalidadeNome")] string? ModalidadeNome,
        [property: JsonPropertyName("objetoCompra")] string? ObjetoCompra,
        [property: JsonPropertyName("orgaoEntidadeRazaoSocial")] string? OrgaoEntidadeRazaoSocial,
        // Texto cru, sem fuso (horário de Brasília) — mesmo formato dos campos Pncp* de Process.
        [property: JsonPropertyName("dataAberturaPropostaPncp")] string? DataAberturaPropostaPncp = null,
        [property: JsonPropertyName("dataEncerramentoPropostaPncp")] string? DataEncerramentoPropostaPncp = null);

    public sealed record ItemContratacao(
        [property: JsonPropertyName("idCompra")] string IdCompra,
        [property: JsonPropertyName("idCompraItem")] string IdCompraItem,
        [property: JsonPropertyName("numeroItemCompra")] int? NumeroItemCompra,
        [property: JsonPropertyName("numeroItemPncp")] int? NumeroItemPncp,
        [property: JsonPropertyName("numeroGrupo")] int? NumeroGrupo,
        [property: JsonPropertyName("descricaoResumida")] string? DescricaoResumida,
        [property: JsonPropertyName("descricaodetalhada")] string? DescricaoDetalhada,
        [property: JsonPropertyName("situacaoCompraItem")] string? SituacaoCompraItem,
        [property: JsonPropertyName("situacaoCompraItemNome")] string? SituacaoCompraItemNome,
        [property: JsonPropertyName("quantidade")] decimal? Quantidade,
        [property: JsonPropertyName("valorUnitarioEstimado")] decimal? ValorUnitarioEstimado,
        [property: JsonPropertyName("valorTotal")] decimal? ValorTotalEstimado,
        [property: JsonPropertyName("temResultado")] bool? TemResultado,
        [property: JsonPropertyName("codFornecedor")] string? CodFornecedor,
        [property: JsonPropertyName("nomeFornecedor")] string? NomeFornecedor,
        [property: JsonPropertyName("quantidadeResultado")] decimal? QuantidadeResultado,
        [property: JsonPropertyName("valorUnitarioResultado")] decimal? ValorUnitarioResultado,
        [property: JsonPropertyName("valorTotalResultado")] decimal? ValorTotalResultado,
        [property: JsonPropertyName("dataResultado"), JsonConverter(typeof(DataBrasiliaConverter))] DateTimeOffset? DataResultado,
        [property: JsonPropertyName("dataAtualizacaoPncp"), JsonConverter(typeof(DataBrasiliaConverter))] DateTimeOffset? DataAtualizacaoPncp);

    /// <summary>
    /// A API publica datas sem fuso e em formatos variados no mesmo registro
    /// (<c>"2024-02-09 00:00:00.0000000"</c> em dataResultado, <c>"2025-03-17T20:57:14"</c> em
    /// dataAtualizacaoPncp) — o conversor padrão rejeita o primeiro. Horário sem offset é de
    /// Brasília (UTC−3, sem horário de verão desde 2019); devolve em UTC porque o Npgsql só
    /// grava DateTimeOffset com offset zero em timestamptz.
    /// </summary>
    private sealed class DataBrasiliaConverter : JsonConverter<DateTimeOffset?>
    {
        private static readonly TimeSpan Brasilia = TimeSpan.FromHours(-3);

        public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String) return null;
            var texto = reader.GetString();
            if (string.IsNullOrWhiteSpace(texto)) return null;

            if (DateTime.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.None, out var data) && data.Kind == DateTimeKind.Unspecified)
                return new DateTimeOffset(data, Brasilia).ToUniversalTime();
            return DateTimeOffset.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.None, out var comOffset)
                ? comOffset.ToUniversalTime()
                : null;
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }

    private sealed record Envelope<T>([property: JsonPropertyName("resultado")] List<T>? Resultado);

    /// <summary>
    /// Busca a contratação pelo identificador Compras.gov de 17 dígitos, que é exatamente o
    /// <c>idCompra</c> desta API (UASG+modalidade+número+ano — confirmado contra a API em
    /// 24/09/2026). Consulta direta por id: sem janela de datas nem paginação, então funciona
    /// igual para certame corrente ou antigo.
    ///
    /// Histórico: até 24/09/2026 a busca varria janelas de <c>dataPublicacaoPncp</c> por
    /// UASG+modalidade e filtrava número/ano no cliente, e os itens vinham da listagem por
    /// UASG sem as datas obrigatórias <c>dataInclusaoPncpInicial</c>/<c>Final</c> — a API
    /// respondia 404 em toda chamada de itens, então nenhum item oficial jamais foi gravado.
    /// </summary>
    public async Task<Contratacao?> BuscarContratacaoAsync(string idCompra, CancellationToken ct = default)
    {
        var url = $"{BaseUrl}/modulo-contratacoes/1.1_consultarContratacoes_PNCP_14133_Id"
            + $"?tipo=idCompra&codigo={Uri.EscapeDataString(idCompra)}";
        var page = await GetAsync<Envelope<Contratacao>>(url, ct);
        return page?.Resultado?.FirstOrDefault(c => c.IdCompra == idCompra);
    }

    /// <summary>Todos os itens de uma contratação, consultados direto pelo <c>idCompra</c>.</summary>
    public async Task<IReadOnlyList<ItemContratacao>> BuscarItensAsync(string idCompra, CancellationToken ct = default)
    {
        var url = $"{BaseUrl}/modulo-contratacoes/2.1_consultarItensContratacoes_PNCP_14133_Id"
            + $"?tipo=idCompra&codigo={Uri.EscapeDataString(idCompra)}";
        var page = await GetAsync<Envelope<ItemContratacao>>(url, ct);
        return (page?.Resultado ?? []).Where(i => i.IdCompra == idCompra).ToList();
    }

    private async Task<T?> GetAsync<T>(string url, CancellationToken ct) where T : class
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await http.GetAsync(url, ct);
                if (response.StatusCode == HttpStatusCode.NoContent) return null;
                if ((response.StatusCode == (HttpStatusCode)429 || (int)response.StatusCode >= 500) && attempt < MaxAttempts)
                {
                    await Task.Delay(RetryDelays[attempt - 1], ct);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadAsStringAsync(ct);
                return JsonSerializer.Deserialize<T>(body, JsonOptions);
            }
            catch (Exception ex) when (attempt < MaxAttempts && ex is HttpRequestException or IOException
                || (ex is TaskCanceledException && !ct.IsCancellationRequested && attempt < MaxAttempts))
            {
                await Task.Delay(RetryDelays[attempt - 1], ct);
            }
        }
    }
}
