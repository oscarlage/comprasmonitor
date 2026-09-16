using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Agenda;

public class IndexModel(ComprasMonitorDbContext db) : PageModel
{
    public IList<AgendaItemViewModel> Itens { get; set; } = [];

    public static string TipoLabel(string tipo) => tipo switch
    {
        AgendaEventoTipos.SessionReopening => "Reabertura de sessão",
        _ => tipo,
    };

    public sealed record AgendaItemViewModel(AgendaEvento Evento, Process Processo, AgendaEvento? HorarioAnterior);

    public async Task OnGetAsync()
    {
        var limite = DateTimeOffset.UtcNow.AddHours(-24);

        // Ordena em memória (não em SQL) — ORDER BY sobre DateTimeOffset não traduz em todo
        // provider (ex. SQLite, usado nos testes); a lista aqui é sempre pequena.
        var agendados = (await db.AgendaEventos.AsNoTracking()
            .Include(e => e.Process)
            .Where(e => e.Status == AgendaEventoStatus.Agendado && e.DataHoraEvento >= limite)
            .ToListAsync())
            .OrderBy(e => e.DataHoraEvento)
            .ToList();

        if (agendados.Count == 0)
            return;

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
}
