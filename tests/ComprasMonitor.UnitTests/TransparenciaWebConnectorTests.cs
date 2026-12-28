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
        // 68 linhas na API, 66 processos (idLicitacao) distintos.
        Assert.Equal(66, opportunities.Count);

        var corrida = opportunities.Single(o => o.ExternalId == "188");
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

    /// <summary>Linha real do SESI-MT (28/12/2026), só com os campos lidos.</summary>
    [Fact]
    public async Task DiscoverAsync_Fiemt_ConsultaSesiESenai_EPrefixaOId()
    {
        const string linha = """[{"codigoLicitacao":193552,"idLicitacao":637,"numero":"CHA 077/2026 OC 1022-06/2026","titulo":"CHA 077/2026 OC 1022-06/2026","dataAbertura":"24/07/2026","nmEmpresa":"SFIEMT","modalidade":"RCA - Disputa aberta","objeto":"AQUISIÇÃO DE LICENÇAS DE SOFTWARE DA PLATAFORMA ARCSERVE UPD 10.X PREMIUM","statusLicitacao":"Homologado"}]""";
        var handler = new StubHttpHandler(r => StubHttpHandler.Json(r.RequestUri!.Query.Contains("ano=2026&departamento=SESI-MT") ? linha : "[]"));
        using var http = new HttpClient(handler);
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero));

        var o = Assert.Single(await new TransparenciaWebConnector(http, TransparenciaWebSite.Fiemt, clock).DiscoverAsync([], default));

        Assert.Equal(("fiemt", "fiemt.transparencia", "tw-637"), (o.Portal, o.Connector, o.ExternalId));
        Assert.Equal(
            ["?ano=2026&departamento=SESI-MT&entidade=SESI", "?ano=2025&departamento=SESI-MT&entidade=SESI",
             "?ano=2026&departamento=SENAI-MT&entidade=SENAI", "?ano=2025&departamento=SENAI-MT&entidade=SENAI"],
            handler.Requests.Select(r => r.RequestUri!.Query));
    }

    [Fact]
    public async Task DiscoverAsync_SesiSp_UmaOportunidadePorProcessoComASessaoMaisRecente()
    {
        var porAno = new Dictionary<string, string>
        {
            ["?ano=2026&departamento=SESI-SP&entidade=SESI"] = StubHttpHandler.ReadFixture("sesisp_transparencia_2026.json"),
            ["?ano=2025&departamento=SESI-SP&entidade=SESI"] = StubHttpHandler.ReadFixture("sesisp_transparencia_2025.json"),
        };
        var handler = new StubHttpHandler(request => StubHttpHandler.Json(porAno[request.RequestUri!.Query]));
        using var http = new HttpClient(handler);
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero));

        var opportunities = await new TransparenciaWebConnector(http, TransparenciaWebSite.SesiSp, clock).DiscoverAsync([], CancellationToken.None);

        // 5 linhas: um processo nas consultas de 2025 e 2026, outro com três sessões em 2025.
        Assert.Equal(["3000333290", "3000406632"], opportunities.Select(o => o.ExternalId).Order());
        var tresSessoes = opportunities.Single(o => o.ExternalId == "3000333290");
        Assert.Equal(new DateTimeOffset(2025, 3, 6, 3, 0, 0, TimeSpan.Zero), tresSessoes.SessionAt);
        Assert.Equal("000000427/2024", tresSessoes.ProcessNumber);
    }
}
