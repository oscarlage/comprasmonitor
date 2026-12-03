using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector;

public static class ComprasMonitorDbContextFactory
{
    public static ComprasMonitorDbContext Create(string connectionString, Guid companyId)
    {
        var options = new DbContextOptionsBuilder<ComprasMonitorDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new ComprasMonitorDbContext(options, new FixedCurrentCompanyAccessor(companyId));
    }
}
