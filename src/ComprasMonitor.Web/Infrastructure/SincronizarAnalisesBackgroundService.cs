using ComprasMonitor.Collector.Integracao.Cowork;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Job periódico "SincronizarAnalises" (a cada DRIVE_SYNC_INTERVAL_MINUTES, padrão 10): traz as
/// análises que o Cowork gravou no Drive para os processos — ver SincronizacaoAnalisesService.
/// Desligado sem INTEGRACAO_COWORK_ATIVA + credenciais.
/// </summary>
public sealed class SincronizarAnalisesBackgroundService(
    IConfiguration config, CoworkOptions options, IServiceProvider services, ILogger<SincronizarAnalisesBackgroundService> logger)
    : BackgroundService
{
    /// <summary>Última rodada concluída — para o painel de diagnóstico.</summary>
    public static DateTimeOffset? UltimaSincronizacao { get; private set; }
    public static string? UltimoErro { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Configurada) return;
        try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
        catch (OperationCanceledException) { return; }

        var connectionString = config.GetConnectionString("ComprasMonitor")!;
        using var periodic = new PeriodicTimer(options.SyncInterval);
        do
        {
            try
            {
                await new SincronizacaoAnalisesService(services.GetRequiredService<IDriveClient>(), options, logger)
                    .RodarAsync(connectionString, stoppingToken);
                UltimaSincronizacao = DateTimeOffset.UtcNow;
                UltimoErro = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                UltimoErro = ex.Message;
                logger.LogError(ex, "Cowork: falha na sincronização das análises");
            }
        }
        while (await periodic.WaitForNextTickAsync(stoppingToken));
    }
}
