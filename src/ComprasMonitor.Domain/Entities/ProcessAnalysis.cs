namespace ComprasMonitor.Domain.Entities;

/// <summary>Estado da análise técnica de um processo no Cowork (plugin licitacoes). Os valores
/// em snake_case trocados com o Cowork (status.json) são mapeados em AnaliseStatusJson.</summary>
public enum AnaliseStatus
{
    NaoEnviado,
    AguardandoEnvio,
    AguardandoAnalise,
    EmAnalise,
    Analisado,
    PendenteDocumentos,
    ForaEscopo,
    Erro
}

/// <summary>
/// Integração com o Cowork via Google Drive (1:1 com <see cref="Process"/>, chave = ProcessId):
/// o ComprasMonitor envia os arquivos do processo para "01_Entrada/{chave}" e lê o resultado que o
/// Cowork grava em "03_Analises". Ver docs/integracao/cowork.md.
/// </summary>
public sealed class ProcessAnalysis
{
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    public AnaliseStatus Status { get; set; } = AnaliseStatus.NaoEnviado;

    /// <summary>"{uasg}-{modalidade}-{numero}-{ano}" (ex.: 925958-PE-52-2026).</summary>
    public string? ChaveCertame { get; set; }

    /// <summary>Motivo do envio pendente (participar, atualizacao_documentos, reenvio_manual).</summary>
    public string? MotivoEnvio { get; set; }

    public string? DriveEntradaFolderId { get; set; }
    public string? DriveAnaliseFolderId { get; set; }
    // Arquivos da análise em 03_Analises (ids do Drive; link = drive.google.com/file/d/{id}/view).
    public string? DriveCertameFileId { get; set; }
    public string? DrivePlanilhaFileId { get; set; }
    public string? DriveRelatorioFileId { get; set; }
    public string? DriveDocumentosFaltantesFileId { get; set; }
    public int VersaoDocumentos { get; set; } = 1;
    public int? VersaoAnalise { get; set; }

    /// <summary>certame.json bruto da última versão lida.</summary>
    public string? AnaliseJson { get; set; }
    public string? StatusMensagem { get; set; }
    public DateTimeOffset? AnaliseAtualizadaEm { get; set; }
    public string? AnaliseErro { get; set; }

    public DateTimeOffset? EnviadoEm { get; set; }
    public DateTimeOffset AtualizadoEm { get; set; }
}

/// <summary>Arquivo do processo já enviado ao Drive — evita reenvio e detecta documento novo.</summary>
public sealed class ProcessDriveFile
{
    public Guid Id { get; set; }
    public Guid ProcessId { get; set; }
    public Process? Process { get; set; }

    /// <summary>URL de origem (mesma chave natural de <see cref="ProcessDocument.Url"/>).</summary>
    public required string OrigemUrl { get; set; }
    public required string Nome { get; set; }
    public required string Sha256 { get; set; }
    public required string DriveFileId { get; set; }
    public int VersaoDocumentos { get; set; }
    public DateTimeOffset EnviadoEm { get; set; }
}

/// <summary>Cursor da Changes API do Drive (global, uma linha por uso).</summary>
public sealed class DriveSyncState
{
    public required string Id { get; set; }
    public string? PageToken { get; set; }
    public DateTimeOffset AtualizadoEm { get; set; }
}
