using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace ComprasMonitor.Collector.Extracao;

public sealed class DownloadException(string message, bool transitoria) : Exception(message)
{
    /// <summary>Timeout, 429, 5xx, falha de rede — vale tentar de novo mais tarde.</summary>
    public bool Transitoria { get; } = transitoria;
}

public sealed record ArquivoBaixado(string Caminho, long Bytes, string? NomeServidor);

/// <summary>
/// Download de documentos de fontes externas com as proteções de SSRF exigidas: só HTTPS com
/// certificado válido (validação padrão do .NET, nunca desligada), redirecionamentos seguidos à
/// mão (máx. 5, cada destino revalidado), resolução DNS filtrada no ConnectCallback — o IP
/// efetivamente conectado é o validado, o que fecha DNS rebinding — e corte por tamanho durante a
/// cópia (Content-Length pode mentir). Sem proxy: <c>HostProxy</c> existe para portais que bloqueiam o
/// IP do servidor, não para download de anexos.
/// </summary>
public sealed class DownloadSeguro(HttpClient http, long tamanhoMaximo)
{
    public const string HttpClientName = "extracao-documentos";
    private const int MaxRedirecionamentos = 5;

    public static SocketsHttpHandler CriarHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(15),
        ConnectCallback = ConectarFiltradoAsync
    };

    public async Task<ArquivoBaixado> BaixarAsync(string url, string destino, CancellationToken ct)
    {
        var atual = ValidarUrl(url);
        for (var salto = 0; ; salto++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, atual);
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (HttpRequestException ex) when (ex.InnerException is EnderecoBloqueadoException)
            {
                throw new DownloadException("Destino bloqueado: endereço de rede interna.", transitoria: false);
            }
            catch (HttpRequestException ex)
            {
                throw new DownloadException($"Falha de rede: {ex.Message}", transitoria: true);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new DownloadException("Tempo de download esgotado.", transitoria: true);
            }

            using (response)
            {
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    if (salto >= MaxRedirecionamentos || response.Headers.Location is null)
                        throw new DownloadException("Redirecionamentos em excesso ou sem destino.", transitoria: false);
                    atual = ValidarUrl(new Uri(atual, response.Headers.Location).ToString());
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    var status = (int)response.StatusCode;
                    throw new DownloadException($"HTTP {status} ao baixar o documento.", transitoria: status == 429 || status >= 500);
                }
                if (response.Content.Headers.ContentLength > tamanhoMaximo)
                    throw new DownloadException($"Documento maior que o limite ({tamanhoMaximo / 1024 / 1024} MB).", transitoria: false);

                long total = 0;
                try
                {
                    await using var origem = await response.Content.ReadAsStreamAsync(ct);
                    await using var arquivo = new FileStream(destino, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    var buffer = new byte[81920];
                    int lidos;
                    while ((lidos = await origem.ReadAsync(buffer, ct)) > 0)
                    {
                        total += lidos;
                        if (total > tamanhoMaximo)
                            throw new DownloadException($"Documento maior que o limite ({tamanhoMaximo / 1024 / 1024} MB).", transitoria: false);
                        await arquivo.WriteAsync(buffer.AsMemory(0, lidos), ct);
                    }
                }
                catch (IOException ex)
                {
                    throw new DownloadException($"Conexão interrompida: {ex.Message}", transitoria: true);
                }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new DownloadException("Tempo de download esgotado.", transitoria: true);
                }
                return new ArquivoBaixado(destino, total, NomeArquivo(response.Content.Headers.ContentDisposition));
            }
        }
    }

    public static Uri ValidarUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new DownloadException("URL inválida.", transitoria: false);
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw new DownloadException("Só HTTPS é aceito para download de documentos.", transitoria: false);
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new DownloadException("URL com credenciais não é aceita.", transitoria: false);
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            && IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var ip) && !EnderecoPermitido(ip))
            throw new DownloadException("Destino bloqueado: endereço de rede interna.", transitoria: false);
        if (uri.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || uri.IdnHost.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) || uri.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            throw new DownloadException("Destino bloqueado: endereço de rede interna.", transitoria: false);
        return uri;
    }

    /// <summary>Só endereços públicos roteáveis: nega loopback, privados (RFC 1918), CGNAT,
    /// link-local (inclui 169.254.169.254, metadados de nuvem), multicast, reservados e os
    /// equivalentes IPv6 (inclui IPv4 mapeado em IPv6).</summary>
    public static bool EnderecoPermitido(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224
                || b[0] == 169 && b[1] == 254
                || b[0] == 172 && b[1] >= 16 && b[1] <= 31
                || b[0] == 192 && b[1] == 168
                || b[0] == 192 && b[1] == 0 && b[2] is 0 or 2
                || b[0] == 100 && b[1] >= 64 && b[1] <= 127
                || b[0] == 198 && b[1] is 18 or 19
                || b[0] == 198 && b[1] == 51 && b[2] == 100
                || b[0] == 203 && b[1] == 0 && b[2] == 113);
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return !(ip.Equals(IPAddress.IPv6None) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast
                || (b[0] & 0xFE) == 0xFC          // fc00::/7 unique local
                || b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8); // documentação
        }
        return false;
    }

    private static async ValueTask<Stream> ConectarFiltradoAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var enderecos = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        var permitidos = enderecos.Where(EnderecoPermitido).ToList();
        if (permitidos.Count == 0 || permitidos.Count != enderecos.Length)
            throw new EnderecoBloqueadoException();

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(permitidos.ToArray(), context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static string? NomeArquivo(ContentDispositionHeaderValue? cd)
    {
        var nome = (cd?.FileNameStar ?? cd?.FileName)?.Trim('"');
        return string.IsNullOrWhiteSpace(nome) ? null : Path.GetFileName(nome);
    }

    private sealed class EnderecoBloqueadoException() : IOException("Endereço de rede interna bloqueado.");
}
