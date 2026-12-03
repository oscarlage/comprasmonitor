using System.ComponentModel.DataAnnotations;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Usuarios;

public class EditModel(ComprasMonitorDbContext db) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public Guid Id { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        var usuario = await db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (usuario is null)
            return NotFound();

        Id = usuario.Id;
        Input = new InputModel
        {
            Name = usuario.Name,
            Telefones = string.Join(", ", usuario.Telefones),
            Role = usuario.Role,
            GerenteComercial = usuario.GerenteComercial,
            Active = usuario.Active,
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id)
    {
        var usuario = await db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (usuario is null)
            return NotFound();

        Id = id;

        if (!ModelState.IsValid)
            return Page();

        usuario.Name = Input.Name.Trim();
        usuario.Telefones = (Input.Telefones ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
        usuario.Role = Input.Role;
        usuario.GerenteComercial = Input.GerenteComercial;
        usuario.Active = Input.Active;

        await db.SaveChangesAsync();

        return RedirectToPage("Index");
    }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Informe o nome.")]
        public string Name { get; set; } = string.Empty;

        [Display(Name = "Telefone(s)")]
        public string? Telefones { get; set; }

        public UserRole Role { get; set; }

        [Display(Name = "Gerente comercial")]
        public bool GerenteComercial { get; set; }

        public bool Active { get; set; }
    }
}
