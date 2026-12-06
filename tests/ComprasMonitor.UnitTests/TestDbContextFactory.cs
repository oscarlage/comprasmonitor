using ComprasMonitor.Collector;
using ComprasMonitor.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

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

    /// <param name="interceptors">Para simular falha de banco em testes de isolamento de falha (ex.: SaveChanges que lança).</param>
    public TestDbContextFactory(Guid companyId, Action<string>? logTo = null, params IInterceptor[] interceptors)
    {
        CompanyId = companyId;
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var builder = new DbContextOptionsBuilder<ComprasMonitorDbContext>().UseSqlite(_connection)
            .ReplaceService<IModelCustomizer, SqliteDateTimeOffsetCustomizer>();
        if (logTo is not null)
            builder = builder.LogTo(logTo, Microsoft.Extensions.Logging.LogLevel.Information).EnableSensitiveDataLogging();
        if (interceptors.Length > 0)
            builder = builder.AddInterceptors(interceptors);
        _options = builder.Options;

        Db = new ComprasMonitorDbContext(_options, new FixedCurrentCompanyAccessor(companyId));
        Db.Database.EnsureCreated();
    }

    private readonly DbContextOptions<ComprasMonitorDbContext> _options;

    /// <summary>Outro contexto no mesmo banco — para código que abre um contexto por empresa.</summary>
    public ComprasMonitorDbContext NovoContexto(Guid? companyId = null) =>
        new(_options, new FixedCurrentCompanyAccessor(companyId ?? CompanyId));

    public void Dispose()
    {
        Db.Dispose();
        _connection.Dispose();
    }

    /// <summary>
    /// O SQLite não compara nem ordena DateTimeOffset no SQL (o Postgres sim). A fila da extração
    /// filtra por "próxima tentativa ≤ agora" no banco; guardar os ticks UTC preserva ordem e
    /// precisão sem mudar o modelo de produção (que já grava tudo em UTC — ver AGENTS.md).
    /// </summary>
    private sealed class SqliteDateTimeOffsetCustomizer(ModelCustomizerDependencies dependencies) : ModelCustomizer(dependencies)
    {
        private static readonly ValueConverter<DateTimeOffset, long> Ticks =
            new(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
        private static readonly ValueConverter<DateTimeOffset?, long?> TicksOpcional =
            new(v => v.HasValue ? v.Value.UtcTicks : null, v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);

        public override void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            base.Customize(modelBuilder, context);
            foreach (var propriedade in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetProperties())
                         .Where(p => p.ClrType == typeof(DateTimeOffset) || p.ClrType == typeof(DateTimeOffset?)))
                propriedade.SetValueConverter(propriedade.ClrType == typeof(DateTimeOffset) ? Ticks : TicksOpcional);
        }
    }
}
