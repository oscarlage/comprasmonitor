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
    /// <summary>`Link`/`LinkTexto`: o que o botão do alerta abre — o processo, ou, em alertas de
    /// oportunidade de conector (sem processo), a lista de oportunidades fortes a decidir (alerta
    /// por lote) ou, em alertas antigos de uma oportunidade só, a lista já filtrada nela.</summary>
    public sealed record PendenteView(Guid DeliveryId, Guid AlertId, string Titulo, string Corpo, string Severidade, Guid? ProcessId, DateTimeOffset CriadoEm,
        string? Link, string? LinkTexto);

    public static async Task<IResult> HandlePendentesAsync(ComprasMonitorDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var pendentes = await db.AlertDeliveries
            .Where(d => d.UserId == userId && d.TipoCanal == NotificationChannelType.Sistema
                && (d.Status == AlertDeliveryStatus.Pendente || d.Status == AlertDeliveryStatus.Enviado))
            .Select(d => new
            {
                d.Id, d.AlertId, d.Alert!.Titulo, d.Alert.Corpo, d.Alert.Severidade, d.Alert.ProcessId, d.Alert.CreatedAt, d.Alert.OrigemTipo,
                OportunidadeBusca = d.Alert.Opportunity != null ? d.Alert.Opportunity.ProcessNumber ?? d.Alert.Opportunity.Object : null,
            })
            .ToListAsync(cancellationToken);

        return Results.Ok(pendentes.Select(p => new PendenteView(
            p.Id, p.AlertId, p.Titulo, p.Corpo, p.Severidade.ToString(), p.ProcessId, p.CreatedAt,
            Link: p.ProcessId is { } processId ? $"/Processos/Details/{processId}"
                : p.OrigemTipo == "opportunity_batch" ? "/Oportunidades/Fortes"
                : p.OportunidadeBusca is { } busca ? $"/Oportunidades?periodo=Todos&busca={Uri.EscapeDataString(busca)}"
                : null,
            LinkTexto: p.ProcessId is not null ? "Abrir processo" : p.OrigemTipo == "opportunity_batch" ? "Ver e decidir" : p.OportunidadeBusca is not null ? "Ver oportunidade" : null)).ToList());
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
