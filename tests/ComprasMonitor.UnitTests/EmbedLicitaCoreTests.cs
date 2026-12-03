using ComprasMonitor.Web.Infrastructure;

namespace ComprasMonitor.UnitTests;

public class EmbedLicitaCoreTests
{
    [Fact]
    public void Politica_SoAceitaOrigensHttpsSemCaminho()
    {
        var p = EmbedLicitaCore.Politica(["https://LicitaCore.3ipcloud.com.br", "http://inseguro.com.br", "https://x.com.br/caminho", "lixo", "https://licitacore.3ipcloud.com.br/"]);
        Assert.Equal("frame-ancestors 'self' https://licitacore.3ipcloud.com.br", p);
    }

    [Fact]
    public void Politica_SemOrigens_SoOProprioSite() => Assert.Equal("frame-ancestors 'self'", EmbedLicitaCore.Politica(null));
}
