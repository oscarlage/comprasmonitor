using System.ComponentModel.DataAnnotations;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Connectors;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Processos;

public class CreateModel(
    ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, ComprasApiSyncService apiSync,
    ILogger<CreateModel> logger) : PageModel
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

        string comprasGovId;
        try
        {
            comprasGovId = ComprasGovIdentifier.Build(Input.Uasg, Input.ModalidadeCodigo, Input.Numero, Input.Ano);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }

        var duplicado = await db.Processes.AnyAsync(p => p.ComprasGovId == comprasGovId);
        if (duplicado)
        {
            ModelState.AddModelError(string.Empty, "Já existe um processo cadastrado com esse identificador.");
            return Page();
        }

        var processo = new Process
        {
            Id = Guid.NewGuid(),
            CompanyId = currentCompany.CompanyId,
            Uasg = Input.Uasg,
            ModalidadeCodigo = Input.ModalidadeCodigo,
            Numero = Input.Numero,
            Ano = Input.Ano,
            ComprasGovId = comprasGovId,
            Title = Input.Title,
            Object = Input.Object,
            OrgaoNome = Input.OrgaoNome,
            Origin = ProcessOrigin.Manual,
            MonitoringStatus = MonitoringStatus.Interesse,
            MonitoringEnabled = true,
        };

        db.Processes.Add(processo);
        await ProcessSourceUpsert.EnsureAsync(
            db, processo.Id, currentCompany.CompanyId, PortalIds.ComprasGov, ConnectorIds.ComprasGovBrowser,
            comprasGovId, ConnectorCatalog.GetForPortal(PortalIds.ComprasGov).GetProcessUrl(comprasGovId), null);
        await db.SaveChangesAsync();

        // Primeira carga de itens/resultado/órgão/objeto pela API oficial já no cadastro, sem
        // esperar o ciclo de ComprasApiSyncBackgroundService (até 1h). Falha aqui não impede o
        // cadastro — o ciclo automático tenta de novo.
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            await apiSync.SyncAsync(db, processo.Id, cts.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha na sincronização inicial do processo {ProcessId} na API oficial", processo.Id);
        }

        return RedirectToPage("Details", new { id = processo.Id });
    }

    public sealed class InputModel
    {
        [Required]
        [Range(0, 999_999, ErrorMessage = "UASG deve ter até 6 dígitos.")]
        public int Uasg { get; set; }

        [Required]
        [Range(1, 99, ErrorMessage = "Selecione a modalidade (código de 1 a 99).")]
        [Display(Name = "Código da modalidade")]
        public int ModalidadeCodigo { get; set; }

        [Required]
        [Range(0, 99_999, ErrorMessage = "Número deve ter até 5 dígitos.")]
        public int Numero { get; set; }

        [Required]
        [Range(2000, 9999, ErrorMessage = "Ano inválido.")]
        public int Ano { get; set; }

        [Display(Name = "Título")]
        public string? Title { get; set; }

        [Display(Name = "Objeto")]
        public string? Object { get; set; }

        [Display(Name = "Órgão")]
        public string? OrgaoNome { get; set; }
    }
}
