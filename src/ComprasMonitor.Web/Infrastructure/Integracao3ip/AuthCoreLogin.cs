using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Integracao3ip;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ComprasMonitor.Web.Infrastructure.Integracao3ip;

/// <summary>
/// Login pelo AuthCore (docs/INTEGRATION_GUIDE.md do AuthCore), em paralelo ao login com senha
/// durante a transição. Fluxo de código: /auth/authorize → POST /api/v1/oauth/token com
/// client_secret → access_token JWT RS256 validado localmente pelo /.well-known/jwks.json (iss do
/// pacote, aud "comprasmonitor", exp). O AuthCore autentica; quem decide o acesso é o Compras
/// Monitor: só entra usuário ativo já existente aqui, achado pela identidade (sub) ou, no primeiro
/// login, pelo e-mail. Se a empresa tem tenant do AuthCore espelhado do BillingCore, o tenant_id
/// do token precisa ser o mesmo.
/// </summary>
public static class AuthCoreLogin
{
    public const string Audiencia = Protocolo3ip.Sistema;
    public const string CookieEstado = "cm_authcore_state";

    public static string UrlAutorizacao(ConfigAuthcore cfg, string redirectUri, string state) =>
        $"{cfg.Url.TrimEnd('/')}/auth/authorize?response_type=code&client_id={Uri.EscapeDataString(cfg.ClientId)}"
        + $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&state={Uri.EscapeDataString(state)}&scope={Uri.EscapeDataString("openid profile email")}";

