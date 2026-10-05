using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Account;

[AllowAnonymous]
public class LoginModel(ComprasMonitorDbContext db) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public void OnGet(string? email)
    {
        if (!string.IsNullOrWhiteSpace(email))
            Input.Email = email;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        var email = Input.Email.Trim().ToLowerInvariant();

        // Login precisa localizar o usuário pelo e-mail antes de saber a empresa —
        // caminho autorizado a usar IgnoreQueryFilters() (ver ComprasMonitorDbContext).
        var user = await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Email == email);

        var invalidCredentialsMessage = "E-mail ou senha inválidos.";

        if (user is null || !user.Active || user.ExpiresAt < DateTimeOffset.UtcNow)
        {
            ModelState.AddModelError(string.Empty, invalidCredentialsMessage);
            return Page();
        }

        var result = new PasswordHasher<User>().VerifyHashedPassword(user, user.PasswordHash, Input.Password);
        if (result == PasswordVerificationResult.Failed)
        {
            ModelState.AddModelError(string.Empty, invalidCredentialsMessage);
            return Page();
        }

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
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), props);

        return user.ExpiresAt is null ? RedirectToPage("/Processos/Index") : RedirectToPage("/Dashboard/Index");
    }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Informe seu e-mail.")]
        [EmailAddress(ErrorMessage = "E-mail inválido.")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe sua senha.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;
    }
}
