using System.ComponentModel.DataAnnotations;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Processos;

public class EditModel(ComprasMonitorDbContext db) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public Guid Id { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        var processo = await db.Processes.FirstOrDefaultAsync(p => p.Id == id);
        if (processo is null)
            return NotFound();

        Id = processo.Id;
        Input = new InputModel
        {
            Title = processo.Title,
            Object = processo.Object,
            OrgaoNome = processo.OrgaoNome,
            MonitoringStatus = processo.MonitoringStatus,
            MonitoringEnabled = processo.MonitoringEnabled,
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id)
    {
        var processo = await db.Processes.FirstOrDefaultAsync(p => p.Id == id);
        if (processo is null)
            return NotFound();

        Id = id;

        if (!ModelState.IsValid)
            return Page();

        processo.Title = Input.Title;
        processo.Object = Input.Object;
        processo.OrgaoNome = Input.OrgaoNome;
        processo.MonitoringStatus = Input.MonitoringStatus;
        processo.MonitoringEnabled = Input.MonitoringEnabled;

        await db.SaveChangesAsync();

        return RedirectToPage("Details", new { id });
    }

    public sealed class InputModel
    {
        [Display(Name = "Título")]
        public string? Title { get; set; }

        [Display(Name = "Objeto")]
        public string? Object { get; set; }

        [Display(Name = "Órgão")]
        public string? OrgaoNome { get; set; }

        [Display(Name = "Status de monitoramento")]
        public MonitoringStatus MonitoringStatus { get; set; }

        [Display(Name = "Monitoramento ativo")]
        public bool MonitoringEnabled { get; set; }
    }
}
