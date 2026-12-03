using System.Net;
using System.Text;

namespace ComprasMonitor.UnitTests;

/// <summary>Responde requisições HTTP de conectores com fixtures reais, sem rede.</summary>
internal sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        return Task.FromResult(respond(request));
    }

    public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    public static string ReadFixture(string name, Encoding? encoding = null) =>
        File.ReadAllText(FixturePath(name), encoding ?? Encoding.UTF8);

    public static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Html(string body, Encoding? encoding = null) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, encoding ?? Encoding.UTF8, "text/html") };
}
