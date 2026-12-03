using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ComprasMonitor.Collector.Integracao.Cowork;

/// <summary>
/// Job "EnviarParaAnalise" (idempotente): envia os arquivos do processo para
/// "01_Entrada/{chave}" (ou "{chave}__docs{n}" em atualização de documentos) e grava o
/// processo.json POR ÚLTIMO — sinal de "pasta pronta" para o Cowork. Só escreve em 01_Entrada e
/// nunca apaga nada no Drive. Arquivo já enviado (ProcessDriveFile) não é reenviado, exceto no
/// reenvio manual.
/// </summary>
public sealed class EnvioAnaliseService(
    ComprasMonitorDbContext db, IDriveClient drive, HttpClient http, CoworkOptions options, ILogger logger)
{
    public const string PastaEntrada = "01_Entrada";

    public async Task EnviarAsync(Guid processId, CancellationToken ct)
    {
        var analise = await db.ProcessAnalyses.FirstOrDefaultAsync(a => a.ProcessId == processId, ct);
        if (analise is not { Status: AnaliseStatus.AguardandoEnvio }) return;
        var processo = await db.Processes.Include(p => p.Company).Include(p => p.Sources).Include(p => p.Documents)
            .FirstAsync(p => p.Id == processId, ct);

        // Processo PNCP criado só com os dados da coleta: espera o ciclo completar (UASG/número).
        if (processo.Origin == ProcessOrigin.Pncp && processo.PncpConsultadoEm is null)
        {
            logger.LogInformation("Cowork: processo {ProcessId} aguarda consulta ao PNCP antes do envio", processId);
            return;
        }

        var cronometro = Stopwatch.StartNew();
        var dados = new ProcessoCowork.Dados(processo, processo.Origin == ProcessOrigin.Conector ? processo.Sources.FirstOrDefault()?.Portal : null);
        var chave = ProcessoCowork.Chave(dados);
        try
        {
            if (chave is null)
                throw new InvalidOperationException("Faltam dados para montar a chave do certame (UASG/número/ano).");

            var motivo = analise.MotivoEnvio ?? MotivoEnvio.Participar;
            var atualizacao = motivo == MotivoEnvio.AtualizacaoDocumentos;
            var nomePasta = atualizacao ? $"{chave}__docs{analise.VersaoDocumentos}" : chave;
            var entrada = await drive.EnsureFolderAsync(options.RootFolderId!, PastaEntrada, ct);
            var pasta = await drive.EnsureFolderAsync(entrada, nomePasta, ct);

            var enviados = await db.ProcessDriveFiles.Where(f => f.ProcessId == processId).ToListAsync(ct);
            var documentos = processo.Documents.OrderBy(d => d.FirstSeenAt).ThenBy(d => d.Nome).ToList();
            var aEnviar = motivo == MotivoEnvio.ReenvioManual
                ? documentos
                : documentos.Where(d => enviados.All(e => e.OrigemUrl != d.Url)).ToList();
            var nomesUsados = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "processo.json" };

            foreach (var documento in aEnviar)
            {
                using var resposta = await http.GetAsync(documento.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                resposta.EnsureSuccessStatusCode();
                var bytes = await resposta.Content.ReadAsByteArrayAsync(ct);
                var nome = NomeUnico(NomeArquivo(resposta.Content.Headers, documento), nomesUsados);
                var mime = resposta.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
                var item = await drive.UploadAsync(pasta, nome, new MemoryStream(bytes), mime, ct);

                var registro = enviados.FirstOrDefault(e => e.OrigemUrl == documento.Url);
                if (registro is null)
                {
                    registro = new ProcessDriveFile
                    {
                        Id = Guid.NewGuid(), ProcessId = processId, OrigemUrl = documento.Url,
                        Nome = nome, Sha256 = "", DriveFileId = item.Id
                    };
                    db.ProcessDriveFiles.Add(registro);
                    enviados.Add(registro);
                }
                registro.Nome = nome;
                registro.Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
                registro.DriveFileId = item.Id;
                registro.VersaoDocumentos = analise.VersaoDocumentos;
                registro.EnviadoEm = DateTimeOffset.UtcNow;
                // Grava a cada arquivo: se o job cair no meio, o próximo não reenvia o que já subiu.
                await db.SaveChangesAsync(ct);
            }

            var listados = atualizacao ? enviados.Where(e => e.VersaoDocumentos == analise.VersaoDocumentos) : enviados;
            var arquivos = listados.OrderBy(e => e.EnviadoEm).Select(e =>
            {
                var doc = documentos.FirstOrDefault(d => d.Url == e.OrigemUrl);
                // Info só tem tipo/data no PNCP; nos portais de conector é formato/tamanho ("PDF • 2.5 MB").
                var (tipo, publicado) = processo.Origin == ProcessOrigin.Pncp ? TipoEData(doc?.Info) : (null, null);
                return new ProcessoCowork.Arquivo(e.Nome, tipo, publicado, e.Sha256, e.OrigemUrl);
            }).ToList();
            var json = ProcessoCowork.Json(dados, chave, motivo, analise.VersaoDocumentos, processo.Company!.CoworkSlug!, arquivos, DateTimeOffset.UtcNow);
            await drive.UploadAsync(pasta, "processo.json", new MemoryStream(Encoding.UTF8.GetBytes(json)), "application/json", ct);

            analise.Status = AnaliseStatus.AguardandoAnalise;
            analise.ChaveCertame = chave;
            analise.DriveEntradaFolderId = pasta;
            analise.MotivoEnvio = null;
            analise.AnaliseErro = null;
            analise.EnviadoEm = analise.AtualizadoEm = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Cowork: processo {ProcessId} enviado ({Chave}, pasta {Pasta}, {Arquivos} arquivo(s) novo(s), {Duracao} ms)",
                processId, chave, nomePasta, aEnviar.Count, cronometro.ElapsedMilliseconds);
        }
        catch (DriveAuthException)
        {
            // Continua na fila: volta a enviar quando o token for reautorizado.
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Cowork: falha ao enviar o processo {ProcessId} ({Chave})", processId, chave);
            db.ChangeTracker.Clear();
            var falha = await db.ProcessAnalyses.FirstAsync(a => a.ProcessId == processId, ct);
            falha.Status = AnaliseStatus.Erro;
            falha.AnaliseErro = $"Envio ao Drive: {ex.Message}";
            falha.ChaveCertame ??= chave;
            falha.AtualizadoEm = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Nome original do arquivo (Content-Disposition); sem ele, o título do portal + extensão do tipo.</summary>
    public static string NomeArquivo(HttpContentHeaders headers, ProcessDocument documento)
    {
        var nome = headers.ContentDisposition?.FileNameStar ?? headers.ContentDisposition?.FileName?.Trim('"');
        if (string.IsNullOrWhiteSpace(nome))
        {
            var ext = headers.ContentType?.MediaType switch
            {
                "application/pdf" => ".pdf",
                "application/zip" or "application/x-zip-compressed" => ".zip",
                "application/msword" => ".doc",
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx",
                "application/vnd.ms-excel" => ".xls",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx",
                _ => ""
            };
            nome = documento.Nome + (Path.HasExtension(documento.Nome) ? "" : ext);
        }
        var invalidos = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        return new string(nome.Trim().Select(c => invalidos.Contains(c) ? '_' : c).ToArray());
    }

    private static string NomeUnico(string nome, HashSet<string> usados)
    {
        var candidato = nome;
        for (var i = 2; !usados.Add(candidato); i++)
            candidato = $"{Path.GetFileNameWithoutExtension(nome)} ({i}){Path.GetExtension(nome)}";
        return candidato;
    }

    /// <summary>ProcessDocument.Info do PNCP: "Edital • publicado em 30/09/2026".</summary>
    public static (string? Tipo, string? PublicadoEm) TipoEData(string? info)
    {
        if (string.IsNullOrWhiteSpace(info)) return (null, null);
        var partes = info.Split(" • ");
        string? tipo = null, data = null;
        foreach (var parte in partes)
        {
            if (parte.StartsWith("publicado em ") && DateTime.TryParseExact(parte["publicado em ".Length..], "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                data = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            else
                tipo ??= parte;
        }
        return (tipo, data);
    }
}
