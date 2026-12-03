using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class ConnectorStatusTests
{
    private static async Task<(Guid CompanyId, Guid UserId)> SeedCompany(TestDbContextFactory factory)
    {
        var userId = Guid.NewGuid();
        factory.Db.Companies.Add(new Company { Id = factory.CompanyId, Name = "Teste", Document = "12345678000190" });
        factory.Db.Users.Add(new User { Id = userId, CompanyId = factory.CompanyId, Name = "Teste", Email = $"{userId}@teste.com", PasswordHash = "x" });
        await factory.Db.SaveChangesAsync();
        return (factory.CompanyId, userId);
    }

    [Fact]
    public async Task NoApiKey_IsOfflineAndNeverCommunicated()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await SeedCompany(f);

        var status = await ConnectorStatus.ForCompanyAsync(f.Db);

        Assert.False(status.BrowserConnectorOnline);
        Assert.Null(status.UltimaComunicacao);
        Assert.Equal(0, status.ChavesAtivas);
    }

    [Fact]
    public async Task RecentActiveKey_IsOnline()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (companyId, userId) = await SeedCompany(f);
        f.Db.ApiKeys.Add(new ApiKey
        {
            Id = Guid.NewGuid(), CompanyId = companyId, CreatedByUserId = userId, Name = "Extensão", Prefix = "cme_abc123456789", KeyHash = "hash",
            CreatedAt = DateTimeOffset.UtcNow.AddDays(-1), LastUsedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
        });
        await f.Db.SaveChangesAsync();

        var status = await ConnectorStatus.ForCompanyAsync(f.Db);

        Assert.True(status.BrowserConnectorOnline);
        Assert.Equal(1, status.ChavesAtivas);
    }

    [Fact]
    public async Task StaleActiveKey_IsOffline()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (companyId, userId) = await SeedCompany(f);
        f.Db.ApiKeys.Add(new ApiKey
        {
            Id = Guid.NewGuid(), CompanyId = companyId, CreatedByUserId = userId, Name = "Extensão", Prefix = "cme_abc123456789", KeyHash = "hash",
            CreatedAt = DateTimeOffset.UtcNow.AddDays(-10), LastUsedAt = DateTimeOffset.UtcNow.AddHours(-2),
        });
        await f.Db.SaveChangesAsync();

        var status = await ConnectorStatus.ForCompanyAsync(f.Db);

        Assert.False(status.BrowserConnectorOnline);
        Assert.NotNull(status.UltimaComunicacao);
    }

    [Fact]
    public async Task RevokedKey_DoesNotCount()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (companyId, userId) = await SeedCompany(f);
        f.Db.ApiKeys.Add(new ApiKey
        {
            Id = Guid.NewGuid(), CompanyId = companyId, CreatedByUserId = userId, Name = "Extensão antiga", Prefix = "cme_abc123456789", KeyHash = "hash",
            CreatedAt = DateTimeOffset.UtcNow.AddDays(-10), LastUsedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            RevokedAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        await f.Db.SaveChangesAsync();

        var status = await ConnectorStatus.ForCompanyAsync(f.Db);

        Assert.False(status.BrowserConnectorOnline);
        Assert.Null(status.UltimaComunicacao);
        Assert.Equal(0, status.ChavesAtivas);
    }

    [Fact]
    public async Task UltimaSincronizacao_ReflectsMostRecentProcessSync()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (companyId, _) = await SeedCompany(f);
        var maisRecente = DateTimeOffset.UtcNow.AddMinutes(-10);
        f.Db.Processes.AddRange(
            new Process { Id = Guid.NewGuid(), CompanyId = companyId, ComprasGovId = "1", LastSyncAt = DateTimeOffset.UtcNow.AddDays(-2) },
            new Process { Id = Guid.NewGuid(), CompanyId = companyId, ComprasGovId = "2", LastSyncAt = maisRecente });
        await f.Db.SaveChangesAsync();

        var status = await ConnectorStatus.ForCompanyAsync(f.Db);

        Assert.Equal(maisRecente, status.UltimaSincronizacaoComSucesso);
    }
}
