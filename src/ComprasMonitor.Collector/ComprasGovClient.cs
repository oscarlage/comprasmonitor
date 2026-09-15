using Microsoft.Playwright;

namespace ComprasMonitor.Collector;

/// <summary>Resultado bruto de uma chamada ao Compras.gov, antes de qualquer normalização.</summary>
public sealed record ComprasGovResponse(
    int HttpStatus,
    string Body,
    IReadOnlyDictionary<string, string> Headers,
    int ResponseTimeMs);

/// <summary>
/// Cliente do Compras.gov.br. Todas as chamadas acontecem de dentro do contexto de uma
/// página pública carregada via Playwright — o token `captcha` é emitido pelo fluxo
/// legítimo do portal, nunca reproduzido ou forjado (ver COMPRASGOV_API_MAPEADA.md §7).
/// </summary>
public sealed class ComprasGovClient : IAsyncDisposable
{
    private const string BaseUrl = "https://cnetmobile.estaleiro.serpro.gov.br";
    private const string VersionNumber = "6.4.0";

    private readonly IPlaywright _playwright;
    private readonly IBrowser _browser;
    private readonly IPage _page;

    private ComprasGovClient(IPlaywright playwright, IBrowser browser, IPage page)
    {
        _playwright = playwright;
        _browser = browser;
        _page = page;
    }

    public static async Task<ComprasGovClient> CreateAsync(string comprasGovId)
    {
        var playwright = await Playwright.CreateAsync();
        var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();

        var publicPageUrl = $"{BaseUrl}/comprasnet-web/public/compras/acompanhamento-compra?compra={comprasGovId}";
        await page.GotoAsync(publicPageUrl, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        return new ComprasGovClient(playwright, browser, page);
    }

    /// <summary>GET /comprasnet-fase-externa/public/v1/compras/{comprasGovId}/itens</summary>
    public Task<ComprasGovResponse> GetItensAsync(string comprasGovId) =>
        FetchAsync($"/comprasnet-fase-externa/public/v1/compras/{comprasGovId}/itens");

    /// <summary>GET .../itens/{numero}/detalhamento — cacheável (max-age=600 no portal).</summary>
    public Task<ComprasGovResponse> GetDetalhamentoAsync(string comprasGovId, int numero) =>
        FetchAsync($"/comprasnet-fase-externa/public/v1/compras/{comprasGovId}/itens/{numero}/detalhamento",
            extraHeaders: new Dictionary<string, string> { ["habilitar-cache"] = "true" });

    /// <summary>GET .../itens/{numero}/propostas — todos os participantes numa chamada só.</summary>
    public Task<ComprasGovResponse> GetPropostasAsync(string comprasGovId, int numero) =>
        FetchAsync($"/comprasnet-fase-externa/public/v1/compras/{comprasGovId}/itens/{numero}/propostas?ordenacao-propostas=V");

    /// <summary>GET /comprasnet-mensagem/v2/chat/{comprasGovId} — sem variante autenticada.</summary>
    public Task<ComprasGovResponse> GetChatAsync(string comprasGovId, int page = 0, int size = 10) =>
        FetchAsync($"/comprasnet-mensagem/v2/chat/{comprasGovId}"
            + $"?size={size}&page={page}&legadoAsp=false&incluirMensagensCompra=true");

    /// <summary>Quadro informativo / avisos do certame.</summary>
    public Task<ComprasGovResponse> GetInformativosAsync(string comprasGovId) =>
        FetchAsync($"/comprasnet-fase-externa/public/v1/compras/{comprasGovId}/informativos");

    private async Task<ComprasGovResponse> FetchAsync(string path, IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        var url = BaseUrl + path;
        var started = DateTimeOffset.UtcNow;

        // Executado dentro do contexto da página: o navegador anexa o token `captcha`
        // corrente do portal automaticamente, como faria uma chamada legítima do front.
        var script = extraHeaders is null
            ? "async (url) => { const r = await fetch(url, { credentials: 'include' }); const body = await r.text(); return { status: r.status, body, headers: Object.fromEntries(r.headers.entries()) }; }"
            : "async ([url, headers]) => { const r = await fetch(url, { credentials: 'include', headers }); const body = await r.text(); return { status: r.status, body, headers: Object.fromEntries(r.headers.entries()) }; }";

        var arg = extraHeaders is null ? (object)url : new object[] { url, extraHeaders };
        var result = await _page.EvaluateAsync<FetchResult>(script, arg);

        var elapsedMs = (int)(DateTimeOffset.UtcNow - started).TotalMilliseconds;
        return new ComprasGovResponse(result.Status, result.Body, result.Headers, elapsedMs);
    }

    public static string XVersionNumber => VersionNumber;

    public async ValueTask DisposeAsync()
    {
        await _browser.DisposeAsync();
        _playwright.Dispose();
    }

    private sealed class FetchResult
    {
        public int Status { get; set; }
        public string Body { get; set; } = string.Empty;
        public Dictionary<string, string> Headers { get; set; } = new();
    }
}
