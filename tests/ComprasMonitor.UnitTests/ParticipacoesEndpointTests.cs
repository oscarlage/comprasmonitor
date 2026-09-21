using ComprasMonitor.Collector.Connectors;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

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

    [Fact]
    public async Task NewEntry_CreatesProcess_WithAgenteOriginAndPncpLink()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);

        var result = await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBody)]), default);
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

    [Fact]
    public async Task KnownComprasGovId_IsNotDuplicated()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        f.Db.Processes.Add(new Process { Id = Guid.NewGuid(), CompanyId = f.CompanyId, ComprasGovId = "92679005900072025" });
        await f.Db.SaveChangesAsync();

        var result = await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBody)]), default);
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

        await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([Capture(SampleBody)]), default);

        var novo = await f.Db.Processes.SingleAsync(p => p.ComprasGovId == "92679005900072025");
        Assert.Null(novo.PncpId);
    }

    [Fact]
    public async Task WrongHost_IsRejectedWithoutWrites()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var captura = new ParticipacaoCapturaRequest("https://evil.example.com/comprasnet-fase-externa/v1/compras/participacoes", 200, SampleBody, DateTimeOffset.UtcNow);

        var result = await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([captura]), default);
        Assert.Equal(400, ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode);
        Assert.Empty(await f.Db.Processes.ToListAsync());
    }

    [Fact]
    public async Task MalformedEntry_IsSkippedWithoutThrowing()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var captura = Capture("""[{"compra":{"numeroUasg":926790}}]""");

        var result = await ParticipacoesEndpoint.HandleAsync(f.Db, f.CompanyId, new([captura]), default);
        var ok = Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Ok<ParticipacoesResponse>>(result);
        Assert.Empty(ok.Value!.Processos);
        Assert.Empty(await f.Db.Processes.ToListAsync());
    }
}
