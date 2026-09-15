using ComprasMonitor.Collector;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Rotina automática de itens+resultado via API oficial (dadosabertos.compras.gov.br) —
/// pública, sem captcha, sem automação de navegador, então segura para rodar sem gatilho
/// humano (diferente do coletor Playwright, pausado, e da extensão, que depende de clique
/// real). NÃO cobre propostas de todos os participantes nem mensagens — essas continuam
/// exclusivas da extensão (ver ItemOficial).
///
/// PAUSADO EM 15/09/2026: o mapeamento entre o código de modalidade do cnetmobile
/// (Process.ModalidadeCodigo, ex. "05"=Pregão Eletrônico) e o `codigoModalidade` desta API
/// não está confirmado — testado 1 a 14 contra uma UASG real, só o código 6 retornou dado
/// ("Dispensa"), nenhum achou o Pregão Eletrônico em disputa que sabíamos existir. Também
/// não está confirmado se este dataset reflete contratações em disputa ativa ou só as já
/// avançadas/homologadas (os únicos resultados encontrados já tinham existeResultado=true).
/// Execução é inofensiva (SyncAsync retorna null e não escreve nada quando a contratação não
/// é encontrada), mas hoje não traz valor real — investigar antes de reativar/publicar.
public sealed class ComprasApiSyncBackgroundService(IConfiguration config, ILogger<ComprasApiSyncBackgroundService> logger)
    : BackgroundService
{
    private static readonly TimeSpan Intervalo = TimeSpan.FromHours(6);
    private static readonly TimeSpan AtrasoEntreProcessos = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Espera inicial curta para não competir com a partida da aplicação.
        try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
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
                logger.LogError(ex, "Falha no ciclo de sincronização da API oficial do Compras.gov");
            }
        }
        while (await periodic.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RodarCicloAsync(CancellationToken ct)
    {
        var connectionString = config.GetConnectionString("ComprasMonitor")!;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        var client = new ComprasApiClient(http);
        var syncService = new ComprasApiSyncService(client);

        List<(Guid ProcessId, Guid CompanyId)> processos;
        await using (var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            var lista = await lookupDb.Processes.IgnoreQueryFilters()
                .Where(p => p.ComprasGovId != null && p.MonitoringEnabled)
                .Select(p => new { p.Id, p.CompanyId })
                .ToListAsync(ct);
            processos = lista.Select(x => (x.Id, x.CompanyId)).ToList();
        }

        logger.LogInformation("Sincronização da API oficial: {Count} processo(s) elegível(is)", processos.Count);

        foreach (var (processId, companyId) in processos)
        {
            if (ct.IsCancellationRequested) break;

            try
            {
                await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);
                var count = await syncService.SyncAsync(db, processId, ct);
                if (count is { } n)
                    logger.LogInformation("Processo {ProcessId}: {Count} item(ns) oficial(is) sincronizado(s)", processId, n);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha ao sincronizar processo {ProcessId} na API oficial", processId);
            }

            try { await Task.Delay(AtrasoEntreProcessos, ct); }
            catch (OperationCanceledException) { break; }
        }
    }
}
