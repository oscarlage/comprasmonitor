using System.Text;
using ComprasMonitor.Collector.Opportunities.Fieg;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class FiegConnectorTests
{
    // O portal serve ISO-8859-1 (Content-Type: text/html;charset=iso-8859-1).
    private static string ReadFixture(string name) => StubHttpHandler.ReadFixture(name, Encoding.Latin1);

    [Fact]
    public void Parse_ListagemDeLicitacoes_ExtraiTituloNumeroEntidadeEAbertura()
    {
        var page = FiegListParser.Parse(ReadFixture("fieg_licitacoes_p1.html"));

        Assert.Equal(36, page.TotalItems);
        Assert.Equal(20, page.Rows.Count);

        var primeira = page.Rows.Single(r => r.ExternalId == "5999");
        Assert.Equal("LicitacaoVisualizar.do?acao=carregar&vo.codigo=5999", primeira.DetailPath);
        Assert.Equal("Credenciamento nº 001/2022 - SESI", primeira.Title);
        Assert.Equal("Credenciamento", primeira.Modality);
        Assert.Equal("001/2022", primeira.Number);
        Assert.Equal("SESI", primeira.Entity);
        Assert.Null(primeira.Status);
        Assert.StartsWith("Contratação de pessoas jurídicas", primeira.Object);
        // 31/12/2026 08:00 em Goiânia (-03:00) = 11:00 UTC.
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 11, 0, 0, TimeSpan.Zero), primeira.OpeningAt);

        Assert.Contains(page.Rows, r => r.Modality == "RCA Disputa Aberta" && r.Entity == "Conjunto");
    }

    [Fact]
    public void Parse_CotacaoFinalizada_SeparaStatusDoTitulo()
    {
        var page = FiegListParser.Parse(ReadFixture("fieg_cotacoes_todas.html"));

        var finalizada = page.Rows.Single(r => r.ExternalId == "10788");
        Assert.Equal("Cotação nº 026/0000 - SESI", finalizada.Title);
        Assert.Equal("SESI", finalizada.Entity);
        Assert.Equal("Finalizada", finalizada.Status);
        Assert.Contains("Link IP Dedicado 500Mbps", finalizada.Object);
    }

    [Fact]
    public async Task DiscoverAsync_Licitacoes_PercorreTodasAsPaginasDoDisplaytag()
    {
        var p1 = ReadFixture("fieg_licitacoes_p1.html");
        var p2 = ReadFixture("fieg_licitacoes_p2.html");
        var handler = new StubHttpHandler(request =>
        {
            Assert.Equal("www.fieg.com.br", request.RequestUri!.Host);
            Assert.Contains("filtro.status=1", request.RequestUri.Query);
            return StubHttpHandler.Html(request.RequestUri.Query.Contains("page=2") ? p2 : p1, Encoding.Latin1);
        });
        using var http = new HttpClient(handler);

        var opportunities = await new FiegConnector(http, FiegListing.Licitacoes).DiscoverAsync([], CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(36, opportunities.Count);
        Assert.All(opportunities, o =>
        {
            Assert.Equal("fieg", o.Portal);
            Assert.Equal("fieg.licitacoes", o.Connector);
            Assert.Equal(OpportunitySourceType.Processo, o.SourceType);
        });

        var primeira = opportunities.Single(o => o.ExternalId == "5999");
        Assert.Equal("https://www.fieg.com.br/licitacao/site/LicitacaoVisualizar.do?acao=carregar&vo.codigo=5999", primeira.DetailUrl);
        Assert.Equal("Em andamento", primeira.Status);
        Assert.NotNull(primeira.SessionAt);
    }

    [Fact]
    public async Task DiscoverAsync_CotacoesEmAndamento_UmaPaginaSo()
    {
        var html = ReadFixture("fieg_cotacoes.html");
        var handler = new StubHttpHandler(_ => StubHttpHandler.Html(html, Encoding.Latin1));
        using var http = new HttpClient(handler);

        var opportunities = await new FiegConnector(http, FiegListing.Cotacoes).DiscoverAsync([], CancellationToken.None);

        Assert.Single(handler.Requests);
        Assert.Equal(10, opportunities.Count);
        Assert.All(opportunities, o => Assert.Equal(OpportunitySourceType.Cotacao, o.SourceType));
        Assert.Contains(opportunities, o => o.ExternalId == "10971" && o.ProcessNumber == "026/0004");
    }
}
