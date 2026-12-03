namespace ComprasMonitor.Domain.Entities;

/// <summary>Quadro informativo / avisos. Append-only. Fonte distinta do chat.</summary>
public sealed class Informativo
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    /// <summary>Código bruto: "A" observado.</summary>
    public string? Tipo { get; set; }

    /// <summary>ISO-8601 com microssegundos, conforme veio do portal.</summary>
    public DateTime DataHoraInclusao { get; set; }

    /// <summary>Texto longo; quebras de linha preservadas.</summary>
    public required string Mensagem { get; set; }

    /// <summary>Resposta do órgão, quando houver (esclarecimentos/impugnações do quadro
    /// informativo). Pode chegar depois da mensagem original — nesse caso é preenchida numa
    /// captura seguinte, sem duplicar o registro (dedup é por Mensagem via ContentHash).</summary>
    public string? Resposta { get; set; }

    public required string ContentHash { get; set; }
    public DateTimeOffset CollectedAt { get; set; }
}
