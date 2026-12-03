using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector.Integracao.Cowork;

public static class MotivoEnvio
{
    public const string Participar = "participar";
    public const string AtualizacaoDocumentos = "atualizacao_documentos";
    public const string ReenvioManual = "reenvio_manual";
}

/// <summary>
/// Regras de negócio da análise no Cowork, separadas do transporte (Drive): na Fase 2 um servidor
/// MCP chama os mesmos métodos. Só marca estado — o envio é feito em segundo plano
/// (EnvioAnaliseService), nunca dentro da requisição HTTP.
/// </summary>
public sealed class AnaliseService(ComprasMonitorDbContext db)
{
    /// <summary>
    /// Coloca o processo na fila de envio. "participar" é idempotente: processo já enviado (ou na
    /// fila) não muda. "reenvio_manual" sempre reenfileira. Empresa sem ficha no Cowork
    /// (Company.CoworkSlug) não envia. Retorna se ficou na fila.
    /// </summary>
    public async Task<bool> MarcarParaAnaliseAsync(Guid processId, string motivo, CancellationToken ct)
    {
        var processo = await db.Processes.Include(p => p.Company).FirstOrDefaultAsync(p => p.Id == processId, ct);
        if (processo is null || string.IsNullOrWhiteSpace(processo.Company?.CoworkSlug))
            return false;

        var analise = await db.ProcessAnalyses.FirstOrDefaultAsync(a => a.ProcessId == processId, ct);
        if (analise is null)
        {
            analise = new ProcessAnalysis { ProcessId = processId };
            db.ProcessAnalyses.Add(analise);
        }
        else if (motivo == MotivoEnvio.Participar && analise.Status is not (AnaliseStatus.NaoEnviado or AnaliseStatus.Erro))
        {
            return analise.Status == AnaliseStatus.AguardandoEnvio;
        }

        if (motivo == MotivoEnvio.AtualizacaoDocumentos)
            analise.VersaoDocumentos++;
        analise.Status = AnaliseStatus.AguardandoEnvio;
        analise.MotivoEnvio = motivo;
        analise.AnaliseErro = null;
        analise.AtualizadoEm = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Documento novo no portal de um processo já enviado ao Cowork: nova versão de documentos e
    /// reenvio só dos arquivos novos ("{chave}__docs{n}"). Se ainda há envio na fila, os arquivos
    /// novos já vão nele — não cria versão. Retorna se reenfileirou.
    /// </summary>
    public async Task<bool> DocumentosNovosAsync(Guid processId, CancellationToken ct)
    {
        var analise = await db.ProcessAnalyses.AsNoTracking().FirstOrDefaultAsync(a => a.ProcessId == processId, ct);
        if (analise is null || analise.EnviadoEm is null || analise.Status is AnaliseStatus.NaoEnviado or AnaliseStatus.AguardandoEnvio)
            return false;
        return await MarcarParaAnaliseAsync(processId, MotivoEnvio.AtualizacaoDocumentos, ct);
    }

    /// <summary>Arquivos da pasta de análise (ids do Drive), conforme status.json.arquivos.</summary>
    public sealed record ArquivosAnalise(string? Certame, string? Planilha, string? Relatorio, string? DocumentosFaltantes);

    /// <summary>
    /// Aplica um status.json do Cowork. Nunca regride: versão de análise menor que a já gravada é
    /// ignorada (retorna false). Processo sem registro de análise (entrou pela pasta, ou enviado
    /// antes da integração) ganha um.
    /// </summary>
    public async Task<bool> RegistrarStatusAsync(Guid processId, StatusAnalise status, string pastaAnaliseId, ArquivosAnalise arquivos, CancellationToken ct)
    {
        var analise = await db.ProcessAnalyses.FirstOrDefaultAsync(a => a.ProcessId == processId, ct);
        if (analise is null)
        {
            analise = new ProcessAnalysis { ProcessId = processId };
            db.ProcessAnalyses.Add(analise);
        }
        else if (analise.VersaoAnalise is { } atual && status.VersaoAnalise < atual)
        {
            return false;
        }

        analise.Status = status.Status;
        analise.StatusMensagem = status.Mensagem;
        analise.VersaoAnalise = status.VersaoAnalise;
        analise.ChaveCertame ??= status.Chave;
        analise.DriveAnaliseFolderId = pastaAnaliseId;
        analise.DriveCertameFileId = arquivos.Certame;
        analise.DrivePlanilhaFileId = arquivos.Planilha;
        analise.DriveRelatorioFileId = arquivos.Relatorio;
        analise.DriveDocumentosFaltantesFileId = arquivos.DocumentosFaltantes;
        analise.AnaliseErro = status.Status == AnaliseStatus.Erro ? status.Mensagem : null;
        analise.AtualizadoEm = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Valida e guarda o certame.json bruto. JSON inválido → status Erro com a mensagem
    /// (nunca exceção para o job). Retorna se importou.</summary>
    public async Task<bool> ImportarCertameAsync(Guid processId, string json, CancellationToken ct)
    {
        var analise = await db.ProcessAnalyses.FirstAsync(a => a.ProcessId == processId, ct);
        try
        {
            var certame = CertameAnalise.Parse(json);
            if (analise.VersaoAnalise is { } atual && certame.VersaoAnalise < atual)
                return false;
            analise.AnaliseJson = json;
            analise.AnaliseAtualizadaEm = certame.GeradoEm ?? DateTimeOffset.UtcNow;
            analise.AnaliseErro = null;
        }
        catch (CoworkJsonException ex)
        {
            analise.Status = AnaliseStatus.Erro;
            analise.AnaliseErro = ex.Message;
        }
        analise.AtualizadoEm = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return analise.Status != AnaliseStatus.Erro;
    }

    public async Task RegistrarErroAsync(Guid processId, string erro, CancellationToken ct)
    {
        var analise = await db.ProcessAnalyses.FirstOrDefaultAsync(a => a.ProcessId == processId, ct);
        if (analise is null)
        {
            analise = new ProcessAnalysis { ProcessId = processId };
            db.ProcessAnalyses.Add(analise);
        }
        analise.Status = AnaliseStatus.Erro;
        analise.AnaliseErro = erro;
        analise.AtualizadoEm = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }
}
