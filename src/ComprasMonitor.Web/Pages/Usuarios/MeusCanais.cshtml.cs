using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Usuarios;

/// <summary>
/// Autogerenciada pelo próprio usuário logado (não é tela de admin sobre outro usuário).
/// Sistema (in-app) é criado automaticamente para todo usuário — ver Signup/Usuarios/Create
/// e a migration AddCompanyAliasesAndSistemaChannel (backfill) — e é o único canal com
/// envio real hoje. Email/WhatsApp/Telegram salvam o endereço mas nunca são marcados
/// Verificado de verdade, porque não há envio real configurado ainda.
/// </summary>
public class MeusCanaisModel(ComprasMonitorDbContext db) : PageModel
{
    public IList<NotificationChannel> Canais { get; set; } = [];
    public string? StatusMessage { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public async Task OnGetAsync() => await CarregarAsync();

    public async Task<IActionResult> OnPostAdicionarAsync()
    {
        if (Input.Tipo == NotificationChannelType.Sistema)
            ModelState.AddModelError(nameof(Input.Tipo), "O canal Sistema já é criado automaticamente.");

        if (!ModelState.IsValid)
        {
            await CarregarAsync();
            return Page();
        }

        db.NotificationChannels.Add(new NotificationChannel
        {
            Id = Guid.NewGuid(),
            UserId = CurrentUserId,
            Tipo = Input.Tipo,
            Endereco = Input.Endereco.Trim(),
            Verificado = false,
            Ativo = true,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAlternarAtivoAsync(Guid id)
    {
        var canal = await db.NotificationChannels.FirstOrDefaultAsync(c => c.Id == id && c.UserId == CurrentUserId);
        if (canal is not null)
        {
            canal.Ativo = !canal.Ativo;
            await db.SaveChangesAsync();
        }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoverAsync(Guid id)
    {
        var canal = await db.NotificationChannels.FirstOrDefaultAsync(c => c.Id == id && c.UserId == CurrentUserId);
        if (canal is not null && canal.Tipo != NotificationChannelType.Sistema)
        {
            db.NotificationChannels.Remove(canal);
            await db.SaveChangesAsync();
        }
        return RedirectToPage();
    }

    private async Task CarregarAsync() =>
        Canais = await db.NotificationChannels.Where(c => c.UserId == CurrentUserId)
            .OrderBy(c => c.Tipo).ToListAsync();

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Escolha o tipo de canal.")]
        public NotificationChannelType Tipo { get; set; } = NotificationChannelType.Email;

        [Required(ErrorMessage = "Informe o endereço (e-mail, telefone ou @usuario do Telegram).")]
        [Display(Name = "Endereço")]
        public string Endereco { get; set; } = string.Empty;
    }
}
