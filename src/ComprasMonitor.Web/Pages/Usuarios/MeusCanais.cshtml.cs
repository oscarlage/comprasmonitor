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
        if (Input.Tipo == NotificationChannelType.Push)
            ModelState.AddModelError(nameof(Input.Tipo), "O celular é cadastrado pelo botão \"Ativar notificações neste aparelho\".");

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

    /// <summary>
    /// Cria um alerta crítico de mentira, só para o usuário confirmar que o alerta visual/
    /// sonoro do canal Sistema está funcionando (ver seção 22 do documento de arquitetura:
    /// botão "Testar alerta"). Anexado a um processo já cadastrado para o botão "Abrir
    /// processo" do alerta ter para onde levar.
    /// </summary>
    public async Task<IActionResult> OnPostTestarAlertaAsync()
    {
        var canalSistema = await db.NotificationChannels.FirstOrDefaultAsync(
            c => c.UserId == CurrentUserId && c.Tipo == NotificationChannelType.Sistema);
        if (canalSistema is null)
        {
            StatusMessage = "Canal Sistema não encontrado para o seu usuário.";
            await CarregarAsync();
            return Page();
        }

        var processo = await db.Processes.FirstOrDefaultAsync();
        if (processo is null)
        {
            StatusMessage = "Cadastre pelo menos um processo antes de testar o alerta.";
            await CarregarAsync();
            return Page();
        }

        var alert = new Alert
        {
            Id = Guid.NewGuid(),
            CompanyId = processo.CompanyId,
            ProcessId = processo.Id,
            Evento = "teste_alerta",
            Severidade = AlertSeverity.Critico,
            Titulo = "Alerta de teste",
            Corpo = "Este é um alerta de teste — se você está vendo isto com som e a tela pulsando, o canal Sistema está funcionando. Clique em Reconhecer para fechar.",
            OrigemTipo = "teste",
            OrigemId = Guid.NewGuid(),
            DedupKey = $"teste_alerta:{Guid.NewGuid()}",
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Alerts.Add(alert);

        db.AlertDeliveries.Add(new AlertDelivery
        {
            Id = Guid.NewGuid(),
            AlertId = alert.Id,
            UserId = CurrentUserId,
            ChannelId = canalSistema.Id,
            TipoCanal = NotificationChannelType.Sistema,
            EnderecoMascarado = "",
            Status = AlertDeliveryStatus.Pendente,
            TokenReconhecimento = Guid.NewGuid().ToString("N"),
        });
        await db.SaveChangesAsync();

        StatusMessage = "Alerta de teste criado — aparece na tela em até ~5 segundos.";
        await CarregarAsync();
        return Page();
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
