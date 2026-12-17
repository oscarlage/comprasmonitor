using ComprasMonitor.Collector;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Agendador do resumo de oportunidades fortes por e-mail (ver <see cref="ResumoFortes"/>).
/// Verifica a cada minuto; cada empresa roda no próprio contexto (configuração e envios são por
/// empresa, RLS). Falha numa empresa (ex.: SMTP recusou o login) não impede as demais, e o horário
/// não é marcado — tenta de novo após a espera de <see cref="ResumoFortesFalhas"/>. Falha no envio
/// a um destinatário fica só nele, com a mesma espera.
/// </summary>
public sealed class ResumoFortesBackgroundService(
    IConfiguration config, IDataProtectionProvider dataProtection, ResumoFortesFalhas falhas, ILogger<ResumoFortesBackgroundService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var periodic = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await periodic.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RodarAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Falha no ciclo do resumo de oportunidades fortes");
            }
        }
    }

    private async Task RodarAsync(CancellationToken ct)
    {
        var connectionString = config.GetConnectionString("ComprasMonitor")!;
        var now = DateTimeOffset.UtcNow;

        List<Guid> empresas;
        await using (var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
            empresas = await lookupDb.Companies.Select(c => c.Id).ToListAsync(ct);

        foreach (var companyId in empresas)
        {
            if (!falhas.PodeTentar(companyId, now))
                continue;
            try
            {
                await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);
                var resultado = await new ResumoFortes(db, dataProtection, falhas).ExecutarAsync(now, ct);
                falhas.Limpar(companyId);
                if (resultado.Emails > 0)
                    logger.LogInformation("Resumo de fortes enviado para a empresa {CompanyId}: {Emails} e-mail(s), {Total} oportunidade(s)",
                        companyId, resultado.Emails, resultado.Oportunidades);
                foreach (var (email, erro) in resultado.Falhas)
                    logger.LogWarning("Falha ao enviar o resumo de fortes da empresa {CompanyId} para {Email}: {Erro}", companyId, email, erro);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                falhas.RegistrarFalha(companyId, ex.Message, now);
                logger.LogWarning(ex, "Falha ao enviar o resumo de fortes da empresa {CompanyId} (nova tentativa em {Proxima:u})",
                    companyId, falhas.Ultima(companyId)!.ProximaTentativa);
            }
        }
    }
}
