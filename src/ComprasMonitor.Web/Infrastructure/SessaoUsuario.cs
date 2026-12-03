using System.Security.Claims;
using ComprasMonitor.Domain.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>Abre a sessão (cookie) do usuário — a mesma para login com senha e pelo AuthCore.</summary>
public static class SessaoUsuario
{
    public static Task EntrarAsync(HttpContext http, User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Name),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(AppClaimTypes.CompanyId, user.CompanyId.ToString()),
        };
        AuthenticationProperties? props = null;
        if (user.ExpiresAt is { } expira)
        {
            claims.Add(new(AppClaimTypes.TrialExpiresAt, expira.ToString("O")));
            props = new AuthenticationProperties { IsPersistent = true, ExpiresUtc = expira, AllowRefresh = false };
        }
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), props);
    }
}
