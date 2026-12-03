using System.Diagnostics;
using System.Text;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ComprasMonitor.Collector.Integracao.Cowork;

/// <summary>
/// Job "SincronizarAnalises": lê o que o Cowork gravou em "03_Analises/{pasta}" (status.json e
/// certame.json) e atualiza os processos. Usa a Changes API com cursor salvo (DriveSyncState); na
/// primeira execução, varre todas as pastas de 03_Analises. Só lê — nunca escreve nem apaga ali.
/// O cursor só avança se todas as pastas da rodada foram processadas sem falha.
/// </summary>
public sealed class SincronizacaoAnalisesService(IDriveClient drive, CoworkOptions options, ILogger logger)
{
    public const string PastaAnalises = "03_Analises";
    public const string CursorId = "cowork-analises";

    public async Task RodarAsync(string connectionString, CancellationToken ct)
    {
        var cronometro = Stopwatch.StartNew();
        var analises = await drive.FindChildAsync(options.RootFolderId!, PastaAnalises, ct);
        if (analises is null)
        {
            logger.LogInformation("Cowork: pasta {Pasta} ainda não existe no Drive", PastaAnalises);
            return;
        }

        await using var global = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty);
        var cursor = await global.DriveSyncStates.FirstOrDefaultAsync(s => s.Id == CursorId, ct);
        HashSet<string> pastas;
        string novoToken;
        if (cursor?.PageToken is null)
        {
            // Token antes da varredura: o que mudar durante ela aparece na próxima rodada.
            novoToken = await drive.GetStartPageTokenAsync(ct);
            pastas = (await drive.ListChildrenAsync(analises.Id, ct)).Where(i => i.MimeType == DriveMime.Pasta).Select(i => i.Id).ToHashSet();
        }
        else
        {
            (pastas, novoToken) = await PastasAlteradasAsync(analises.Id, cursor.PageToken, ct);
        }

        var falhas = 0;
        foreach (var pasta in pastas)
        {
            if (ct.IsCancellationRequested) return;
            try { await ProcessarPastaAsync(connectionString, global, pasta, ct); }
            catch (DriveAuthException) { throw; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                falhas++;
                logger.LogError(ex, "Cowork: falha ao ler a pasta de análise {Pasta}", pasta);
            }
        }

