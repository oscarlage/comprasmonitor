using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Integracao3ip;
using Microsoft.AspNetCore.DataProtection;

namespace ComprasMonitor.Web.Infrastructure.Integracao3ip;

/// <summary>
/// Rotas do protocolo 3ip-integracao/1 (fora do login: cada uma tem a própria assinatura).
/// O corpo é lido cru porque as assinaturas são sobre os bytes recebidos. Usa a factory com
/// Guid.Empty — o contexto escopado por cookie não serve a chamadas servidor-a-servidor.
/// </summary>
public static class Integracao3ipEndpoints
{
    private const int LimiteCorpo = 256 * 1024;

    public static void Map(WebApplication app, Func<Guid, Persistence.ComprasMonitorDbContext>? contexto = null)
    {
        var config = app.Configuration;
        var chavePublica = Protocolo3ip.ChavePublica(config["BILLINGCORE_CHAVE_PUBLICA"]);
        if (chavePublica is null && !string.IsNullOrWhiteSpace(config["BILLINGCORE_CHAVE_PUBLICA"]))
            app.Logger.LogWarning("BILLINGCORE_CHAVE_PUBLICA inválida (esperado base64 de 32 bytes); integração 3IP indisponível");
        var urlPublica = (config["URL_PUBLICA"] ?? "https://monitor.3ipcloud.com.br").TrimEnd('/');
        var conn = config.GetConnectionString("ComprasMonitor")!;
        Persistence.ComprasMonitorDbContext Abrir(Guid companyId) => contexto is null
            ? ComprasMonitorDbContextFactory.Create(conn, companyId) : contexto(companyId);

        Integracao3ipService Servico(IServiceProvider sp, Persistence.ComprasMonitorDbContext db) =>
            new(db, sp.GetRequiredService<IDataProtectionProvider>(), chavePublica,
                Abrir);

        app.MapGet("/v1/integracao/manifesto", () => Results.Json(Integracao3ipService.Manifesto(urlPublica)));

        app.MapPost("/v1/integracao/configuracao", async (HttpRequest req, IServiceProvider sp, CancellationToken ct) =>
        {
            var corpo = await LerCorpoAsync(req, ct);
            if (corpo is null) return Results.StatusCode(413);
            await using var db = Abrir(Guid.Empty);
            var r = await Servico(sp, db).ConfigurarAsync(Cab(req, "X-3IP-Protocolo"), Cab(req, "X-3IP-Timestamp"), Cab(req, "X-3IP-Nonce"),
                Cab(req, "X-3IP-Assinatura"), corpo, DateTimeOffset.UtcNow, ct);
            return Results.Json(r.Corpo, statusCode: r.Status);
        });

        app.MapPost("/v1/integracao/billingcore/eventos", async (HttpRequest req, IServiceProvider sp, CancellationToken ct) =>
        {
            var corpo = await LerCorpoAsync(req, ct);
            if (corpo is null) return Results.StatusCode(413);
            await using var db = Abrir(Guid.Empty);
            var r = await Servico(sp, db).AplicarEventoAsync(Bearer(req), Cab(req, "X-Event-Id"), Cab(req, "X-Timestamp"), Cab(req, "X-Nonce"),
                Cab(req, "X-Signature"), corpo, DateTimeOffset.UtcNow, ct);
            return Results.Json(r.Corpo, statusCode: r.Status);
        });

        app.MapPost("/v1/integracao/billingcore/entitlements", async (HttpRequest req, IServiceProvider sp, CancellationToken ct) =>
        {
            var corpo = await LerCorpoAsync(req, ct);
            if (corpo is null) return Results.StatusCode(413);
            await using var db = Abrir(Guid.Empty);
            var r = await Servico(sp, db).AplicarEntitlementAsync(Bearer(req), corpo, DateTimeOffset.UtcNow, ct);
            return Results.Json(r.Corpo, statusCode: r.Status);
        });
    }

    private static string? Cab(HttpRequest req, string nome) => req.Headers.TryGetValue(nome, out var v) ? v.ToString() : null;

    private static string? Bearer(HttpRequest req)
    {
        var h = Cab(req, "Authorization");
        return h is not null && h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? h[7..].Trim() : null;
    }

    private static async Task<byte[]?> LerCorpoAsync(HttpRequest req, CancellationToken ct)
    {
        if (req.ContentLength > LimiteCorpo) return null;
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int lidos;
        while ((lidos = await req.Body.ReadAsync(buffer, ct)) > 0)
        {
            ms.Write(buffer, 0, lidos);
            if (ms.Length > LimiteCorpo) return null;
        }
        return ms.ToArray();
    }
}
