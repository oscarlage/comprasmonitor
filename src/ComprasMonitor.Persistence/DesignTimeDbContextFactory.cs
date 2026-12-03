using ComprasMonitor.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ComprasMonitor.Persistence;

/// <summary>Usado só por `dotnet ef migrations add` — nunca em runtime.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ComprasMonitorDbContext>
{
    public ComprasMonitorDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<ComprasMonitorDbContext>();
        optionsBuilder.UseNpgsql(
            "Host=localhost;Port=5432;Database=comprasmonitor;Username=comprasmonitor;Password=design-time-only");

        return new ComprasMonitorDbContext(optionsBuilder.Options, new NullCurrentCompanyAccessor());
    }

    private sealed class NullCurrentCompanyAccessor : ICurrentCompanyAccessor
    {
        public Guid CompanyId => Guid.Empty;
    }
}
