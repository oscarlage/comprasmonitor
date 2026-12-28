using System.Net;
using ComprasMonitor.Collector.Opportunities;

namespace ComprasMonitor.UnitTests;

public class RetentativaHandlerTests
{
    private static (HttpClient Http, StubHttpHandler Stub) Criar(Func<int, HttpResponseMessage> responder)
    {
        var chamadas = 0;
        var stub = new StubHttpHandler(_ => responder(++chamadas));
        return (new HttpClient(new RetentativaHandler(TimeSpan.Zero, TimeSpan.Zero) { InnerHandler = stub }), stub);
    }

    [Fact]
    public async Task QuedaDeConexaoE503_TentaDeNovo_ReenviandoOCorpo()
    {
        var corpos = new List<string>();
        var chamadas = 0;
        var stub = new StubHttpHandler(r =>
        {
            corpos.Add(r.Content!.ReadAsStringAsync().Result);
            return ++chamadas switch
            {
                1 => throw new HttpRequestException("reset"),
                2 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                _ => StubHttpHandler.Json("{}"),
            };
        });
        using var http = new HttpClient(new RetentativaHandler(TimeSpan.Zero, TimeSpan.Zero) { InnerHandler = stub });

        using var response = await http.PostAsync("https://portal.test/x", new StringContent("consulta"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["consulta", "consulta", "consulta"], corpos);
    }

    [Fact]
    public async Task ConexaoQueNaoAbre_DesisteDepoisDeTresTentativas()
    {
        var (http, stub) = Criar(_ => throw new TaskCanceledException("connect", new TimeoutException()));
        await Assert.ThrowsAsync<TaskCanceledException>(() => http.GetAsync("https://portal.test/x"));
        Assert.Equal(3, stub.Requests.Count);
    }

    [Theory]
    [InlineData("https://portal.test/x", HttpStatusCode.Forbidden)]
    [InlineData("https://portal.test/x", HttpStatusCode.TooManyRequests)]
    [InlineData("https://pncp.gov.br/x", HttpStatusCode.ServiceUnavailable)]
    public async Task RecusaOuPortalComPoliticaPropria_NaoRepete(string url, HttpStatusCode status)
    {
        var (http, stub) = Criar(_ => new HttpResponseMessage(status));
        Assert.Equal(status, (await http.GetAsync(url)).StatusCode);
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task DesafioDoCloudflare_ErroExplicito_SemInsistir()
    {
        var (http, stub) = Criar(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Forbidden);
            r.Headers.Add("cf-mitigated", "challenge");
            return r;
        });
        var ex = await Assert.ThrowsAsync<DesafioAntiRoboException>(() => http.GetAsync("https://portal.test/x"));
        Assert.Contains("anti-robô", ex.Message);
        Assert.Single(stub.Requests);
    }
}
