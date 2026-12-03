using System.ComponentModel.DataAnnotations;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Usuarios;

public class CreateModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany) : PageModel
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

        var email = Input.Email.Trim().ToLowerInvariant();

        var emailInUse = await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == email);
        if (emailInUse)
        {
            ModelState.AddModelError(nameof(Input.Email), "Já existe um usuário cadastrado com esse e-mail.");
            return Page();
        }

        var telefones = (Input.Telefones ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();

        var user = new User
        {
            Id = Guid.NewGuid(),
            CompanyId = currentCompany.CompanyId,
            Name = Input.Name.Trim(),
            Email = email,
            PasswordHash = string.Empty,
            Role = Input.Role,
            Active = true,
            Telefones = telefones,
            GerenteComercial = Input.GerenteComercial,
        };
        user.PasswordHash = new PasswordHasher<User>().HashPassword(user, Input.Password);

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
        await db.SaveChangesAsync();

        return RedirectToPage("Index");
    }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Informe o nome.")]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe o e-mail.")]
        [EmailAddress(ErrorMessage = "E-mail inválido.")]
        public string Email { get; set; } = string.Empty;

        [Display(Name = "Telefone(s)")]
        public string? Telefones { get; set; }

        [Required(ErrorMessage = "Informe uma senha.")]
        [MinLength(8, ErrorMessage = "A senha deve ter pelo menos 8 caracteres.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        public UserRole Role { get; set; } = UserRole.Member;

        [Display(Name = "Gerente comercial")]
        public bool GerenteComercial { get; set; }
    }
}
