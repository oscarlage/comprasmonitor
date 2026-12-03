namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Documento público de um processo no portal de origem (edital, anexos, circulares), coletado
/// pelo conector do portal — hoje só a FIEB (ver ConnectorProcessSyncService). Guarda o link, não
/// o arquivo. Um documento que some da página continua registrado; <see cref="LastSeenAt"/> diz
/// quando ele foi visto pela última vez.
/// </summary>
public sealed class ProcessDocument
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    public required string Nome { get; set; }

    /// <summary>Chave natural por processo.</summary>
    public required string Url { get; set; }

    /// <summary>Formato/tamanho como exibido no portal (ex.: "PDF • 2.5 MB").</summary>
    public string? Info { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
}