    public static string NovoEstado() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static async Task<string> TrocarCodigoAsync(HttpClient http, ConfigAuthcore cfg, string code, string redirectUri, CancellationToken ct)
    {
        using var resp = await http.PostAsJsonAsync(cfg.Url.TrimEnd('/') + "/api/v1/oauth/token", new
        {
            grant_type = "authorization_code", code, client_id = cfg.ClientId, client_secret = cfg.ClientSecret, redirect_uri = redirectUri,
        }, ct);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"AuthCore recusou o código (HTTP {(int)resp.StatusCode}).");
        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
        return json?["access_token"]?.GetValue<string>() ?? throw new InvalidOperationException("AuthCore não devolveu access_token.");
    }

    public sealed record Identidade(string Sub, string? Email, string? Nome, string? TenantId);

    public static async Task<Identidade> ValidarAsync(string jwt, string jwksJson, ConfigAuthcore cfg, DateTimeOffset agora)
    {
        var resultado = await new JsonWebTokenHandler().ValidateTokenAsync(jwt, new TokenValidationParameters
        {
            ValidIssuer = cfg.Issuer,
            ValidAudience = Audiencia,
            IssuerSigningKeys = new JsonWebKeySet(jwksJson).GetSigningKeys(),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            LifetimeValidator = (nb, exp, _, _) => (nb is null || nb <= agora.UtcDateTime.AddMinutes(1)) && exp > agora.UtcDateTime,
        });
        if (!resultado.IsValid) throw new SecurityTokenValidationException("Token do AuthCore inválido.", resultado.Exception);

        string? Claim(string nome) => resultado.Claims.TryGetValue(nome, out var v) ? v?.ToString() : null;
        return new Identidade(Claim("sub") ?? throw new SecurityTokenValidationException("Token sem sub."),
            Claim("email")?.Trim().ToLowerInvariant(), Claim("display_name"), Claim("tenant_id"));
    }

    public enum Recusa { Nenhuma, SemUsuario, Inativo, TenantDiferente }

    /// <summary>Acha o usuário da identidade; no primeiro login grava o vínculo (sub). Contexto global
    /// (Guid.Empty): como no login com senha, a busca é antes de saber a empresa.</summary>
    public static async Task<(User? Usuario, Recusa Recusa)> ResolverAsync(ComprasMonitorDbContext db, Func<Guid, ComprasMonitorDbContext> contextoDaEmpresa,
        Identidade id, DateTimeOffset agora, CancellationToken ct)
    {
        var user = await db.Users.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(u => u.AuthcoreIdentityId == id.Sub, ct)
            ?? (id.Email is null ? null : await db.Users.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(u => u.Email == id.Email && u.AuthcoreIdentityId == null, ct));
        if (user is null) return (null, Recusa.SemUsuario);
        if (!user.Active || user.ExpiresAt < agora) return (null, Recusa.Inativo);

        var tenantEsperado = await db.AssinaturasEmpresas.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.CompanyId == user.CompanyId).Select(a => a.AuthcoreTenantId).FirstOrDefaultAsync(ct);
        if (tenantEsperado is not null && id.TenantId is not null && tenantEsperado != id.TenantId) return (null, Recusa.TenantDiferente);

        if (user.AuthcoreIdentityId is null)
        {
            // Leitura global, gravação num contexto da própria empresa (regra multi-tenant).
            await using var dbEmpresa = contextoDaEmpresa(user.CompanyId);
            await dbEmpresa.Users.Where(u => u.Id == user.Id && u.AuthcoreIdentityId == null)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.AuthcoreIdentityId, id.Sub), ct);
            user.AuthcoreIdentityId = id.Sub;
        }
        return (user, Recusa.Nenhuma);
    }

    public static void Map(WebApplication app)
    {
        var config = app.Configuration;
        var urlPublica = (config["URL_PUBLICA"] ?? "https://monitor.3ipcloud.com.br").TrimEnd('/');
        var redirectUri = urlPublica + "/signin-authcore";
        var conn = config.GetConnectionString("ComprasMonitor")!;

        async Task<ConfigAuthcore?> Cfg(IServiceProvider sp, CancellationToken ct)
        {
            await using var db = ComprasMonitorDbContextFactory.Create(conn, Guid.Empty);
            return await new Integracao3ipService(db, sp.GetRequiredService<IDataProtectionProvider>(), null).LerAsync<ConfigAuthcore>("authcore", ct);
        }

        app.MapGet("/auth/authcore", async (HttpContext http, IServiceProvider sp, CancellationToken ct) =>
        {
            var cfg = await Cfg(sp, ct);
            if (cfg is null) return Results.Redirect("/Account/Login?authcore=indisponivel");
            var state = NovoEstado();
            var protector = sp.GetRequiredService<IDataProtectionProvider>().CreateProtector(CookieEstado);
            http.Response.Cookies.Append(CookieEstado, protector.Protect(state), new CookieOptions
            {
                HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromMinutes(10), Path = "/signin-authcore",
            });
            return Results.Redirect(UrlAutorizacao(cfg, redirectUri, state));
        }).AllowAnonymous();

        app.MapGet("/signin-authcore", async (HttpContext http, IServiceProvider sp, IHttpClientFactory httpFactory,
            ILoggerFactory logs, string? code, string? state, CancellationToken ct) =>
        {
            var logger = logs.CreateLogger(typeof(AuthCoreLogin));
            var protector = sp.GetRequiredService<IDataProtectionProvider>().CreateProtector(CookieEstado);
            var cookie = http.Request.Cookies[CookieEstado];
            http.Response.Cookies.Delete(CookieEstado, new CookieOptions { Path = "/signin-authcore" });
            string? esperado = null;
            try { esperado = cookie is null ? null : protector.Unprotect(cookie); }
            catch (CryptographicException) { }
            if (code is null || state is null || esperado is null
                || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(state), System.Text.Encoding.ASCII.GetBytes(esperado)))
                return Results.Redirect("/Account/Login?authcore=sessao");

            var cfg = await Cfg(sp, ct);
            if (cfg is null) return Results.Redirect("/Account/Login?authcore=indisponivel");
            try
            {
                var client = httpFactory.CreateClient(HttpClientName);
                var token = await TrocarCodigoAsync(client, cfg, code, redirectUri, ct);
                var jwks = await client.GetStringAsync(cfg.Url.TrimEnd('/') + "/.well-known/jwks.json", ct);
                var identidade = await ValidarAsync(token, jwks, cfg, DateTimeOffset.UtcNow);

                await using var db = ComprasMonitorDbContextFactory.Create(conn, Guid.Empty);
                var (usuario, recusa) = await ResolverAsync(db, c => ComprasMonitorDbContextFactory.Create(conn, c), identidade, DateTimeOffset.UtcNow, ct);
                if (usuario is null)
                {
                    logger.LogWarning("Login AuthCore recusado: {Motivo}", recusa);
                    return Results.Redirect("/Account/Login?authcore=" + (recusa == Recusa.SemUsuario ? "sem-usuario" : "recusado"));
                }
                await SessaoUsuario.EntrarAsync(http, usuario);
                return Results.Redirect(usuario.ExpiresAt is null ? "/Processos" : "/Dashboard");
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or SecurityTokenException or TaskCanceledException)
            {
                logger.LogWarning("Login AuthCore falhou: {Tipo}", ex.GetType().Name);
                return Results.Redirect("/Account/Login?authcore=falha");
            }
        }).AllowAnonymous();
    }

    public const string HttpClientName = "authcore";
}
