using ComprasMonitor.Collector.Connectors;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class ProcessSourceUpsertTests
{
    private static async Task<(Guid CompanyId, Guid ProcessId)> Seed(TestDbContextFactory factory)
    {
        var companyId = factory.CompanyId;
        var processId = Guid.NewGuid();
        factory.Db.Companies.Add(new Company { Id = companyId, Name = "Teste", Document = "12345678000190" });
        factory.Db.Processes.Add(new Process { Id = processId, CompanyId = companyId, ComprasGovId = "92791905000192026" });
        await factory.Db.SaveChangesAsync();
        return (companyId, processId);
    }

    [Fact]
    public async Task EnsureAsync_CreatesSourceWhenMissing()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (companyId, processId) = await Seed(f);

        await ProcessSourceUpsert.EnsureAsync(
            f.Db, processId, companyId, PortalIds.ComprasGov, ConnectorIds.ComprasGovBrowser,
            "92791905000192026", "https://example.test/compra", DateTimeOffset.UtcNow);
        await f.Db.SaveChangesAsync();

        var source = await f.Db.ProcessSources.SingleAsync();
        Assert.Equal(PortalIds.ComprasGov, source.Portal);
        Assert.Equal(ConnectorIds.ComprasGovBrowser, source.Connector);
        Assert.Equal("92791905000192026", source.ExternalProcessId);
    }

    [Fact]
    public async Task EnsureAsync_CalledTwice_UpdatesInPlaceWithoutDuplicating()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (companyId, processId) = await Seed(f);

        await ProcessSourceUpsert.EnsureAsync(
            f.Db, processId, companyId, PortalIds.ComprasGov, ConnectorIds.ComprasGovBrowser,
            "92791905000192026", null, DateTimeOffset.UtcNow.AddMinutes(-10));
        await f.Db.SaveChangesAsync();

        var novoSync = DateTimeOffset.UtcNow;
        await ProcessSourceUpsert.EnsureAsync(
            f.Db, processId, companyId, PortalIds.ComprasGov, ConnectorIds.ComprasGovBrowser,
            "92791905000192026", "https://example.test/compra", novoSync);
        await f.Db.SaveChangesAsync();

        var source = await f.Db.ProcessSources.SingleAsync();
        Assert.Equal("https://example.test/compra", source.ExternalUrl);
        Assert.Equal(novoSync, source.LastSyncAt);
    }

    [Fact]
    public async Task EnsureAsync_SameProcess_TwoPortais_CreatesTwoSources()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (companyId, processId) = await Seed(f);

        await ProcessSourceUpsert.EnsureAsync(
            f.Db, processId, companyId, PortalIds.ComprasGov, ConnectorIds.ComprasGovBrowser,
            "92791905000192026", null, null);
        await ProcessSourceUpsert.EnsureAsync(
            f.Db, processId, companyId, PortalIds.Pncp, ConnectorIds.PncpApi,
            "12345678000190-1-000001/2026", null, null);
        await f.Db.SaveChangesAsync();

        Assert.Equal(2, await f.Db.ProcessSources.CountAsync());
    }

    [Fact]
    public async Task DuplicateExternalId_AcrossProcesses_ViolatesUniqueIndex()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (companyId, processId) = await Seed(f);
        var outroProcessoId = Guid.NewGuid();
        f.Db.Processes.Add(new Process { Id = outroProcessoId, CompanyId = companyId });
        await f.Db.SaveChangesAsync();

        await ProcessSourceUpsert.EnsureAsync(
            f.Db, processId, companyId, PortalIds.ComprasGov, ConnectorIds.ComprasGovBrowser,
            "92791905000192026", null, null);
        await f.Db.SaveChangesAsync();

        await ProcessSourceUpsert.EnsureAsync(
            f.Db, outroProcessoId, companyId, PortalIds.ComprasGov, ConnectorIds.ComprasGovBrowser,
            "92791905000192026", null, null);
        await Assert.ThrowsAsync<DbUpdateException>(() => f.Db.SaveChangesAsync());
    }
}
