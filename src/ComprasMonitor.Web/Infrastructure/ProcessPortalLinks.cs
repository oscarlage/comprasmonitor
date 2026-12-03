using System.ComponentModel.DataAnnotations;
using ComprasMonitor.Collector.Connectors;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Pages.Shared;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Badges de portal de um processo — mesma regra na lista, no detalhe e na agenda.
/// Compras.gov e PNCP vêm das colunas legadas de Process (fonte de verdade nesta fase, ver
/// docs/ARQUITETURA_CONECTORES.md), não de Process.Sources, para não depender do backfill/escrita
/// dupla ter rodado; aparecem sempre (com ou sem link) para processos desses portais. Os demais
/// portais (FIEB, FIEMG, ...) vêm de Process.Sources — a query precisa incluir Sources. Processo
/// só de outro portal mostra só esse portal, sem os badges apagados de Compras.gov/PNCP.
/// </summary>
public static class ProcessPortalLinks
{
    public static IReadOnlyList<PortalBadgeViewModel> For(Process processo)
    {
        var outros = processo.Sources
            .Where(f => f.Portal is not PortalIds.ComprasGov and not PortalIds.Pncp)
            .DistinctBy(f => f.Portal)
            .Select(f => new PortalBadgeViewModel(f.Portal, f.ExternalUrl))
            .ToList();
        if (outros.Count > 0 && processo.ComprasGovId is null && processo.PncpId is null) return outros;

        return
        [
            new(PortalIds.ComprasGov, processo.ComprasGovId is null ? null
                : ConnectorCatalog.GetForPortal(PortalIds.ComprasGov).GetProcessUrl(processo.ComprasGovId)),
            new(PortalIds.Pncp, processo.PncpId is null ? null : PncpUrl(processo)),
            .. outros,
        ];
    }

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
