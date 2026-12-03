using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Integracao.Cowork;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Fila do job "EnviarParaAnalise": a própria tabela ProcessAnalyses (status AguardandoEnvio) é a
/// fila — o "Participar" só marca, e este serviço envia a cada 30s (critério: pasta no Drive em
/// até 2 min). Contexto por empresa, como os demais serviços de fundo; falha de um processo não
/// para os demais. Desligado sem INTEGRACAO_COWORK_ATIVA + credenciais.
/// </summary>
public sealed class EnviarParaAnaliseBackgroundService(
    IConfiguration config, CoworkOptions options, IServiceProvider services, IHttpClientFactory httpClientFactory,
    ILogger<EnviarParaAnaliseBackgroundService> logger) : BackgroundService
{
    private static readonly TimeSpan Intervalo = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Configurada)
        {
            logger.LogInformation("Integração Cowork desligada ou sem credenciais do Drive — envio para análise inativo");
            return;
        }
        var connectionString = config.GetConnectionString("ComprasMonitor")!;
        using var periodic = new PeriodicTimer(Intervalo);
        do
        {
            try { await RodarCicloAsync(connectionString, stoppingToken); }
            catch (DriveAuthException ex) { logger.LogError(ex, "Cowork: Google Drive sem autorização — envios pausados"); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Cowork: falha no ciclo de envio para análise"); }
        }
        while (await periodic.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RodarCicloAsync(string connectionString, CancellationToken ct)
    {
        List<(Guid ProcessId, Guid CompanyId)> pendentes;
        await using (var lookup = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            pendentes = (await lookup.ProcessAnalyses.IgnoreQueryFilters()
                    .Where(a => a.Status == AnaliseStatus.AguardandoEnvio && a.Process!.Company!.DemoOfCompanyId == null)
                    .OrderBy(a => a.AtualizadoEm)
                    .Select(a => new { a.ProcessId, a.Process!.CompanyId })
                    .ToListAsync(ct))
                .Select(x => (x.ProcessId, x.CompanyId)).ToList();
        }
        if (pendentes.Count == 0) return;

        var drive = services.GetRequiredService<IDriveClient>();
        var http = httpClientFactory.CreateClient(OpportunityConnectorRegistry.HttpClientName);
        foreach (var (processId, companyId) in pendentes)
        {
            if (ct.IsCancellationRequested) break;
            await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);
            await new EnvioAnaliseService(db, drive, http, options, logger).EnviarAsync(processId, ct);
        }
    }
}
