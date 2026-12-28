using ComprasMonitor.Collector.Opportunities.CelicRs;
using ComprasMonitor.Collector.Opportunities.Fieb;
using ComprasMonitor.Collector.Opportunities.Fieac;
using ComprasMonitor.Collector.Opportunities.Fieg;
using ComprasMonitor.Collector.Opportunities.Paradigma;
using ComprasMonitor.Collector.Opportunities.Pncp;
using ComprasMonitor.Collector.Opportunities.PortalLicitacoes;
using ComprasMonitor.Collector.Opportunities.TransparenciaWeb;
using ComprasMonitor.Domain.Connectors;

namespace ComprasMonitor.Collector.Opportunities;

/// <summary>
/// Lista única dos conectores de oportunidades — usada pelo agendador, pelo painel /Conectores e
/// pelos filtros/seletores de conector e portal. Conector novo entra aqui e em nenhum outro lugar.
/// Os conectores guardam estado só de um ciclo (ex.: módulo Paradigma entre descoberta e
/// detalhe), por isso são criados a cada uso, nunca singletons.
/// </summary>
public static class OpportunityConnectorRegistry
{
    public const string HttpClientName = "opportunity-connectors";

    public static void ConfigureHttpClient(HttpClient http)
    {
        http.Timeout = TimeSpan.FromSeconds(90);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; ComprasMonitor/1.0)");
    }

    public static IReadOnlyList<IOpportunityConnector> Create(HttpClient http) =>
    [
        new ParadigmaMuralConnector(http, ParadigmaPortal.Fiemg),
        new FiebProcessosConnector(http),
        new FiebCotacoesConnector(http),
        new ParadigmaMuralConnector(http, ParadigmaPortal.Fieb),
        new ParadigmaMuralConnector(http, ParadigmaPortal.Fiemt),
        new ParadigmaMuralConnector(http, ParadigmaPortal.Fiec),
        new ParadigmaMuralConnector(http, ParadigmaPortal.Findes),
        new ParadigmaMuralConnector(http, ParadigmaPortal.Firjan),
        new FiegConnector(http, FiegListing.Licitacoes),
        new FiegConnector(http, FiegListing.Cotacoes),
        new ParadigmaMuralConnector(http, ParadigmaPortal.Fiesc),
        new ParadigmaMuralConnector(http, ParadigmaPortal.Fiergs),
        new ParadigmaMuralConnector(http, ParadigmaPortal.Fiems),
        new PortalLicitacoesConnector(http, PortalLicitacoesSite.Fiepi),
        new PortalLicitacoesConnector(http, PortalLicitacoesSite.Fieam),
        new PortalLicitacoesConnector(http, PortalLicitacoesSite.Fiero),
        new TransparenciaWebConnector(http, TransparenciaWebSite.Fiern),
        new TransparenciaWebConnector(http, TransparenciaWebSite.SenaiSp),
        new TransparenciaWebConnector(http, TransparenciaWebSite.SesiSp),
        new TransparenciaWebConnector(http, TransparenciaWebSite.Fiemt),
        new TransparenciaWebConnector(http, TransparenciaWebSite.Fiergs),
        new FieacConnector(http),
        new CelicRsConnector(http),
        // Por último: a varredura nacional é a mais demorada e não deve atrasar os murais.
        new PncpConnector(http),
    ];

    /// <summary>Metadados dos conectores, para telas que só precisam de id/nome/portal. O
    /// HttpClient passado nunca é usado — Info não faz requisição.</summary>
    public static IReadOnlyList<ConnectorInfo> Infos { get; } = CreateInfos();

    /// <summary>Portais distintos, na ordem do registro, com um nome curto para filtros.</summary>
    public static IReadOnlyList<(string Portal, string Label)> Portals { get; } =
        Infos.DistinctBy(i => i.Portal).Select(i => (i.Portal, i.DisplayName.Split(" - ")[0])).ToList();

    private static IReadOnlyList<ConnectorInfo> CreateInfos()
    {
        using var unused = new HttpClient();
        return Create(unused).Select(c => c.Info).ToList();
    }
}
