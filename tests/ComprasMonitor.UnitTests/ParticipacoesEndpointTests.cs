using System.Net;
using System.Text;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Connectors;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ComprasMonitor.UnitTests;

public class ParticipacoesEndpointTests
{
    private static async Task Seed(TestDbContextFactory factory)
    {
        factory.Db.Companies.Add(new Company { Id = factory.CompanyId, Name = "Teste", Document = "12345678000190" });
        await factory.Db.SaveChangesAsync();
    }

    private static ParticipacaoCapturaRequest Capture(string body, int status = 200) =>
        new("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-fase-externa/v1/compras/participacoes?tamanhoPagina=10&pagina=0&filtro=2", status, body, DateTimeOffset.UtcNow);

    private const string SampleBody = """
        [{"compra":{"numeroUasg":926790,"modalidade":5,"numero":90007,"ano":2025,"chaveCompraPncp":"0716169900011010000402025","nomeUasg":"HOSPITAL X","nomeOrgao":"HOSPITAL X","objetoCompra":"Objeto teste"}}]
        """;

    private static string SampleBodyComFase(string fase) =>
        "[{\"compra\":{\"numeroUasg\":926790,\"modalidade\":5,\"numero\":90007,\"ano\":2025,"
        + "\"faseCompraFaseExterna\":\"" + fase + "\",\"nomeOrgao\":\"HOSPITAL X\"}}]";

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
    }

    /// <summary>Simula o PNCP fora do ar/contratação não encontrada — o enriquecimento é
    /// best-effort, então isso nunca deve impedir a descoberta do processo em si.</summary>
    private static PncpClient UnavailablePncpClient() =>
        new(new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.NoContent))), new MemoryCache(new MemoryCacheOptions()));

    private static PncpClient RespondingPncpClient(string compraJson) =>
        new(new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(compraJson, Encoding.UTF8, "application/json") })), new MemoryCache(new MemoryCacheOptions()));

    [Fact]
    public async Task NewEntry_CreatesProcess_WithAgenteOriginAndPncpLink()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);

        var result = await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBody)]), UnavailablePncpClient(), default);
        var ok = Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok<ParticipacoesResponse>>(result);
        var resultado = Assert.Single(ok.Value!.Processos);
        Assert.Equal("92679005900072025", resultado.ComprasGovId);
        Assert.True(resultado.Novo);

        var process = await f.Db.Processes.SingleAsync();
        Assert.Equal(ProcessOrigin.Agente, process.Origin);
        Assert.True(process.MonitoringEnabled);
        // "chaveCompraPncp" vem compacto (25 dígitos) — precisa virar o formato canônico que
        // o resto do app espera, senão ConnectorCatalog.GetProcessUrl lança ao montar o link
        // (foi exatamente isso que quebrou /Processos em produção antes desta correção).
        Assert.Equal("07161699000110-1-000040/2025", process.PncpId);
        Assert.Equal(926790, process.Uasg);
        Assert.Equal(5, process.ModalidadeCodigo);
        Assert.Equal(90007, process.Numero);
        Assert.Equal(2025, process.Ano);
        Assert.Equal(2, await f.Db.ProcessSources.CountAsync());

        // Regressão: o link do PNCP precisa ser montável sem lançar para qualquer processo
        // criado por este endpoint — é essa chamada que quebrava a tela inteira antes.
        var url = ConnectorCatalog.GetForPortal(PortalIds.Pncp).GetProcessUrl(process.PncpId!);
        Assert.Contains("07161699000110", url);
    }

    /// <summary>Quando o PNCP responde, o processo é enriquecido com título, modalidade e
    /// prazos — dado que a listagem de participações não traz.</summary>
    [Fact]
    public async Task NewEntry_WithPncpAvailable_EnrichesTitleAndModalidade()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        const string compraJson = """
            {"numeroControlePNCP":"07161699000110-1-000040/2025","objetoCompra":"Objeto detalhado do PNCP",
            "numeroCompra":"PE-0040","anoCompra":2025,"sequencialCompra":40,"modalidadeNome":"Pregão eletrônico",
            "dataAberturaProposta":"2026-06-22T10:00:00","dataEncerramentoProposta":"2026-06-30T10:00:00",
            "orgaoEntidade":{"cnpj":"07161699000110","razaoSocial":"Defensoria Pública do Estado de Roraima"},
            "unidadeOrgao":{"codigoUnidade":"UNID-1","nomeUnidade":"Sede","ufSigla":"RR"}}
            """;

        await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBody)]), RespondingPncpClient(compraJson), default);

        var process = await f.Db.Processes.SingleAsync();
        Assert.Equal("Pregão eletrônico PE-0040/2025", process.Title);
        Assert.Equal("Objeto detalhado do PNCP", process.Object);
        Assert.Equal("Defensoria Pública do Estado de Roraima", process.OrgaoNome);
        Assert.Equal("RR", process.PncpUf);
        Assert.Equal("UNID-1", process.PncpUnidadeCodigo);
        Assert.Equal("Pregão eletrônico", process.PncpModalidadeNome);
        Assert.NotNull(process.PncpConsultadoEm);
        Assert.NotNull(process.PncpUrl);
    }

    /// <summary>Processo descoberto antes do enriquecimento existir (ou numa tentativa em
    /// que o PNCP estava fora do ar) fica sem Título — uma nova captura da mesma listagem
    /// completa esse dado em vez de deixar o processo permanentemente incompleto.</summary>
    [Fact]
    public async Task ExistingAgenteProcessWithoutTitle_IsBackfilledOnRediscovery()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        f.Db.Processes.Add(new Process
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId, ComprasGovId = "92679005900072025",
            PncpId = "07161699000110-1-000040/2025", Origin = ProcessOrigin.Agente, Title = null,
        });
        await f.Db.SaveChangesAsync();
        const string compraJson = """
            {"numeroControlePNCP":"07161699000110-1-000040/2025","objetoCompra":"Objeto",
            "numeroCompra":"PE-0040","anoCompra":2025,"sequencialCompra":40,"modalidadeNome":"Pregão eletrônico",
            "orgaoEntidade":{"cnpj":"07161699000110","razaoSocial":"Órgão"},
            "unidadeOrgao":{"codigoUnidade":"U","nomeUnidade":"Sede","ufSigla":"RR"}}
            """;

        await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBody)]), RespondingPncpClient(compraJson), default);

        var process = await f.Db.Processes.SingleAsync();
        Assert.Equal("Pregão eletrônico PE-0040/2025", process.Title);
    }

    /// <summary>Um processo cadastrado manualmente (Origin=Manual) sem Título nunca deve ser
    /// tocado por este fluxo — a autocura é exclusiva de processos que ele mesmo criou.</summary>
    [Fact]
    public async Task ExistingManualProcessWithoutTitle_IsNeverTouched()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        f.Db.Processes.Add(new Process
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId, ComprasGovId = "92679005900072025",
            PncpId = "07161699000110-1-000040/2025", Origin = ProcessOrigin.Manual, Title = null,
        });
        await f.Db.SaveChangesAsync();

        await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBody)]), UnavailablePncpClient(), default);

        Assert.Null((await f.Db.Processes.SingleAsync()).Title);
    }

    /// <summary>Único código de fase confirmado até agora (ver MapFaseExterna) — batido
    /// contra o texto real exibido pelo Compras.gov num processo em produção.</summary>
    [Fact]
    public async Task NewEntry_WithFase4_IsCreatedAsDisputa()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);

        await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBodyComFase("4"))]), UnavailablePncpClient(), default);

        Assert.Equal(MonitoringStatus.Disputa, (await f.Db.Processes.SingleAsync()).MonitoringStatus);
    }

    /// <summary>Código de fase não confirmado nunca deve virar um chute — fica no padrão.</summary>
    [Fact]
    public async Task NewEntry_WithUnmappedFase_KeepsDefaultInteresse()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);

        await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBodyComFase("99"))]), UnavailablePncpClient(), default);

        Assert.Equal(MonitoringStatus.Interesse, (await f.Db.Processes.SingleAsync()).MonitoringStatus);
    }

    [Fact]
    public async Task ExistingAgenteProcessAtDefaultStatus_IsBackfilledOnRediscovery()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        f.Db.Processes.Add(new Process
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId, ComprasGovId = "92679005900072025",
            Origin = ProcessOrigin.Agente, MonitoringStatus = MonitoringStatus.Interesse,
        });
        await f.Db.SaveChangesAsync();

        await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBodyComFase("4"))]), UnavailablePncpClient(), default);

        Assert.Equal(MonitoringStatus.Disputa, (await f.Db.Processes.SingleAsync()).MonitoringStatus);
    }

    /// <summary>Um status que o usuário já mudou manualmente (fora de Interesse) nunca deve
    /// ser sobrescrito pela redescoberta — só o valor padrão é candidato à autocura.</summary>
    [Fact]
    public async Task ExistingAgenteProcessWithUserChangedStatus_IsNeverTouched()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        f.Db.Processes.Add(new Process
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId, ComprasGovId = "92679005900072025",
            Origin = ProcessOrigin.Agente, MonitoringStatus = MonitoringStatus.Encerrado,
        });
        await f.Db.SaveChangesAsync();

        await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBodyComFase("4"))]), UnavailablePncpClient(), default);

        Assert.Equal(MonitoringStatus.Encerrado, (await f.Db.Processes.SingleAsync()).MonitoringStatus);
    }

    [Fact]
    public async Task KnownComprasGovId_IsNotDuplicated()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        f.Db.Processes.Add(new Process { Id = Guid.NewGuid(), CompanyId = f.CompanyId, ComprasGovId = "92679005900072025" });
        await f.Db.SaveChangesAsync();

        var result = await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBody)]), UnavailablePncpClient(), default);
        var ok = Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok<ParticipacoesResponse>>(result);
        var resultado = Assert.Single(ok.Value!.Processos);
        Assert.False(resultado.Novo);
        Assert.Single(await f.Db.Processes.ToListAsync());
    }

    [Fact]
    public async Task PncpIdAlreadyUsedByAnotherProcess_CreatesWithoutPncpLink()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        f.Db.Processes.Add(new Process { Id = Guid.NewGuid(), CompanyId = f.CompanyId, PncpId = "07161699000110-1-000040/2025" });
        await f.Db.SaveChangesAsync();

        await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBody)]), UnavailablePncpClient(), default);

        var novo = await f.Db.Processes.SingleAsync(p => p.ComprasGovId == "92679005900072025");
        Assert.Null(novo.PncpId);
    }

    [Fact]
    public async Task WrongHost_IsRejectedWithoutWrites()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var captura = new ParticipacaoCapturaRequest("https://evil.example.com/comprasnet-fase-externa/v1/compras/participacoes", 200, SampleBody, DateTimeOffset.UtcNow);

        var result = await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([captura]), UnavailablePncpClient(), default);
        Assert.Equal(400, ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode);
        Assert.Empty(await f.Db.Processes.ToListAsync());
    }

    [Fact]
    public async Task MalformedEntry_IsSkippedWithoutThrowing()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var captura = Capture("""[{"compra":{"numeroUasg":926790}}]""");

        var result = await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([captura]), UnavailablePncpClient(), default);
        var ok = Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok<ParticipacoesResponse>>(result);
        Assert.Empty(ok.Value!.Processos);
        Assert.Empty(await f.Db.Processes.ToListAsync());
    }
}
