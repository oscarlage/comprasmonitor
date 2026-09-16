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
public class SignupModel(ComprasMonitorDbContext db) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        var document = new string(Input.CompanyDocument.Where(char.IsDigit).ToArray());
        if (document.Length is not (11 or 14))
        {
            ModelState.AddModelError(nameof(Input.CompanyDocument), "Informe um CNPJ (14 dígitos) ou CPF (11 dígitos) válido.");
            return Page();
        }

        var email = Input.Email.Trim().ToLowerInvariant();

        var documentInUse = await db.Companies.AnyAsync(c => c.Document == document);
        if (documentInUse)
        {
            ModelState.AddModelError(nameof(Input.CompanyDocument), "Já existe uma empresa cadastrada com esse documento.");
            return Page();
        }

        var emailInUse = await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == email);
        if (emailInUse)
        {
            ModelState.AddModelError(nameof(Input.Email), "Já existe um usuário cadastrado com esse e-mail.");
            return Page();
        }

        var company = new Company
        {
            Id = Guid.NewGuid(),
            Name = Input.CompanyName.Trim(),
            Document = document,
        };

        var user = new User
        {
            Id = Guid.NewGuid(),
            CompanyId = company.Id,
            Name = Input.UserName.Trim(),
            Email = email,
            PasswordHash = string.Empty,
            Role = UserRole.Admin,
            Active = true,
            // Quem cria a empresa começa como gerente comercial — pode ser
            // reatribuído depois pela tela de usuários (ainda não construída).
            GerenteComercial = true,
        };
        user.PasswordHash = new PasswordHasher<User>().HashPassword(user, Input.Password);

        db.Companies.Add(company);
        db.Users.Add(user);

        db.NotificationChannels.Add(new NotificationChannel
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Tipo = NotificationChannelType.Sistema,
            Endereco = "",
            Verificado = true,
            Ativo = true,
            CreatedAt = DateTimeOffset.UtcNow,
        });

        foreach (var rule in DefaultAlertRules.Catalog)
        {
            db.AlertRules.Add(new AlertRule
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                Evento = rule.Evento,
                Severidade = rule.Severidade,
                NotificarVendedor = rule.NotificarVendedor,
                NotificarGerente = rule.NotificarGerente,
                Canais = rule.Canais,
                IgnoraSilencio = rule.IgnoraSilencio,
            });
        }

        await db.SaveChangesAsync();

        await SignInAsync(user);

        return RedirectToPage("/Processos/Index");
    }

    private async Task SignInAsync(User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Name),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(AppClaimTypes.CompanyId, user.CompanyId.ToString()),
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Informe o nome da empresa.")]
        [Display(Name = "Nome da empresa")]
        public string CompanyName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe o CNPJ.")]
        [Display(Name = "CNPJ")]
        public string CompanyDocument { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe seu nome.")]
        [Display(Name = "Seu nome")]
        public string UserName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe seu e-mail.")]
        [EmailAddress(ErrorMessage = "E-mail inválido.")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe uma senha.")]
        [MinLength(8, ErrorMessage = "A senha deve ter pelo menos 8 caracteres.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;
    }
}
