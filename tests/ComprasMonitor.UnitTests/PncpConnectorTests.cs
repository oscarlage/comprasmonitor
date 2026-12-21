using System.Net;
using System.Text;
using ComprasMonitor.Collector.Opportunities.Pncp;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class PncpConnectorTests
{
    private static string Compra(int seq, string objeto) => $$$"""
        {"numeroControlePNCP":"00394460000141-1-{{{seq:D6}}}/2026","objetoCompra":"{{{objeto}}}",
        "numeroCompra":"PE-{{{seq}}}","anoCompra":2026,"sequencialCompra":{{{seq}}},"modalidadeNome":"Pregão eletrônico",
        "dataAberturaProposta":"2026-09-15T08:00:00","dataEncerramentoProposta":"{{{DateTime.Today.AddDays(5):yyyy-MM-dd}}}T10:00:00",
        "dataPublicacaoPncp":"2026-12-17T09:30:00",
        "orgaoEntidade":{"cnpj":"00394460000141","razaoSocial":"Ministério Teste","esferaId":"M"},
        "unidadeOrgao":{"codigoUnidade":"1","nomeUnidade":"Administração","ufSigla":"ES","municipioNome":"Vitória"}}
        """;

    private sealed class Handler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request), Encoding.UTF8, "application/json") });
    }

    private static readonly EffectiveKeyword Switch = new(Guid.NewGuid(), "Switch", "switch", KeywordType.Product, KeywordMatchType.Word,
        60, false, true, true, true, true, true, false, []);

    [Fact]
    public async Task Discover_KeepsOnlyContratacoesWithKeyword_AndEnrichReadsItems()
    {
        using var http = new HttpClient(new Handler(request => request.RequestUri!.AbsolutePath.EndsWith("/itens")
            ? """[{"numeroItem":1,"descricao":"Switch 24 portas PoE","quantidade":4,"unidadeMedida":"UN"}]"""
            : "{\"data\":[" + Compra(1, "Aquisição de switch gerenciável") + "," + Compra(2, "Material de limpeza") + "],\"totalPaginas\":1,\"totalRegistros\":2}"));
        var connector = new PncpConnector(http);

        var found = Assert.Single(await connector.DiscoverAsync([Switch], CancellationToken.None));
        Assert.Equal("00394460000141-1-000001/2026", found.ExternalId);
        Assert.Equal(PortalIds.Pncp, found.Portal);
        Assert.Equal(OpportunitySphere.Municipal, found.Sphere);
        Assert.Equal(TimeSpan.Zero, found.ProposalStartAt!.Value.Offset);
        Assert.Equal(11, found.ProposalStartAt.Value.Hour); // 08:00 Brasília = 11:00 UTC
        Assert.Equal(new DateTimeOffset(2026, 12, 17, 12, 30, 0, TimeSpan.Zero), found.PublishedAt); // data de divulgação no PNCP

        var enriched = await connector.EnrichDetailAsync(found, CancellationToken.None);
        Assert.Equal("Switch 24 portas PoE", Assert.Single(enriched.Items).Description);
    }
}
