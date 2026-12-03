using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Inscrição de aparelho no canal Push (app Android / PWA — ver wwwroot/js/push.js). Autenticado
/// por cookie, como /api/alertas: o usuário vem da sessão, nunca do corpo. Um canal por aparelho
/// (endpoint); reinscrever o mesmo aparelho atualiza as chaves e reativa o canal.
/// </summary>
public static class PushEndpoint
{
    public sealed record InscricaoRequest(string? Endpoint, string? P256dh, string? Auth);

    public static async Task<IResult> HandleInscreverAsync(ComprasMonitorDbContext db, Guid userId, InscricaoRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Endpoint) || string.IsNullOrWhiteSpace(req.P256dh) || string.IsNullOrWhiteSpace(req.Auth)
            || !Uri.TryCreate(req.Endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return Results.BadRequest();

        var inscricao = new PushInscricao(req.Endpoint, req.P256dh, req.Auth);
        var existente = await BuscarAsync(db, userId, req.Endpoint, ct);
        if (existente is null)
        {
            db.NotificationChannels.Add(new NotificationChannel
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Tipo = NotificationChannelType.Push,
                Endereco = inscricao.ToJson(),
                Verificado = true,
                Ativo = true,
                CreatedAt = DateTimeOffset.UtcNow,
            });
        }
        else
        {
            existente.Endereco = inscricao.ToJson();
            existente.Ativo = true;
        }
        await db.SaveChangesAsync(ct);
        return Results.Ok();
    }

    public static async Task<IResult> HandleCancelarAsync(ComprasMonitorDbContext db, Guid userId, InscricaoRequest req, CancellationToken ct)
    {
        var existente = string.IsNullOrWhiteSpace(req.Endpoint) ? null : await BuscarAsync(db, userId, req.Endpoint, ct);
        if (existente is not null)
        {
            db.NotificationChannels.Remove(existente);
            await db.SaveChangesAsync(ct);
        }
        return Results.Ok();
    }

    private static async Task<NotificationChannel?> BuscarAsync(ComprasMonitorDbContext db, Guid userId, string endpoint, CancellationToken ct)
    {
        var canais = await db.NotificationChannels
            .Where(c => c.UserId == userId && c.Tipo == NotificationChannelType.Push)
            .ToListAsync(ct);
        return canais.FirstOrDefault(c => PushInscricao.FromJson(c.Endereco)?.Endpoint == endpoint);
    }

    /// <summary>Digital Asset Links: prova ao Android que o APK (TWA) é dono do domínio — sem isso
    /// o app abre com a barra de endereço do Chrome. Pacote e SHA-256 do certificado de assinatura
    /// vêm de configuração (Android:PackageName, Android:Sha256Fingerprints separados por vírgula).</summary>
    public static IResult AssetLinks(IConfiguration config)
    {
        var pacote = config["Android:PackageName"];
        var digitais = (config["Android:Sha256Fingerprints"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (string.IsNullOrWhiteSpace(pacote) || digitais.Length == 0)
            return Results.NotFound();

        return Results.Json(new[]
        {
            new
            {
                relation = new[] { "delegate_permission/common.handle_all_urls" },
                target = new { @namespace = "android_app", package_name = pacote, sha256_cert_fingerprints = digitais },
            },
        });
    }
}
