using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Sustenta o alerta crítico em tempo real (polling) no canal Sistema — ver
/// wwwroot/js/alertas-criticos.js. Autenticado por cookie (usuário logado no navegador),
/// diferente de /api/ingest/comprasgov (chave de API da extensão).
/// </summary>
public static class AlertasEndpoint
{
    public sealed record PendenteView(Guid DeliveryId, Guid AlertId, string Titulo, string Corpo, string Severidade, Guid ProcessId, DateTimeOffset CriadoEm);

    public static async Task<IResult> HandlePendentesAsync(ComprasMonitorDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var pendentes = await db.AlertDeliveries
            .Where(d => d.UserId == userId && d.TipoCanal == NotificationChannelType.Sistema
                && (d.Status == AlertDeliveryStatus.Pendente || d.Status == AlertDeliveryStatus.Enviado))
            .Select(d => new PendenteView(d.Id, d.AlertId, d.Alert!.Titulo, d.Alert.Corpo, d.Alert.Severidade.ToString(), d.Alert.ProcessId, d.Alert.CreatedAt))
            .ToListAsync(cancellationToken);

        return Results.Ok(pendentes);
    }

    public static async Task<IResult> HandleReconhecerAsync(ComprasMonitorDbContext db, Guid userId, Guid deliveryId, CancellationToken cancellationToken)
    {
        var delivery = await db.AlertDeliveries.FirstOrDefaultAsync(d => d.Id == deliveryId, cancellationToken);
        if (delivery is null)
            return Results.NotFound();
        if (delivery.UserId != userId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        delivery.Status = AlertDeliveryStatus.Reconhecido;
        delivery.ReconhecidoEm = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok();
    }
}
