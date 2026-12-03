using System.ComponentModel.DataAnnotations;
using ComprasMonitor.Domain;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Empresa;

public class ConfiguracoesModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var company = await db.Companies.FirstOrDefaultAsync(c => c.Id == currentCompany.CompanyId);
        if (company is null)
            return NotFound();

        Input = new InputModel
        {
            Name = company.Name,
            Document = company.Document,
            Aliases = string.Join('\n', company.Aliases),
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var company = await db.Companies.FirstOrDefaultAsync(c => c.Id == currentCompany.CompanyId);
        if (company is null)
            return NotFound();

        if (!ModelState.IsValid)
            return Page();

        var document = new string(Input.Document.Where(char.IsDigit).ToArray());
        if (document.Length is not (11 or 14))
        {
            ModelState.AddModelError(nameof(Input.Document), "Informe um CNPJ (14 dígitos) ou CPF (11 dígitos) válido.");
            return Page();
        }

        var documentInUse = await db.Companies.AnyAsync(c => c.Document == document && c.Id != company.Id);
        if (documentInUse)
        {
            ModelState.AddModelError(nameof(Input.Document), "Já existe outra empresa cadastrada com esse documento.");
            return Page();
        }

        company.Name = Input.Name.Trim();
        company.Document = document;
        company.Aliases = (Input.Aliases ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
        await db.SaveChangesAsync();

        StatusMessage = "Dados da empresa atualizados com sucesso.";
        return Page();
    }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Informe o nome da empresa.")]
        [Display(Name = "Nome da empresa")]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Informe o CNPJ.")]
        [Display(Name = "CNPJ")]
        public string Document { get; set; } = string.Empty;

        [Display(Name = "Aliases (um por linha)")]
        public string? Aliases { get; set; }
    }
}
