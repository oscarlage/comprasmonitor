using System.Net;

namespace ComprasMonitor.Collector.Opportunities;

/// <summary>
/// Proxy só para alguns hosts: portais que recusam conexão vinda do IP do servidor (ex.: a FIEMS
/// nunca abriu conexão a partir da VPS, mas responde de outro IP — reconfirmado em 28/12/2026; a
/// FIEMT, nessa data, não respondeu de nenhum dos dois). Os demais
/// hosts continuam saindo direto. Configuração (env): ConnectorProxy__Url (http://usuario:senha@host:porta,
/// credenciais opcionais) e ConnectorProxy__Hosts (lista separada por vírgula).
/// </summary>
public sealed class HostProxy : IWebProxy
{
    private readonly Uri _proxy;
    private readonly HashSet<string> _hosts;

    public HostProxy(Uri proxy, IEnumerable<string> hosts)
    {
        _proxy = new UriBuilder(proxy) { UserName = "", Password = "" }.Uri;
        _hosts = hosts.Select(h => h.Trim()).Where(h => h.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(proxy.UserInfo))
        {
            var partes = proxy.UserInfo.Split(':', 2);
            Credentials = new NetworkCredential(Uri.UnescapeDataString(partes[0]), partes.Length > 1 ? Uri.UnescapeDataString(partes[1]) : "");
        }
    }

    public ICredentials? Credentials { get; set; }

    public Uri? GetProxy(Uri destination) => IsBypassed(destination) ? null : _proxy;

    public bool IsBypassed(Uri host) => !_hosts.Contains(host.Host);

    /// <summary>Handler do HttpClient dos conectores: com proxy só se Url e Hosts estiverem configurados.</summary>
    public static HttpMessageHandler CreateHandler(string? url, string? hosts)
    {
        // Sem limite próprio de conexão, um portal que descarta os pacotes prendia o ciclo pelos 90 s
        // do HttpClient e o erro não dizia que a conexão nem chegou a abrir.
        var handler = new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) };
        if (!string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(hosts))
        {
            handler.Proxy = new HostProxy(new Uri(url), hosts.Split(','));
            handler.UseProxy = true;
        }
        return handler;
    }
}
