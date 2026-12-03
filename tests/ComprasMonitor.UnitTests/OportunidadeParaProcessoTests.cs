using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class OportunidadeParaProcessoTests
{
    [Fact]
    public async Task AdicionarAsync_CriaProcessoComVinculoAoPortal_EhIdempotente()
    {
        var company = Guid.NewGuid();
        using var factory = new TestDbContextFactory(company);
        var db = factory.Db;
        db.Companies.Add(new Company { Id = company, Name = "Teste", Document = "12345678000190" });
        var opp = new Opportunity
        {
            Id = Guid.NewGuid(), Portal = "fiemg", Connector = "fiemg.processos", ExternalId = "PE-123/2026",
            ProcessNumber = "123/2026", Modality = "Pregão", Object = "Aquisição de access points",
            BuyerEntity = "SESI", BuyerUnit = "Unidade BH", Status = "Aberto",
            DetailUrl = "https://exemplo/processo/123", PublishedAt = new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero),
            SessionAt = new DateTimeOffset(2026, 10, 5, 13, 0, 0, TimeSpan.Zero),
        };
        db.Opportunities.Add(opp);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var primeiro = await OportunidadeParaProcesso.AdicionarAsync(db, company, opp.Id);
        var segundo = await OportunidadeParaProcesso.AdicionarAsync(db, company, opp.Id);

        Assert.True(primeiro!.Value.Novo);
        Assert.False(segundo!.Value.Novo);
        Assert.Equal(primeiro.Value.ProcessId, segundo.Value.ProcessId);

        var processo = await db.Processes.Include(p => p.Sources).SingleAsync();
        Assert.Equal(ProcessOrigin.Conector, processo.Origin);
        Assert.Null(processo.ComprasGovId);
        Assert.Equal(2026, processo.Ano);
        Assert.Equal("Pregão 123/2026", processo.Title);
        Assert.Equal("SESI · Unidade BH", processo.OrgaoNome);
        Assert.Equal("05/10/2026 10:00", processo.DataPrevistaAberturaSessaoTexto); // Brasília
        var fonte = Assert.Single(processo.Sources);
        Assert.Equal("fiemg", fonte.Portal);
        Assert.Equal("PE-123/2026", fonte.ExternalProcessId);
        Assert.Equal("https://exemplo/processo/123", fonte.ExternalUrl);
    }

    [Fact]
    public async Task AdicionarAsync_OportunidadeInexistente_RetornaNulo()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        Assert.Null(await OportunidadeParaProcesso.AdicionarAsync(factory.Db, factory.CompanyId, Guid.NewGuid()));
    }
}
