namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// De onde veio a captura: o coletor automatizado (Playwright, pausado — ver
/// COMPRASGOV_API_MAPEADA.md) ou a extensão de navegador (observação passiva no
/// navegador comum do usuário).
/// </summary>
public enum ApiRequestSource
{
    Collector,
    Extensao,
}

/// <summary>
/// Registro bruto de cada chamada feita ao Compras.gov.br. Nunca contém o token
/// `captcha`, cookies, headers de autorização ou credenciais.
/// </summary>
public sealed class ApiRequest
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    public ApiRequestSource Source { get; set; } = ApiRequestSource.Collector;

    public required string Service { get; set; }
    public required string Endpoint { get; set; }
    public required string HttpMethod { get; set; }

    /// <summary>Parâmetros da requisição, sem o token captcha.</summary>
    public string? RequestParametersJson { get; set; }

    public int HttpStatus { get; set; }
    public string? ResponseHeadersJson { get; set; }
    public required string ResponseBody { get; set; }
    public required string ResponseHash { get; set; }

    /// <summary>Canário de drift do front-end (ex.: "6.4.0").</summary>
    public string? XVersionNumber { get; set; }

    public DateTimeOffset RequestedAt { get; set; }
    public int ResponseTimeMs { get; set; }
    public required string ParserVersion { get; set; }
}