        if (falhas > 0)
        {
            logger.LogWarning("Cowork: {Falhas} pasta(s) com falha — cursor do Drive mantido para tentar de novo", falhas);
            return;
        }
        cursor ??= global.DriveSyncStates.Add(new DriveSyncState { Id = CursorId }).Entity;
        cursor.PageToken = novoToken;
        cursor.AtualizadoEm = DateTimeOffset.UtcNow;
        await global.SaveChangesAsync(ct);
        logger.LogInformation("Cowork: sincronização das análises concluída ({Pastas} pasta(s), {Duracao} ms)", pastas.Count, cronometro.ElapsedMilliseconds);
    }

    /// <summary>Pastas de 03_Analises com status.json/certame.json alterados desde o cursor.</summary>
    private async Task<(HashSet<string> Pastas, string NovoToken)> PastasAlteradasAsync(string analisesId, string token, CancellationToken ct)
    {
        var pastas = new HashSet<string>();
        var paiDaPasta = new Dictionary<string, bool>();
        while (true)
        {
            var pagina = await drive.GetChangesAsync(token, ct);
            foreach (var mudanca in pagina.Changes)
            {
                if (mudanca.Removed || mudanca.File is not { Name: "status.json" or "certame.json" } arquivo) continue;
                foreach (var pai in arquivo.Parents)
                {
                    if (!paiDaPasta.TryGetValue(pai, out var dentro))
                        paiDaPasta[pai] = dentro = (await drive.GetAsync(pai, ct))?.Parents.Contains(analisesId) == true;
                    if (dentro) pastas.Add(pai);
                }
            }
            if (pagina.NewStartPageToken is { } novo) return (pastas, novo);
            token = pagina.NextPageToken ?? throw new InvalidOperationException("Changes API sem nextPageToken nem newStartPageToken.");
        }
    }

    private async Task ProcessarPastaAsync(string connectionString, ComprasMonitorDbContext global, string pastaId, CancellationToken ct)
    {
        var filhos = await drive.ListChildrenAsync(pastaId, ct);
        var statusArquivo = filhos.FirstOrDefault(f => f.Name == "status.json");
        if (statusArquivo is null) return; // Cowork ainda criando a pasta.

        StatusAnalise status;
        try { status = StatusAnalise.Parse(Encoding.UTF8.GetString(await drive.DownloadAsync(statusArquivo.Id, ct))); }
        catch (CoworkJsonException ex)
        {
            // Sem status legível não dá para achar o processo: só registra.
            logger.LogWarning("Cowork: {Erro} (pasta {Pasta})", ex.Message, pastaId);
            return;
        }

        var alvo = await LocalizarAsync(global, status, ct);
        if (alvo is not { } a)
        {
            logger.LogInformation("Cowork: análise {Chave} sem processo correspondente — ignorada", status.Chave);
            return;
        }

        string? Id(string? nome, string padrao) => filhos.FirstOrDefault(f => f.Name == (nome ?? padrao))?.Id;
        var arquivos = new AnaliseService.ArquivosAnalise(
            Id(status.ArquivoCertame, "certame.json"), Id(status.ArquivoPlanilha, "Ponto_a_Ponto.xlsx"),
            Id(status.ArquivoRelatorio, "Analise_Equipamentos.docx"), Id(status.ArquivoDocumentosFaltantes, "Documentos_Faltantes.md"));

        await using var db = ComprasMonitorDbContextFactory.Create(connectionString, a.CompanyId);
        var service = new AnaliseService(db);
        if (!await service.RegistrarStatusAsync(a.ProcessId, status, pastaId, arquivos, ct))
        {
            logger.LogInformation("Cowork: status v{Versao} de {Chave} ignorado (versão já gravada é maior)", status.VersaoAnalise, status.Chave);
            return;
        }
        if (!status.TemCertame) return;
        if (arquivos.Certame is null)
        {
            await service.RegistrarErroAsync(a.ProcessId, $"{status.ArquivoCertame ?? "certame.json"} não encontrado na pasta da análise.", ct);
            return;
        }
        var json = Encoding.UTF8.GetString(await drive.DownloadAsync(arquivos.Certame, ct));
        if (await service.ImportarCertameAsync(a.ProcessId, json, ct))
            logger.LogInformation("Cowork: análise v{Versao} importada no processo {ProcessId} ({Chave})", status.VersaoAnalise, a.ProcessId, status.Chave);
    }

    /// <summary>Vínculo análise → processo: comprasmonitor_id, senão pncp_id, senão chave.</summary>
    private static async Task<(Guid ProcessId, Guid CompanyId)?> LocalizarAsync(ComprasMonitorDbContext global, StatusAnalise status, CancellationToken ct)
    {
        var processos = global.Processes.IgnoreQueryFilters().Where(p => p.Company!.DemoOfCompanyId == null);
        if (Guid.TryParse(status.ComprasmonitorId, out var id)
            && await processos.Where(p => p.Id == id).Select(p => new { p.Id, p.CompanyId }).FirstOrDefaultAsync(ct) is { } porId)
            return (porId.Id, porId.CompanyId);

        if (status.PncpId is { } pncp)
        {
            // Mesmo certame em mais de uma empresa: o que foi enviado ao Cowork primeiro.
            var porPncp = await processos.Where(p => p.PncpId == pncp)
                .Select(p => new { p.Id, p.CompanyId, Enviado = global.ProcessAnalyses.IgnoreQueryFilters().Any(x => x.ProcessId == p.Id && x.EnviadoEm != null) })
                .OrderByDescending(x => x.Enviado).FirstOrDefaultAsync(ct);
            if (porPncp is not null) return (porPncp.Id, porPncp.CompanyId);
        }

        if (status.Chave is { } chave)
        {
            var porChave = await global.ProcessAnalyses.IgnoreQueryFilters()
                .Where(x => x.ChaveCertame == chave && x.Process!.Company!.DemoOfCompanyId == null)
                .OrderBy(x => x.EnviadoEm).Select(x => new { x.ProcessId, x.Process!.CompanyId }).FirstOrDefaultAsync(ct);
            if (porChave is not null) return (porChave.ProcessId, porChave.CompanyId);
        }
        return null;
    }
}

public static class DriveMime
{
    public const string Pasta = "application/vnd.google-apps.folder";
}
