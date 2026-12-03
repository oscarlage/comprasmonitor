using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Agenda;

public class IndexModel(ComprasMonitorDbContext db) : PageModel
{
    public IList<AgendaItemViewModel> Itens { get; set; } = [];
    public IList<Process> ProcessosDisponiveis { get; set; } = [];
    public string? StatusMessage { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public static string TipoLabel(string tipo) => tipo switch
    {
        AgendaEventoTipos.SessionReopening => "Reabertura de sessão",
        AgendaEventoTipos.Manual => "Evento manual",
        _ => tipo,
    };

    public sealed record AgendaItemViewModel(AgendaEvento Evento, Process Processo, AgendaEvento? HorarioAnterior);

    public async Task OnGetAsync()
    {
        await CarregarAsync();
    }

    public async Task<IActionResult> OnPostCriarAsync()
    {
        if (!ModelState.IsValid)
        {
            await CarregarAsync();
            return Page();
        }

        var processo = await db.Processes.FirstOrDefaultAsync(p => p.Id == Input.ProcessId);
        if (processo is null)
        {
            ModelState.AddModelError(nameof(Input.ProcessId), "Processo não encontrado.");
            await CarregarAsync();
            return Page();
        }

        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        db.AgendaEventos.Add(new AgendaEvento
        {
            Id = Guid.NewGuid(),
            ProcessId = processo.Id,
            Tipo = AgendaEventoTipos.Manual,
            DataHoraEvento = BrasiliaTime.ToUtc(Input.DataHora),
            TrechoOriginal = Input.Descricao.Trim(),
            OrigemMensagemId = null,
            CriadoPorUserId = userId,
            Status = AgendaEventoStatus.Agendado,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();

        StatusMessage = "Evento adicionado à agenda.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCancelarAsync(Guid id)
    {
        var evento = await db.AgendaEventos.FirstOrDefaultAsync(e => e.Id == id);
        if (evento is not null && evento.Status == AgendaEventoStatus.Agendado)
        {
            evento.Status = AgendaEventoStatus.Cancelado;
            await db.SaveChangesAsync();
        }
        return RedirectToPage();
    }

    private async Task CarregarAsync()
    {
        var limite = DateTimeOffset.UtcNow.AddHours(-24);

        // Ordena em memória (não em SQL) — ORDER BY sobre DateTimeOffset não traduz em todo
        // provider (ex. SQLite, usado nos testes); a lista aqui é sempre pequena.
        var agendados = (await db.AgendaEventos.AsNoTracking()
            .Include(e => e.Process).ThenInclude(p => p!.Sources)
            .Where(e => e.Status == AgendaEventoStatus.Agendado && e.DataHoraEvento >= limite)
            .ToListAsync())
            .OrderBy(e => e.DataHoraEvento)
            .ToList();

        ProcessosDisponiveis = await db.Processes.AsNoTracking()
            .OrderBy(p => p.Title)
            .ToListAsync();

        if (agendados.Count == 0)
        {
            Itens = [];
            return;
        }

        var ids = agendados.Select(e => e.Id).ToList();
        var anteriores = await db.AgendaEventos.AsNoTracking()
            .Where(e => e.Status == AgendaEventoStatus.Reagendado && e.SubstituidoPorId != null && ids.Contains(e.SubstituidoPorId.Value))
            .ToListAsync();

        Itens = agendados
            .Select(e => new AgendaItemViewModel(
                e, e.Process!,
                anteriores.Where(a => a.SubstituidoPorId == e.Id).OrderByDescending(a => a.CreatedAt).FirstOrDefault()))
            .ToList();
    }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Escolha o processo.")]
        [Display(Name = "Processo")]
        public Guid ProcessId { get; set; }

        [Required(ErrorMessage = "Informe a data e hora.")]
        [Display(Name = "Data e hora")]
        public DateTime DataHora { get; set; }

        [Required(ErrorMessage = "Descreva o evento.")]
        [Display(Name = "Descrição")]
        public string Descricao { get; set; } = string.Empty;
    }
}
