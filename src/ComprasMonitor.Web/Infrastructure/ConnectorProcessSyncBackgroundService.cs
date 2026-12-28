using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Integracao.Cowork;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Atualiza periodicamente os processos de conector monitorados (hoje só FIEB) a partir da página
/// pública do portal — ver <see cref="ConnectorProcessSyncService"/>. HTTP comum, sem login e sem
/// automação de navegador, então roda sem gatilho humano. Mesmo padrão do
/// ComprasApiSyncBackgroundService: contexto por empresa, falha de um processo não para os demais.
/// Também cuida dos processos vinculados ao PNCP: completa os ainda não consultados (criados com os
/// dados da coleta — ver PncpImportService.CompletarAsync) e atualiza os links dos arquivos, e
/// repassa aos processos dos demais portais o que a coleta de oportunidades já trouxe.
/// </summary>
public sealed class ConnectorProcessSyncBackgroundService(
    IConfiguration config, IHttpClientFactory httpClientFactory, CoworkOptions cowork, ILogger<ConnectorProcessSyncBackgroundService> logger)
    : BackgroundService
{
    // 30min: datas podem ser prorrogadas e esclarecimentos respondidos perto do certame; a página
    // de detalhe é leve e são poucos processos por ciclo.
    private static readonly TimeSpan Intervalo = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan AtrasoEntreProcessos = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var periodic = new PeriodicTimer(Intervalo);
        do
        {
            try
            {
                await RodarCicloAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Falha no ciclo de sincronização dos processos de conector");
            }
        }
        while (await periodic.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Processos monitorados vinculados ao PNCP: completa os ainda não consultados (criados com os
    /// dados da coleta) e atualiza os links dos arquivos publicados (edital, anexos, retificações).
    /// </summary>
    private async Task CompletarPncpAsync(string connectionString, CancellationToken ct)
    {
        List<(Guid ProcessId, Guid CompanyId, bool Consultado)> processos;
        await using (var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            var lista = await lookupDb.Processes.IgnoreQueryFilters()
                .Where(p => p.PncpId != null && p.MonitoringEnabled && p.Company!.DemoOfCompanyId == null)
                .Select(p => new { p.Id, p.CompanyId, Consultado = p.PncpConsultadoEm != null })
                .ToListAsync(ct);
            processos = lista.Select(x => (x.Id, x.CompanyId, x.Consultado)).ToList();
        }
        if (processos.Count == 0)
            return;

        logger.LogInformation("PNCP: {Count} processo(s) monitorado(s), {Pendentes} a completar",
            processos.Count, processos.Count(p => !p.Consultado));
        var client = new PncpClient(httpClientFactory.CreateClient(OpportunityConnectorRegistry.HttpClientName), new MemoryCache(new MemoryCacheOptions()));
        foreach (var (processId, companyId, consultado) in processos)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);
                var service = new PncpImportService(db, new FixedCurrentCompanyAccessor(companyId), client);
                if (!consultado)
                    await service.CompletarAsync(processId, ct);
                var novos = await service.SincronizarArquivosAsync(processId, ct);
                if (novos > 0)
                {
                    logger.LogInformation("Processo {ProcessId}: {Novos} arquivo(s) novo(s) no PNCP", processId, novos);
                    await ReenviarParaAnaliseAsync(db, processId, ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "PNCP indisponível para o processo {ProcessId}; nova tentativa no próximo ciclo", processId);
            }

            try { await Task.Delay(AtrasoEntreProcessos, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Processos dos demais portais: recebem as datas e o status que a coleta automática já trouxe
    /// para a oportunidade. Só banco, sem requisição — por isso sem pausa entre eles.</summary>
    private async Task RepassarColetaAsync(string connectionString, CancellationToken ct)
    {
        List<(Guid ProcessId, Guid CompanyId)> processos;
        await using (var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            var lista = await lookupDb.ProcessSources.IgnoreQueryFilters()
                .Where(s => s.Portal != PortalIds.Pncp && s.Portal != PortalIds.ComprasGov
                    && s.Process!.MonitoringEnabled && s.Process.Company!.DemoOfCompanyId == null)
                .Select(s => new { s.ProcessId, s.CompanyId, s.Portal, s.Connector })
                .ToListAsync(ct);
            processos = lista.Where(s => ConnectorProcessSyncService.AtualizaPelaColeta(s.Portal, s.Connector))
                .Select(s => (s.ProcessId, s.CompanyId)).Distinct().ToList();
        }
        foreach (var (processId, companyId) in processos)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);
                if (await ConnectorProcessSyncService.RepassarColetaAsync(db, processId, ct))
                    logger.LogInformation("Processo {ProcessId}: datas/status atualizados pela coleta do portal", processId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falha ao repassar a coleta ao processo {ProcessId}", processId);
            }
        }
    }

    private async Task RodarCicloAsync(CancellationToken ct)
    {
        var connectionString = config.GetConnectionString("ComprasMonitor")!;
        var service = new ConnectorProcessSyncService(httpClientFactory.CreateClient(OpportunityConnectorRegistry.HttpClientName));
        await CompletarPncpAsync(connectionString, ct);
        await RepassarColetaAsync(connectionString, ct);

        List<(Guid ProcessId, Guid CompanyId)> processos;
        await using (var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            var lista = await lookupDb.ProcessSources.IgnoreQueryFilters()
                .Where(s => s.Portal == PortalIds.Fieb && s.Connector != ConnectorIds.FiebMural && s.Process!.MonitoringEnabled && s.Process.Company!.DemoOfCompanyId == null)
                .Select(s => new { s.ProcessId, s.CompanyId })
                .ToListAsync(ct);
            processos = lista.Select(x => (x.ProcessId, x.CompanyId)).Distinct().ToList();
        }
        if (processos.Count == 0)
            return;

        IReadOnlyDictionary<string, string?>? status = null;
        try { status = await service.StatusFiebAsync(ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Listagem da FIEB indisponível — status do portal não atualizado neste ciclo");
        }

        logger.LogInformation("Sincronização de processos de conector: {Count} processo(s) FIEB", processos.Count);
        foreach (var (processId, companyId) in processos)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);
                var resultado = await service.SyncAsync(db, processId, status, ct);
                if (resultado is { DocumentosNovos: > 0 })
                    await ReenviarParaAnaliseAsync(db, processId, ct);
                if (resultado is not null)
                    logger.LogInformation("Processo {ProcessId}: {Itens} item(ns), {Esclarecimentos} esclarecimento(s) novo(s), {Documentos} documento(s) novo(s)",
                        processId, resultado.Itens, resultado.EsclarecimentosNovos, resultado.DocumentosNovos);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falha ao sincronizar processo de conector {ProcessId}", processId);
            }

            try { await Task.Delay(AtrasoEntreProcessos, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Documento novo num processo já enviado ao Cowork → reanálise (ver AnaliseService).</summary>
    private async Task ReenviarParaAnaliseAsync(ComprasMonitor.Persistence.ComprasMonitorDbContext db, Guid processId, CancellationToken ct)
    {
        if (cowork.Ativa && await new AnaliseService(db).DocumentosNovosAsync(processId, ct))
            logger.LogInformation("Cowork: processo {ProcessId} reenfileirado para reanálise (documento novo)", processId);
    }
}
