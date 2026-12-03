using ComprasMonitor.Domain.Connectors;

namespace ComprasMonitor.Collector.Connectors;

/// <summary>
/// Conectores do portal Compras.gov.br (cnetmobile). Ambos compartilham a mesma URL pública de
/// abertura do processo — reaproveitada de browser-extension/popup.js (link já usado hoje pelo
/// painel da extensão para o usuário abrir o certame manualmente).
/// </summary>
public sealed class ComprasGovOpenDataConnector : IPortalConnector
{
    public ConnectorInfo Info { get; } = new(
        PortalIds.ComprasGov, ConnectorIds.ComprasGovOpenData, "Compras.gov — API pública (dados abertos)",
        new ConnectorCapabilities(Items: true, Results: true));

    public string GetProcessUrl(string externalProcessId) => ComprasGovUrls.AcompanhamentoCompra(externalProcessId);
}

public sealed class ComprasGovBrowserConnector : IPortalConnector
{
    public ConnectorInfo Info { get; } = new(
        PortalIds.ComprasGov, ConnectorIds.ComprasGovBrowser, "Compras.gov — Browser Connector (captura passiva)",
        new ConnectorCapabilities(ProcessDiscovery: true, Messages: true, Participants: true, Proposals: true, Items: true));

    public string GetProcessUrl(string externalProcessId) => ComprasGovUrls.AcompanhamentoCompra(externalProcessId);
}

public sealed class PncpConnector : IPortalConnector
{
    public ConnectorInfo Info { get; } = new(
        PortalIds.Pncp, ConnectorIds.PncpApi, "PNCP — Portal Nacional de Contratações Públicas",
        new ConnectorCapabilities(ProcessDiscovery: true));

    public string GetProcessUrl(string externalProcessId)
    {
        var (cnpj, ano, sequencial) = PncpClient.Identity(externalProcessId);
        return $"https://pncp.gov.br/app/editais/{cnpj}/{ano}/{sequencial}";
    }
}

internal static class ComprasGovUrls
{
    public static string AcompanhamentoCompra(string comprasGovId) =>
        $"https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-web/public/compras/acompanhamento-compra?compra={Uri.EscapeDataString(comprasGovId)}";
}

/// <summary>
/// Catálogo estático dos conectores conhecidos — sem estado nem configuração por tenant, por
/// isso não precisa de DI. Ver docs/ARQUITETURA_CONECTORES.md para o que ainda falta (discovery,
/// sync, login assistido) antes de este catálogo crescer para algo mais dinâmico.
/// </summary>
public static class ConnectorCatalog
{
    public static IReadOnlyList<IPortalConnector> All { get; } =
    [
        new ComprasGovOpenDataConnector(),
        new ComprasGovBrowserConnector(),
        new PncpConnector(),
    ];

    public static IPortalConnector? Get(string connectorId) =>
        All.FirstOrDefault(c => c.Info.ConnectorId == connectorId);

    /// <summary>Conector "canônico" usado para montar o link externo de um portal — quando um
    /// portal tem mais de um conector (comprasgov), usa o Browser Connector, que é o que hoje
    /// mantém os dados vivos.</summary>
    public static IPortalConnector GetForPortal(string portal) =>
        All.FirstOrDefault(c => c.Info.Portal == portal && c.Info.ConnectorId == ConnectorIds.ComprasGovBrowser)
        ?? All.First(c => c.Info.Portal == portal);
}
