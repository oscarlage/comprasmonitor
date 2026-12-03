using ComprasMonitor.Collector;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Entrega as AlertDeliveries do canal Push (app Android / PWA) criadas pelo AlertEngine. Roda a
/// cada 30 s, uma empresa por contexto (RLS); falha num aparelho ou empresa não para os demais.
/// Sem chaves VAPID configuradas o serviço não faz nada — as entregas ficam Pendentes e saem
/// quando o push for configurado (até expirarem pela janela abaixo).
/// </summary>
public sealed class PushEntregaBackgroundService(
    IConfiguration config, IHttpClientFactory httpClientFactory, ILogger<PushEntregaBackgroundService> logger) : BackgroundService
{
    public const string HttpClientName = "webpush";
    private const int MaxTentativas = 5;
    /// <summary>Alerta de um dia atrás não vale mais notificação no celular — evita rajada de
    /// pushes velhos quando o push é ligado pela primeira vez.</summary>
    private static readonly TimeSpan JanelaEntrega = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = WebPushOptions.From(config);
        if (options is null)
        {
            logger.LogInformation("Web Push desligado: WebPush:PublicKey/PrivateKey não configurados");
            return;
        }

        using var periodic = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await periodic.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RodarAsync(options, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Falha no ciclo de entrega de push");
            }
        }
    }

    private async Task RodarAsync(WebPushOptions options, CancellationToken ct)
    {
        var connectionString = config.GetConnectionString("ComprasMonitor")!;
        List<Guid> empresas;
        await using (var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
            empresas = await lookupDb.Companies.Select(c => c.Id).ToListAsync(ct);

        var sender = new WebPushSender(httpClientFactory.CreateClient(HttpClientName), options);
        foreach (var companyId in empresas)
        {
            try
            {
                await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);
                await EntregarPendentesAsync(db, sender, DateTimeOffset.UtcNow, logger, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falha ao entregar push da empresa {CompanyId}", companyId);
            }
        }
    }

    public static async Task<int> EntregarPendentesAsync(
        ComprasMonitorDbContext db, WebPushSender sender, DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        var limite = now - JanelaEntrega;
        var pendentes = await db.AlertDeliveries
            .Include(d => d.Alert).ThenInclude(a => a!.Opportunity)
            .Include(d => d.Channel)
            .Where(d => d.TipoCanal == NotificationChannelType.Push && d.Status == AlertDeliveryStatus.Pendente)
            .ToListAsync(ct);

        var enviados = 0;
        foreach (var d in pendentes)
        {
            var alerta = d.Alert!;
            var inscricao = d.Channel is { Ativo: true } canal ? PushInscricao.FromJson(canal.Endereco) : null;
            if (alerta.CreatedAt < limite || inscricao is null)
            {
                d.Status = AlertDeliveryStatus.Falhou;
                d.UltimoErro = inscricao is null ? "Canal inativo ou inscrição inválida" : "Alerta antigo demais para push";
                continue;
            }

            d.Tentativas++;
            try
            {
                var (resultado, erro) = await sender.EnviarAsync(inscricao, Payload(d, alerta),
                    urgente: alerta.Severidade == AlertSeverity.Critico, ct);
                switch (resultado)
                {
                    case PushResultado.Enviado:
                        d.Status = AlertDeliveryStatus.Enviado;
                        d.EnviadoEm = now;
                        enviados++;
                        break;
                    case PushResultado.InscricaoExpirada:
                        d.Status = AlertDeliveryStatus.Falhou;
                        d.UltimoErro = $"Inscrição expirada ({erro}); canal desativado";
                        d.Channel!.Ativo = false;
                        break;
                    default:
                        d.UltimoErro = erro;
                        if (d.Tentativas >= MaxTentativas)
                            d.Status = AlertDeliveryStatus.Falhou;
                        break;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                d.UltimoErro = ex.Message;
                if (d.Tentativas >= MaxTentativas)
                    d.Status = AlertDeliveryStatus.Falhou;
                logger.LogWarning(ex, "Falha ao enviar push {DeliveryId}", d.Id);
            }
        }

        await db.SaveChangesAsync(ct);
        return enviados;
    }

    /// <summary>Mesmo destino do botão do alerta na tela (ver AlertasEndpoint): processo, lista de
    /// fortes a decidir ou a busca pela oportunidade.</summary>
    private static object Payload(AlertDelivery d, Alert alerta)
    {
        var busca = alerta.Opportunity?.ProcessNumber ?? alerta.Opportunity?.Object;
        var link = alerta.ProcessId is { } processId ? $"/Processos/Details/{processId}"
            : alerta.OrigemTipo == "opportunity_batch" ? "/Oportunidades/Fortes"
            : busca is not null ? $"/Oportunidades?periodo=Todos&busca={Uri.EscapeDataString(busca)}"
            : "/Oportunidades/Fortes";
        return new { titulo = alerta.Titulo, corpo = alerta.Corpo, link, deliveryId = d.Id, tag = alerta.Id };
    }
}
