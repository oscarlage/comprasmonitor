using System.ComponentModel.DataAnnotations;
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
        new(PortalIds.Pncp, processo.PncpId is null ? null : PncpUrl(processo)),
    ];

    // Nunca deve derrubar a tela inteira por causa de um PncpId mal formatado num único
    // processo (ex.: dado de origem externa que mudou de formato) — degrada para "sem link"
    // nesse caso, em vez de propagar a exceção pro Razor.
    private static string? PncpUrl(Process processo)
    {
        if (processo.PncpUrl is not null) return processo.PncpUrl;
        try { return ConnectorCatalog.GetForPortal(PortalIds.Pncp).GetProcessUrl(processo.PncpId!); }
        catch (ValidationException) { return null; }
    }
}
