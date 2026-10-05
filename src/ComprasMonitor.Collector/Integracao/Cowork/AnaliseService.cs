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
}
