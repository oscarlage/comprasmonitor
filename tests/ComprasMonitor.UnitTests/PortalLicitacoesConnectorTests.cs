using ComprasMonitor.Collector.Opportunities.PortalLicitacoes;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class PortalLicitacoesConnectorTests
{
    [Fact]
    public async Task DiscoverAsync_PaginaAteCountEMapeiaCamposEDocumentos()
    {
        var fixture = StubHttpHandler.ReadFixture("fiepi_licitacoes.json");
        var handler = new StubHttpHandler(request =>
        {
            Assert.Equal("licitacao.fiepi.com.br", request.RequestUri!.Host);
            Assert.Equal("/api/licitacoes/", request.RequestUri.AbsolutePath);
            Assert.Contains("status=A", request.RequestUri.Query);
            // Só a primeira página tem fixture real; as demais vêm vazias para encerrar o laço.
            return StubHttpHandler.Json(request.RequestUri.Query.Contains("page=1")
                ? fixture
                : """{"count":229,"next":null,"previous":null,"results":[]}""");
        });
        using var http = new HttpClient(handler);

        var opportunities = await new PortalLicitacoesConnector(http, PortalLicitacoesSite.Fiepi).DiscoverAsync([], CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        Assert.NotEmpty(opportunities);
        Assert.Equal(opportunities.Count, opportunities.Select(o => o.ExternalId).Distinct().Count());

        var leilao = opportunities.Single(o => o.ExternalId == "441");
        Assert.Equal("fiepi", leilao.Portal);
        Assert.Equal("fiepi.licitacoes", leilao.Connector);
        Assert.Equal(OpportunitySourceType.Processo, leilao.SourceType);
        Assert.Equal("001/2026", leilao.ProcessNumber);
        Assert.Equal("Venda dos bens móveis", leilao.Object);
        Assert.Equal("SESI", leilao.BuyerEntity);
        Assert.Equal("RLC Leilao", leilao.Modality);
        Assert.Equal("Aberto/Em execução", leilao.Status);
        Assert.Equal(new DateTimeOffset(2026, 9, 30, 3, 0, 0, TimeSpan.Zero), leilao.SessionAt);

        var edital = leilao.Documents.First();
        Assert.Equal("Edital", edital.Name);
        Assert.Equal("EDITAL", edital.DocumentType);
        Assert.Equal("https://licitacao.fiepi.com.br/media/31082026_mSESjFL.pdf", edital.Url);
    }

    [Fact]
    public async Task DiscoverAsync_Fieam_MesmoContratoComDataIso()
    {
        var fixture = StubHttpHandler.ReadFixture("fieam_licitacoes.json");
        var handler = new StubHttpHandler(request =>
        {
            Assert.Equal("licitacoes.fieam.com.br", request.RequestUri!.Host);
            return StubHttpHandler.Json(request.RequestUri.Query.Contains("page=1")
                ? fixture
                : """{"count":131,"next":null,"previous":null,"results":[]}""");
        });
        using var http = new HttpClient(handler);

        var opportunities = await new PortalLicitacoesConnector(http, PortalLicitacoesSite.Fieam).DiscoverAsync([], CancellationToken.None);

        var processo = opportunities.Single(o => o.ExternalId == "2038");
        Assert.Equal("fieam", processo.Portal);
        Assert.Equal("fieam.licitacoes", processo.Connector);
        Assert.Equal("143/2026", processo.ProcessNumber);
        Assert.Equal("Em andamento", processo.Status);
        // "2026-10-01" (formato ISO deste site) em Manaus/Brasília -03:00.
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 3, 0, 0, TimeSpan.Zero), processo.SessionAt);
        Assert.StartsWith("https://licitacoes.fieam.com.br/media/", processo.Documents.First().Url);
    }
}
