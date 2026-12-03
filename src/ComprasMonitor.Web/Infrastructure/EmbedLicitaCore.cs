namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Permite abrir o Compras Monitor dentro do LicitaCore (menu "Ecossistema"), sem outra aba. Por que
/// CSP e não X-Frame-Options: X-Frame-Options só aceita DENY/SAMEORIGIN e o LicitaCore é outra
/// origem; <c>frame-ancestors</c> lista exatamente quem pode emoldurar e, quando presente, os
/// navegadores ignoram o X-Frame-Options (o antiforgery do ASP.NET manda SAMEORIGIN nas páginas com
/// formulário, por isso ele é suprimido em Program.cs). Fora da lista continua bloqueado
/// (clickjacking). Origens vêm de <c>Embed:Origens</c>; só https e sem caminho entram.
/// </summary>
public static class EmbedLicitaCore
{
    public const string OrigemPadrao = "https://licitacore.3ipcloud.com.br";

    public static string Politica(IEnumerable<string>? origens)
    {
        var validas = (origens ?? [])
            .Select(o => Uri.TryCreate(o?.Trim(), UriKind.Absolute, out var u) ? u : null)
            .Where(u => u is { Scheme: "https" } && u.AbsolutePath == "/" && string.IsNullOrEmpty(u.Query) && string.IsNullOrEmpty(u.UserInfo))
            .Select(u => u!.GetLeftPart(UriPartial.Authority).ToLowerInvariant())
            .Distinct();
        return string.Join(' ', new[] { "frame-ancestors 'self'" }.Concat(validas));
    }

    public static void Usar(WebApplication app)
    {
        var origens = app.Configuration.GetSection("Embed:Origens").Get<string[]>() ?? [OrigemPadrao];
        var politica = Politica(origens);
        app.Use(async (ctx, next) =>
        {
            ctx.Response.OnStarting(() =>
            {
                ctx.Response.Headers.ContentSecurityPolicy = politica;
                ctx.Response.Headers.Remove("X-Frame-Options");
                return Task.CompletedTask;
            });
            await next();
        });
    }
}
