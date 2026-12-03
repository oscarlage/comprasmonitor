using System.Net;
using System.Text;
using System.Text.Json;
using ComprasMonitor.Collector.Opportunities.Paradigma;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class ParadigmaMuralConnectorTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string ReadFixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public async Task DiscoverAsync_UsaEndpointInternoRealEMapeiaCamposEssenciais()
    {
        var fixture = ReadFixture("fiemg_pesquisar_processos.json");

        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("compras.fiemg.com.br", request.RequestUri!.Host);
            Assert.Equal("/portal/WebService/Servicos.asmx/PesquisarProcessos", request.RequestUri.AbsolutePath);
            return Json(fixture);
        }));

        var connector = new ParadigmaMuralConnector(http, ParadigmaPortal.Fiemg);
        var opportunities = await connector.DiscoverAsync([], CancellationToken.None);

        Assert.NotEmpty(opportunities);

        var primeira = opportunities.First(o => o.ExternalId == "15689");
        Assert.Equal("fiemg", primeira.Portal);
        Assert.Equal("fiemg.mural", primeira.Connector);
        Assert.Equal(OpportunitySourceType.Processo, primeira.SourceType);
        Assert.Equal("SDE 2026003963", primeira.ProcessNumber);
        Assert.Contains("armários planejados", primeira.Object);
        Assert.Equal("SESI/DRMG - SEDE", primeira.BuyerEntity);
        Assert.NotNull(primeira.ProposalStartAt);
        Assert.Equal("LOCAL_FILTER", primeira.DiscoveryMethod);
    }

    [Fact]
    public async Task DiscoverAsync_OutroPortalParadigma_UsaHostDoPortalELimpaSentinelas()
    {
        var fixture = ReadFixture("fiec_pesquisar_processos.json");

        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal("portaldecompras.sfiec.org.br", request.RequestUri!.Host);
            return Json(fixture);
        }));

        var connector = new ParadigmaMuralConnector(http, ParadigmaPortal.Fiec);
        var opportunities = await connector.DiscoverAsync([], CancellationToken.None);

        Assert.Equal(40, opportunities.Count);
        Assert.All(opportunities, o =>
        {
            Assert.Equal("fiec", o.Portal);
            Assert.Equal("fiec.mural", o.Connector);
            Assert.Equal("https://portaldecompras.sfiec.org.br/portal/Mural.aspx", o.SourceUrl);
            Assert.DoesNotContain(ParadigmaText.Empty, o.ProcessNumber ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(ParadigmaText.Empty, o.Modality ?? string.Empty, StringComparison.Ordinal);
        });

        var primeira = opportunities.Single(o => o.ExternalId == "17214");
        Assert.Equal("CD036702026", primeira.ProcessNumber);
        Assert.Equal("EQUIPAMENTOS DE REFRIGERAÇÃO", primeira.Object);
        Assert.Equal("FEDERACAO DAS INDUSTRIAS DO ESTADO CEARA", primeira.BuyerEntity);
        // sNmModalidadeTipo vem "" nesse portal: cai para sNmModalidade em vez de gravar vazio.
        Assert.Equal("COMPRA DIRETA", primeira.Modality);
        Assert.Equal("Recebimento de lances", primeira.Status);
    }

    [Fact]
    public async Task EnrichDetailAsync_EnviaModuloDoProcessoVistoNaDescoberta()
    {
        // Sem o nCdModulo correto a API devolve {"d": null} — confirmado contra a FIEC real.
        var fixture = ReadFixture("fiec_pesquisar_processos.json");
        int? moduloEnviado = null;

        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("PesquisarProcessos"))
                return Json(fixture);

            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
            moduloEnviado = body.RootElement.GetProperty("dtoProcesso").GetProperty("nCdModulo").GetInt32();
            return Json("""{"d":{"nCdProcesso":17214,"sDsObjeto":"EQUIPAMENTOS DE REFRIGERAÇÃO","sDsSituacao":"Recebimento de lances","sDsTipoProcesso":"Nacional Brasil","sNmModalidade":"Compra direta","sNmModalidadeTipo":null,"tDtPublicacao":"\/Date(-62135589600000)\/","tDtAberturaSessao":"\/Date(-62135589600000)\/","tDtInicial":"\/Date(1790255700000)\/","tDtFinal":"\/Date(1790355600000)\/"}}""");
        }));

        var connector = new ParadigmaMuralConnector(http, ParadigmaPortal.Fiec);
        var opportunities = await connector.DiscoverAsync([], CancellationToken.None);
        var enriched = await connector.EnrichDetailAsync(opportunities.Single(o => o.ExternalId == "17214"), CancellationToken.None);

        Assert.Equal(19, moduloEnviado);
        Assert.Equal("Nacional Brasil", enriched.ProcessType);
        Assert.Null(enriched.SessionAt); // sentinela de data mínima
        Assert.Equal("Compra direta", enriched.Modality);
    }

    [Fact]
    public async Task DiscoverAsync_OrdenaPorDataInicialDecrescenteComoOMural()
    {
        // Sem ordenação explícita a API ordena por módulo: na FIERGS os 500 primeiros eram só
        // processos de 2014–2024. O Mural.aspx envia TDTINICIAL DESC.
        string? corpo = null;
        using var http = new HttpClient(new Handler(request =>
        {
            corpo = request.Content!.ReadAsStringAsync().Result;
            return Json(ReadFixture("fiergs_pesquisar_processos.json"));
        }));

        var opportunities = await new ParadigmaMuralConnector(http, ParadigmaPortal.Fiergs).DiscoverAsync([], CancellationToken.None);

        using var json = JsonDocument.Parse(corpo!);
        var dto = json.RootElement.GetProperty("dtoProcesso");
        Assert.Equal("TDTINICIAL", dto.GetProperty("sOrdenarPor").GetString());
        Assert.Equal("DESC", dto.GetProperty("sOrdenarPorDirecao").GetString());
        Assert.Equal(30, opportunities.Count);
        Assert.All(opportunities, o => Assert.Equal("fiergs", o.Portal));
    }

    [Fact]
    public async Task Requisicoes_EnviamCorpoComContentLengthNuncaChunked()
    {
        // Com corpo chunked (PostAsJsonAsync) um cache na frente da API devolvia sempre o
        // detalhe do primeiro processo consultado — ver ParadigmaMuralConnector.PostJsonAsync.
        var fixture = ReadFixture("fiec_pesquisar_processos.json");
        var tamanhos = new List<long?>();
        using var http = new HttpClient(new Handler(request =>
        {
            tamanhos.Add(request.Content!.Headers.ContentLength);
            return request.RequestUri!.AbsolutePath.EndsWith("PesquisarProcessos")
                ? Json(fixture)
                : Json("""{"d":{"nCdProcesso":17214,"sDsSituacao":"Recebimento de lances"}}""");
        }));

        var connector = new ParadigmaMuralConnector(http, ParadigmaPortal.Fiec);
        var opportunities = await connector.DiscoverAsync([], CancellationToken.None);
        await connector.EnrichDetailAsync(opportunities.Single(o => o.ExternalId == "17214"), CancellationToken.None);

        Assert.Equal(2, tamanhos.Count);
        Assert.All(tamanhos, t => Assert.True(t > 0));
    }

    [Fact]
    public async Task EnrichDetailAsync_DetalheDeOutroProcesso_EhDescartado()
    {
        var fixture = ReadFixture("fiec_pesquisar_processos.json");
        using var http = new HttpClient(new Handler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("PesquisarProcessos")
                ? Json(fixture)
                : Json("""{"d":{"nCdProcesso":99999,"sDsSituacao":"Recebimento de lances","tDtFinal":"\/Date(1790355600000)\/"}}""")));

        var connector = new ParadigmaMuralConnector(http, ParadigmaPortal.Fiec);
        var original = (await connector.DiscoverAsync([], CancellationToken.None)).Single(o => o.ExternalId == "17214");
        var enriched = await connector.EnrichDetailAsync(original, CancellationToken.None);

        Assert.Same(original, enriched);
    }

    [Fact]
    public async Task HealthCheckAsync_ComListaVazia_RetornaNaoSaudavel()
    {
        using var http = new HttpClient(new Handler(_ => Json("""{"d":[]}""")));
        var connector = new ParadigmaMuralConnector(http, ParadigmaPortal.Fiemg);

        var health = await connector.HealthCheckAsync(CancellationToken.None);

        Assert.False(health.Healthy);
        Assert.Equal(0, health.RecordsScanned);
    }

    [Fact]
    public async Task HealthCheckAsync_ComRegistros_RetornaSaudavel()
    {
        using var http = new HttpClient(new Handler(_ => Json(ReadFixture("fiemg_pesquisar_processos.json"))));
        var connector = new ParadigmaMuralConnector(http, ParadigmaPortal.Fiemg);

        var health = await connector.HealthCheckAsync(CancellationToken.None);

        Assert.True(health.Healthy);
        Assert.True(health.RecordsScanned > 0);
    }
}
