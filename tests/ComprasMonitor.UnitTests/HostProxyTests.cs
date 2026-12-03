using System.Net;
using ComprasMonitor.Collector.Opportunities;

namespace ComprasMonitor.UnitTests;

public class HostProxyTests
{
    [Fact]
    public void SoHostsListadosPassamPeloProxy()
    {
        var proxy = new HostProxy(new Uri("http://user:p%40ss@proxy.local:3128"), ["compras.fiems.com.br", " compras.sfiemt.ind.br "]);

        Assert.Equal(new Uri("http://proxy.local:3128"), proxy.GetProxy(new Uri("https://COMPRAS.FIEMS.com.br/portal")));
        Assert.Equal(new Uri("http://proxy.local:3128"), proxy.GetProxy(new Uri("https://compras.sfiemt.ind.br/x")));
        Assert.Null(proxy.GetProxy(new Uri("https://compras.fiemg.com.br/portal")));
        var cred = proxy.Credentials!.GetCredential(new Uri("http://proxy.local:3128"), "Basic")!;
        Assert.Equal(("user", "p@ss"), (cred.UserName, cred.Password));
    }

    [Fact]
    public void SemConfiguracao_NaoUsaProxy()
    {
        var handler = (SocketsHttpHandler)HostProxy.CreateHandler(null, "compras.fiems.com.br");
        Assert.Null(handler.Proxy);
    }
}
