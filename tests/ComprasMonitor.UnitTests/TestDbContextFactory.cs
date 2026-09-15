using ComprasMonitor.Collector;
using ComprasMonitor.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

/// <summary>
/// SQLite em memória para os testes de ComprasGovIngestion — as RLS policies das
/// migrações são SQL específico de Postgres e não se aplicam aqui; os testes verificam
/// forma/contagem das linhas contra um contexto já escopado por
/// <see cref="FixedCurrentCompanyAccessor"/>, mesmo padrão usado pelo coletor.
/// </summary>
public sealed class TestDbContextFactory : IDisposable
{
    private readonly SqliteConnection _connection;

    public Guid CompanyId { get; }
    public ComprasMonitorDbContext Db { get; }

    public TestDbContextFactory(Guid companyId)
    {
        CompanyId = companyId;
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<ComprasMonitorDbContext>()
            .UseSqlite(_connection)
            .Options;

        Db = new ComprasMonitorDbContext(options, new FixedCurrentCompanyAccessor(companyId));
        Db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        Db.Dispose();
        _connection.Dispose();
    }
}
