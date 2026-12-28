using System.Net;

namespace ComprasMonitor.Collector.Opportunities;

/// <summary>
/// Repete requisições dos conectores que falham de forma passageira. Motivo (diagnóstico de
/// 28/12/2026, 30 dias de ConnectorRunLogs): www.fieg.com.br responde por dois IPs e um deles
/// derruba a conexão, o que perdia 1 em cada 5 ciclos da FIEG; FIEB, FIESC e FINDES devolvem 503
/// esporádicos. Todas as chamadas dos conectores são consultas, inclusive os POST, então repetir
/// não altera nada no portal.
///
/// Não repete 403 nem 429: insistir contra recusa não é o papel daqui. O desafio anti-robô do
/// Cloudflare vira erro explícito, porque não há o que tentar (ver "Não contornar anti-bot").
/// </summary>
public sealed class RetentativaHandler(params TimeSpan[] esperas) : DelegatingHandler
{
    /// <summary>Já têm retentativa própria, com esperas ajustadas ao limite de cada portal.</summary>
    private static readonly HashSet<string> HostsComPoliticaPropria =
        new(StringComparer.OrdinalIgnoreCase) { "pncp.gov.br", "www.compras.rs.gov.br" };

    public RetentativaHandler() : this(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)) { }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var tentativas = HostsComPoliticaPropria.Contains(request.RequestUri?.Host ?? "") ? 0 : esperas.Length;
        for (var tentativa = 0; ; tentativa++)
        {
            try
            {
                var response = await base.SendAsync(request, cancellationToken);
                if (response.Headers.TryGetValues("cf-mitigated", out var valores) && valores.Contains("challenge"))
                {
                    response.Dispose();
                    throw new DesafioAntiRoboException(request.RequestUri!.Host);
                }
                if (tentativa >= tentativas || response.StatusCode is not
                        (HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
                    return response;
                response.Dispose();
            }
            // OperationCanceledException sem o token cancelado = ConnectTimeout (ver HostProxy.CreateHandler).
            catch (Exception ex) when (tentativa < tentativas && !cancellationToken.IsCancellationRequested
                && ex is (HttpRequestException and not DesafioAntiRoboException) or OperationCanceledException)
            {
            }
            await Task.Delay(esperas[tentativa], cancellationToken);
        }
    }
}

public sealed class DesafioAntiRoboException(string host) : HttpRequestException(
    $"{host} exige o desafio anti-robô do Cloudflare; não há coleta automática possível. Desative o conector.",
    null, HttpStatusCode.Forbidden);
