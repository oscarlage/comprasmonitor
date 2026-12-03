namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Captura bruta de mapeamento — alimentada pelo "modo diagnóstico" da extensão de
/// navegador (opt-in, desligado por padrão) quando o usuário navega numa área do
/// Compras.gov ainda não mapeada em <see cref="ApiRequest"/> (ex.: a listagem de processos
/// vinculados à empresa via login gov.br — ver docs/descoberta-processos-empresa.md).
///
/// Diferente de <see cref="ApiRequest"/>, não exige um <see cref="Process"/> já cadastrado:
/// o objetivo desta tabela é justamente descobrir identificadores ainda não conhecidos.
/// Por isso é deliberadamente temporária/limitada (ver
/// <c>DiagnosticCaptureEndpoint.MaxCapturasPorEmpresa</c>) — não um substituto de ApiRequest.
/// Nunca contém o token `captcha`, cookies, headers de autorização ou credenciais.
/// </summary>
public sealed class DiagnosticCapture
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }

    /// <summary>Caminho + query da captura, sem host/esquema e sem o parâmetro `captcha`.</summary>
    public required string Url { get; set; }

    public int HttpStatus { get; set; }
    public required string Body { get; set; }
    public required string BodyHash { get; set; }

    public DateTimeOffset CapturedAt { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}
