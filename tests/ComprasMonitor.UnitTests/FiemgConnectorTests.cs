using System.Net;
using System.Text;
using ComprasMonitor.Collector.Opportunities.Fiemg;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class FiemgConnectorTests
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

        var connector = new FiemgConnector(http);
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
    public async Task HealthCheckAsync_ComListaVazia_RetornaNaoSaudavel()
    {
        using var http = new HttpClient(new Handler(_ => Json("""{"d":[]}""")));
        var connector = new FiemgConnector(http);

        var health = await connector.HealthCheckAsync(CancellationToken.None);

        Assert.False(health.Healthy);
        Assert.Equal(0, health.RecordsScanned);
    }

    [Fact]
    public async Task HealthCheckAsync_ComRegistros_RetornaSaudavel()
    {
        using var http = new HttpClient(new Handler(_ => Json(ReadFixture("fiemg_pesquisar_processos.json"))));
        var connector = new FiemgConnector(http);

        var health = await connector.HealthCheckAsync(CancellationToken.None);

        Assert.True(health.Healthy);
        Assert.True(health.RecordsScanned > 0);
    }
}
