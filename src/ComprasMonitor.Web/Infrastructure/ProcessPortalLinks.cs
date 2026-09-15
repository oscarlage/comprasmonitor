using ComprasMonitor.Collector.Connectors;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Pages.Shared;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Sempre expõe os dois portais conhecidos hoje (Compras.gov e PNCP) para um processo, cada um
/// com link se o processo já tiver identidade externa naquele portal, ou nulo caso contrário —
/// para o usuário sempre ver os dois, mesmo quando só um está vinculado. Usa as colunas legadas
/// de Process (fonte de verdade nesta fase, ver docs/ARQUITETURA_CONECTORES.md), não
/// Process.Sources, para não depender do backfill/escrita dupla ter rodado.
/// </summary>
public static class ProcessPortalLinks
{
    public static IReadOnlyList<PortalBadgeViewModel> For(Process processo) =>
    [
        new(PortalIds.ComprasGov, processo.ComprasGovId is null ? null
            : ConnectorCatalog.GetForPortal(PortalIds.ComprasGov).GetProcessUrl(processo.ComprasGovId)),
        new(PortalIds.Pncp, processo.PncpId is null ? null
            : processo.PncpUrl ?? ConnectorCatalog.GetForPortal(PortalIds.Pncp).GetProcessUrl(processo.PncpId)),
    ];
}
