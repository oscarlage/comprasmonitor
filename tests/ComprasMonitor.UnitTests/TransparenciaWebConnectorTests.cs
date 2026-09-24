using ComprasMonitor.Collector.Opportunities.TransparenciaWeb;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class TransparenciaWebConnectorTests
{
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task DiscoverAsync_ConsultaSesiESenaiNoAnoCorrenteEAnterior()
    {
        var fixture = StubHttpHandler.ReadFixture("fiern_transparencia_sesi.json");
        var handler = new StubHttpHandler(request =>
        {
            Assert.Equal("sistematransparenciaweb.com.br", request.RequestUri!.Host);
            return StubHttpHandler.Json(request.RequestUri.Query == "?ano=2026&departamento=SESI-RN&entidade=SESI" ? fixture : "[]");
        });
        using var http = new HttpClient(handler);
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 9, 24, 12, 0, 0, TimeSpan.Zero));

        var opportunities = await new TransparenciaWebConnector(http, TransparenciaWebSite.Fiern, clock).DiscoverAsync([], CancellationToken.None);

        Assert.Equal(
            [
                "?ano=2026&departamento=SESI-RN&entidade=SESI",
                "?ano=2025&departamento=SESI-RN&entidade=SESI",
                "?ano=2026&departamento=SENAI-RN&entidade=SENAI",
                "?ano=2025&departamento=SENAI-RN&entidade=SENAI",
            ],
            handler.Requests.Select(r => r.RequestUri!.Query));
        Assert.Equal(68, opportunities.Count);

        var corrida = opportunities.Single(o => o.ExternalId == "91355");
        Assert.Equal("fiern", corrida.Portal);
        Assert.Equal("fiern.transparencia", corrida.Connector);
        Assert.Equal(OpportunitySourceType.Processo, corrida.SourceType);
        Assert.Equal("SCD-00204", corrida.ProcessNumber);
        Assert.Equal("SCD-SELEÇÃO COM DISPUTA 004/2026", corrida.Title);
        Assert.Equal("SESI-RN", corrida.BuyerEntity);
        Assert.Equal("Homologado", corrida.Status);
        Assert.Contains("Corrida Nacional do SESI", corrida.Object);
        Assert.Equal(new DateTimeOffset(2026, 4, 1, 3, 0, 0, TimeSpan.Zero), corrida.SessionAt);
        Assert.Null(corrida.PublishedAt);
    }

    [Fact]
    public async Task DiscoverAsync_SenaiSp_ConsultaSoODepartamentoDoSite()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("[]"));
        using var http = new HttpClient(handler);
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 9, 24, 12, 0, 0, TimeSpan.Zero));

        var connector = new TransparenciaWebConnector(http, TransparenciaWebSite.SenaiSp, clock);
        await connector.DiscoverAsync([], CancellationToken.None);

        Assert.Equal("senaisp.transparencia", connector.Info.ConnectorId);
        Assert.Equal(
            ["?ano=2026&departamento=SENAI-SP&entidade=SENAI", "?ano=2025&departamento=SENAI-SP&entidade=SENAI"],
            handler.Requests.Select(r => r.RequestUri!.Query));
    }
}
