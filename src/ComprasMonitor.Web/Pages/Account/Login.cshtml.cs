using System.ComponentModel.DataAnnotations;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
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

    /// <summary>Retorno do login pelo AuthCore (/signin-authcore), em texto para o usuário.</summary>
    public string? AvisoAuthcore { get; set; }

    public void OnGet(string? email, string? authcore)
    {
        if (!string.IsNullOrWhiteSpace(email))
            Input.Email = email;
        AvisoAuthcore = authcore switch
        {
            "indisponivel" => "O login pela conta 3IPCloud ainda não está disponível. Entre com e-mail e senha.",
            "sessao" => "A tentativa de login expirou. Tente de novo.",
            "sem-usuario" => "Sua conta 3IPCloud não tem acesso a este Compras Monitor. Peça ao administrador da sua empresa para cadastrar seu e-mail.",
            "recusado" => "Acesso não permitido para esta conta.",
            "falha" => "Não foi possível concluir o login pela conta 3IPCloud. Tente de novo ou entre com e-mail e senha.",
            _ => null
        };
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

        await SessaoUsuario.EntrarAsync(HttpContext, user);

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
