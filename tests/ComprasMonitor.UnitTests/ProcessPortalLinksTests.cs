using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;

namespace ComprasMonitor.UnitTests;

public class ProcessPortalLinksTests
{
    /// <summary>
    /// Regressão: um PncpId mal formatado (ex.: gravado por engano em formato compacto, como
    /// aconteceu antes de ParticipacoesEndpoint converter via PncpClient.FromChaveCompraPncp)
    /// não pode derrubar a tela inteira de /Processos — degrada para badge sem link.
    /// </summary>
    [Fact]
    public void MalformedPncpId_DoesNotThrow_DegradesToNoLink()
    {
        var processo = new Process { Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), PncpId = "0716169900011010000402025" };

        var badges = ProcessPortalLinks.For(processo);

        var pncp = Assert.Single(badges, b => b.Portal == PortalIds.Pncp);
        Assert.Null(pncp.Url);
    }

    [Fact]
    public void WellFormedPncpId_ProducesLink()
    {
        var processo = new Process { Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), PncpId = "07161699000110-1-000040/2025" };

        var badges = ProcessPortalLinks.For(processo);

        var pncp = Assert.Single(badges, b => b.Portal == PortalIds.Pncp);
        Assert.NotNull(pncp.Url);
    }
}
