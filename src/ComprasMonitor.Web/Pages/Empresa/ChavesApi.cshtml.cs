using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Empresa;

/// <summary>
/// Gestão das chaves usadas pela extensão de navegador (POST /api/ingest/comprasgov) —
/// ver COMPRASGOV_API_MAPEADA.md §7 e ADENDO 3: a extensão é a alternativa ao coletor
/// automatizado, permanentemente bloqueado pelo anti-automação do portal.
/// </summary>
public class ChavesApiModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany) : PageModel
{
    public List<ApiKey> Keys { get; set; } = [];

    [TempData]
    public string? NovaChaveRaw { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public async Task OnGetAsync() =>
        Keys = await db.ApiKeys.OrderByDescending(k => k.CreatedAt).ToListAsync();

    public async Task<IActionResult> OnPostGerarAsync()
    {
        if (!ModelState.IsValid)
        {
            Keys = await db.ApiKeys.OrderByDescending(k => k.CreatedAt).ToListAsync();
            return Page();
        }

        var rawKey = $"cme_{Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()}";
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

        db.ApiKeys.Add(new ApiKey
        {
            Id = Guid.NewGuid(),
            CompanyId = currentCompany.CompanyId,
            Name = Input.Name.Trim(),
            Prefix = rawKey[..12],
            KeyHash = ComprasMonitor.Collector.ComprasGovIngestion.HashApiKey(rawKey),
            CreatedByUserId = userId,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();

        NovaChaveRaw = rawKey;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRevogarAsync(Guid id)
    {
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id);
        if (key is not null && key.RevokedAt is null)
        {
            key.RevokedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        return RedirectToPage();
    }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Dê um nome para identificar essa chave.")]
        [Display(Name = "Nome (ex.: \"Extensão - notebook do Fulano\")")]
        public string Name { get; set; } = string.Empty;
    }
}
