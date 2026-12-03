using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector.Connectors;

/// <summary>
/// Mantém ProcessSource em escrita dupla com os campos legados de Process (ComprasGovId,
/// PncpId, ...) enquanto ambos coexistirem — ver docs/ARQUITETURA_CONECTORES.md. Idempotente
/// por (ProcessId, Portal): chamar de novo com os mesmos dados não duplica linha.
/// </summary>
public static class ProcessSourceUpsert
{
    public static async Task EnsureAsync(
        ComprasMonitorDbContext db, Guid processId, Guid companyId, string portal, string connector,
        string externalProcessId, string? externalUrl, DateTimeOffset? lastSyncAt, CancellationToken cancellationToken = default)
    {
        var source = await db.ProcessSources
            .FirstOrDefaultAsync(s => s.ProcessId == processId && s.Portal == portal, cancellationToken);

        if (source is null)
        {
            db.ProcessSources.Add(new ProcessSource
            {
                Id = Guid.NewGuid(),
                ProcessId = processId,
                CompanyId = companyId,
                Portal = portal,
                Connector = connector,
                ExternalProcessId = externalProcessId,
                ExternalUrl = externalUrl,
                LastSyncAt = lastSyncAt,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            return;
        }

        source.Connector = connector;
        source.ExternalProcessId = externalProcessId;
        source.ExternalUrl = externalUrl ?? source.ExternalUrl;
        source.LastSyncAt = lastSyncAt ?? source.LastSyncAt;
    }
}
