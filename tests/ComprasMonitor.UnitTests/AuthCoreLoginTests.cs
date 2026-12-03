using System.Security.Cryptography;
using System.Text.Json;
using ComprasMonitor.Collector.Integracao3ip;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure.Integracao3ip;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ComprasMonitor.UnitTests;

/// <summary>Login pelo AuthCore: validação local do JWT RS256 (JWKS) e mapeamento para o usuário.</summary>
public class AuthCoreLoginTests
{
    private static readonly DateTimeOffset Agora = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
    private static readonly ConfigAuthcore Cfg = new("https://auth.test", "https://auth.test", "cm-client", "segredo-0123456789abcdef");
    private readonly RsaSecurityKey _chave = new(RSA.Create(2048)) { KeyId = "k1" };

    private string Jwks() => JsonSerializer.Serialize(new { keys = new[] { JsonWebKeyConverter.ConvertFromRSASecurityKey(_chave) } },
        new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });

    private string Token(string aud = AuthCoreLogin.Audiencia, DateTimeOffset? expira = null, string? tenant = "auth-9") =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Cfg.Issuer, Audience = aud,
            IssuedAt = Agora.UtcDateTime.AddMinutes(-1), NotBefore = Agora.UtcDateTime.AddMinutes(-1),
            Expires = (expira ?? Agora.AddMinutes(15)).UtcDateTime,
            Claims = new Dictionary<string, object> { ["sub"] = "01IDENT", ["email"] = "Ana@Seger.test", ["display_name"] = "Ana", ["tenant_id"] = tenant! },
            SigningCredentials = new SigningCredentials(_chave, SecurityAlgorithms.RsaSha256),
        });

    [Fact]
    public async Task Jwt_Valido_ERecusaAudienciaOuExpirado()
    {
        var id = await AuthCoreLogin.ValidarAsync(Token(), Jwks(), Cfg, Agora);
        Assert.Equal(("01IDENT", "ana@seger.test", "auth-9"), (id.Sub, id.Email, id.TenantId));

        await Assert.ThrowsAsync<SecurityTokenValidationException>(() => AuthCoreLogin.ValidarAsync(Token(aud: "licitacore"), Jwks(), Cfg, Agora));
        await Assert.ThrowsAsync<SecurityTokenValidationException>(() => AuthCoreLogin.ValidarAsync(Token(expira: Agora.AddMinutes(-5)), Jwks(), Cfg, Agora));
        var outraChave = JsonSerializer.Serialize(new { keys = new[] { JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(RSA.Create(2048)) { KeyId = "k1" }) } });
        await Assert.ThrowsAsync<SecurityTokenValidationException>(() => AuthCoreLogin.ValidarAsync(Token(), outraChave, Cfg, Agora));
    }

    [Fact]
    public void UrlAutorizacao_LevaClientRedirectEState()
    {
        var url = AuthCoreLogin.UrlAutorizacao(Cfg, "https://monitor.test/signin-authcore", "abc");
        Assert.StartsWith("https://auth.test/auth/authorize?response_type=code&client_id=cm-client", url);
        Assert.Contains("redirect_uri=https%3A%2F%2Fmonitor.test%2Fsignin-authcore", url);
        Assert.Contains("state=abc", url);
    }

    [Fact]
    public async Task Resolver_PrimeiroLoginPorEmailGravaSub_DepoisPorSub_ERecusaTenantDiferente()
    {
        var companyId = Guid.NewGuid();
        using var f = new TestDbContextFactory(Guid.Empty);
        f.Db.Companies.Add(new Company { Id = companyId, Name = "Seger", Document = "12345678000195" });
        f.Db.Users.Add(new User { Id = Guid.NewGuid(), CompanyId = companyId, Name = "Ana", Email = "ana@seger.test", PasswordHash = "x" });
        f.Db.AssinaturasEmpresas.Add(new AssinaturaEmpresa { CompanyId = companyId, GlobalTenantId = "g1", AuthcoreTenantId = "auth-9", Status = "active" });
        await f.Db.SaveChangesAsync();

        var id = new AuthCoreLogin.Identidade("01IDENT", "ana@seger.test", "Ana", "auth-9");
        var (usuario, recusa) = await AuthCoreLogin.ResolverAsync(f.Db, c => f.NovoContexto(c), id, Agora, default);
        Assert.Equal(AuthCoreLogin.Recusa.Nenhuma, recusa);
        Assert.Equal("01IDENT", (await f.Db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync()).AuthcoreIdentityId);

        // Depois do vínculo, vale a identidade mesmo com e-mail trocado no AuthCore.
        var (porSub, _) = await AuthCoreLogin.ResolverAsync(f.Db, c => f.NovoContexto(c), id with { Email = "outro@x.test" }, Agora, default);
        Assert.Equal(usuario!.Id, porSub!.Id);

        var (_, outroTenant) = await AuthCoreLogin.ResolverAsync(f.Db, c => f.NovoContexto(c), id with { TenantId = "auth-OUTRO" }, Agora, default);
        Assert.Equal(AuthCoreLogin.Recusa.TenantDiferente, outroTenant);

        var (_, desconhecido) = await AuthCoreLogin.ResolverAsync(f.Db, c => f.NovoContexto(c), new("02X", "ninguem@x.test", null, null), Agora, default);
        Assert.Equal(AuthCoreLogin.Recusa.SemUsuario, desconhecido);
    }

    [Theory]
    [InlineData("iframe", true)]
    [InlineData("IFRAME", true)]
    [InlineData("document", false)]
    [InlineData(null, false)]
    public void EmMoldura_UsaOSecFetchDest(string? dest, bool esperado)
    {
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        if (dest is not null) http.Request.Headers["Sec-Fetch-Dest"] = dest;
        Assert.Equal(esperado, AuthCoreLogin.EmMoldura(http.Request));
    }

    [Fact]
    public void PaginaMoldura_AbreOLoginNumaJanelaDoProprioSite()
    {
        var html = AuthCoreLogin.PaginaMoldura();
        Assert.Contains("window.open('/auth/authcore?janela=true'", html);
        Assert.Contains("e.origin === location.origin", html);
        Assert.DoesNotContain("http", html.Replace("http-equiv", ""), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PaginaJanelaConcluida_AvisaSoAMesmaOrigem_EEscapaODestino()
    {
        var html = AuthCoreLogin.PaginaJanelaConcluida("/Dashboard'</script>");
        Assert.Contains("postMessage({ tipo: 'cm-login-ok' }, location.origin)", html);
        Assert.DoesNotContain("/Dashboard'</script>", html);
    }
}
