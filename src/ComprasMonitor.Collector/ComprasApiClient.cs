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
        [property: JsonPropertyName("idCompra")] long IdCompra,
        [property: JsonPropertyName("numeroCompra")] string? NumeroCompra,
        [property: JsonPropertyName("anoCompraPncp")] int? AnoCompraPncp,
        [property: JsonPropertyName("unidadeOrgaoCodigoUnidade")] string? UnidadeOrgaoCodigoUnidade,
        [property: JsonPropertyName("codigoModalidade")] int? CodigoModalidade);

    public sealed record ItemContratacao(
        [property: JsonPropertyName("idCompra")] long IdCompra,
        [property: JsonPropertyName("idCompraItem")] long IdCompraItem,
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
        [property: JsonPropertyName("dataResultado")] DateTimeOffset? DataResultado,
        [property: JsonPropertyName("dataAtualizacaoPncp")] DateTimeOffset? DataAtualizacaoPncp);

    private sealed record Envelope<T>([property: JsonPropertyName("resultado")] List<T>? Resultado);

    /// <summary>
    /// Busca a contratação correspondente ao processo (por UASG+modalidade, filtrando o
    /// resultado por número+ano) — a API não tem um filtro direto por número/ano, então
    /// consulta por janela de data e filtra do lado do cliente.
    ///
    /// Duas descobertas de 21/09/2026 (testado contra processos reais em produção), que
    /// corrigem a suposição original desta busca:
    /// 1. <c>dataPublicacaoPncpInicial</c>/<c>Final</c> não aceita janela maior que 365 dias —
    ///    a versão anterior pedia ~730 dias (<c>ano-1</c> a <c>ano+1</c>) e SEMPRE recebia
    ///    HTTP 400 (nunca funcionou; era registrado como "falha", não "sem dado").
    /// 2. A data de publicação no PNCP pode ficar bem depois do "ano" do identificador —
    ///    um processo real, numerado .../2025, só apareceu nesta API em maio de 2026. Uma
    ///    janela única de 365 dias em torno do ano não é suficiente; varre-se várias janelas
    ///    consecutivas de <c>ano-1</c> (meio do ano) até hoje.
    /// </summary>
    public async Task<Contratacao?> BuscarContratacaoAsync(
        int uasg, int modalidadeCodigo, int numero, int ano, CancellationToken ct = default)
    {
        var numeroTexto = numero.ToString();
        var hoje = DateOnly.FromDateTime(DateTime.UtcNow);
        var janelaInicio = new DateOnly(ano - 1, 7, 1);
        const int maxJanelas = 8; // ~8 anos de cobertura no pior caso — nunca deveria chegar perto disso

        for (var janela = 0; janela < maxJanelas && janelaInicio <= hoje; janela++)
        {
            var janelaFim = janelaInicio.AddDays(364);
            if (janelaFim > hoje) janelaFim = hoje;

            var encontrada = await BuscarNaJanelaAsync(uasg, modalidadeCodigo, ano, numeroTexto, janelaInicio, janelaFim, ct);
            if (encontrada is not null) return encontrada;

            janelaInicio = janelaFim.AddDays(1);
        }

        return null;
    }

    private async Task<Contratacao?> BuscarNaJanelaAsync(
        int uasg, int modalidadeCodigo, int ano, string numeroTexto, DateOnly inicio, DateOnly fim, CancellationToken ct)
    {
        for (var pagina = 1; pagina <= 20; pagina++)
        {
            var url = $"{BaseUrl}/modulo-contratacoes/1_consultarContratacoes_PNCP_14133"
                + $"?pagina={pagina}&tamanhoPagina=50&unidadeOrgaoCodigoUnidade={uasg:D6}"
                + $"&codigoModalidade={modalidadeCodigo}&dataPublicacaoPncpInicial={inicio:yyyy-MM-dd}&dataPublicacaoPncpFinal={fim:yyyy-MM-dd}";

            var page = await GetAsync<Envelope<Contratacao>>(url, ct);
            var itens = page?.Resultado ?? [];
            if (itens.Count == 0) return null;

            var encontrada = itens.FirstOrDefault(c =>
                c.AnoCompraPncp == ano && NumeroBate(c.NumeroCompra, numeroTexto));
            if (encontrada is not null) return encontrada;

            if (itens.Count < 50) return null; // última página desta janela
        }

        return null;
    }

    /// <summary>Todos os itens de uma contratação (paginado, filtrado do lado do cliente por idCompra).</summary>
    public async Task<IReadOnlyList<ItemContratacao>> BuscarItensAsync(
        long idCompra, string unidadeOrgaoCodigoUnidade, CancellationToken ct = default)
    {
        var resultado = new List<ItemContratacao>();
        for (var pagina = 1; pagina <= 20; pagina++)
        {
            var url = $"{BaseUrl}/modulo-contratacoes/2_consultarItensContratacoes_PNCP_14133"
                + $"?pagina={pagina}&tamanhoPagina=50&unidadeOrgaoCodigoUnidade={unidadeOrgaoCodigoUnidade}";

            var page = await GetAsync<Envelope<ItemContratacao>>(url, ct);
            var itens = page?.Resultado ?? [];
            if (itens.Count == 0) break;

            resultado.AddRange(itens.Where(i => i.IdCompra == idCompra));
            if (itens.Count < 50) break;
        }

        return resultado;
    }

    private static bool NumeroBate(string? numeroCompra, string numeroEsperado) =>
        numeroCompra is not null && numeroCompra.TrimStart('0') == numeroEsperado.TrimStart('0');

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
