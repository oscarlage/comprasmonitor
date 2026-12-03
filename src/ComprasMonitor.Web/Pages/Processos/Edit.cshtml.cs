using System.ComponentModel.DataAnnotations;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Connectors;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Processos;

public class EditModel(
    ComprasMonitorDbContext db, PncpImportService pncpImportService, ComprasApiSyncService apiSync,
    ILogger<EditModel> logger) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty]
    public string? PncpIdOuLink { get; set; }

    public Guid Id { get; set; }
    public string? ComprasGovId { get; set; }
    public string? PncpId { get; set; }
    public string? StatusMessage { get; set; }
    public bool StatusIsError { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        var processo = await db.Processes.FirstOrDefaultAsync(p => p.Id == id);
        if (processo is null)
            return NotFound();

        Id = processo.Id;
        ComprasGovId = processo.ComprasGovId;
        PncpId = processo.PncpId;
        Input = new InputModel
        {
            Uasg = processo.Uasg,
            ModalidadeCodigo = processo.ModalidadeCodigo,
            Numero = processo.Numero,
            Ano = processo.Ano,
            Title = processo.Title,
            Object = processo.Object,
            OrgaoNome = processo.OrgaoNome,
            MonitoringStatus = processo.MonitoringStatus,
            MonitoringEnabled = processo.MonitoringEnabled,
            KeywordsText = string.Join('\n', processo.MonitoredKeywords),
        };
        if (TempData["PncpLinkError"] is string erro)
        {
            StatusMessage = erro;
            StatusIsError = true;
        }
        return Page();
    }

    public async Task<IActionResult> OnPostVincularPncpAsync(Guid id)
    {
        if (string.IsNullOrWhiteSpace(PncpIdOuLink))
            return RedirectToPage(new { id });

        try
        {
            await pncpImportService.LinkExistingAsync(id, PncpIdOuLink);
        }
        catch (Exception ex) when (ex is ValidationException or InvalidOperationException or HttpRequestException)
        {
            TempData["PncpLinkError"] = ex.Message;
        }
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAsync(Guid id)
    {
        var processo = await db.Processes.FirstOrDefaultAsync(p => p.Id == id);
        if (processo is null)
            return NotFound();

        Id = id;
        ComprasGovId = processo.ComprasGovId;

        if (!ModelState.IsValid)
            return Page();

        string? comprasGovId = processo.ComprasGovId;
        // Importação PNCP não possui código Compras.gov até confirmação explícita do usuário.
        // Processo vindo de conector (portal fora do Compras.gov) também não tem esse código.
        if (Input.VincularComprasGov || processo.ComprasGovId is not null
            || (processo.PncpId is null && processo.Origin != ProcessOrigin.Conector))
        {
            if (Input.VincularComprasGov && (Input.Uasg <= 0 || Input.ModalidadeCodigo <= 0 || Input.Numero <= 0))
            {
                ModelState.AddModelError(string.Empty, "Preencha UASG, modalidade e número Compras.gov válidos para confirmar o vínculo.");
                return Page();
            }
            try
            {
                comprasGovId = ComprasGovIdentifier.Build(Input.Uasg, Input.ModalidadeCodigo, Input.Numero, Input.Ano);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                ModelState.AddModelError(string.Empty, ex.Message);
                return Page();
            }

            var duplicado = await db.Processes.AnyAsync(p => p.ComprasGovId == comprasGovId && p.Id != id);
            if (duplicado)
            {
                ModelState.AddModelError(string.Empty, "Já existe outro processo cadastrado com esse identificador.");
                return Page();
            }
        }

        var idAlterado = comprasGovId is not null && comprasGovId != processo.ComprasGovId;
        processo.Uasg = Input.Uasg;
        processo.ModalidadeCodigo = Input.ModalidadeCodigo;
        processo.Numero = Input.Numero;
        processo.Ano = Input.Ano;
        processo.ComprasGovId = comprasGovId;
        processo.Title = Input.Title;
        processo.Object = Input.Object;
        processo.OrgaoNome = Input.OrgaoNome;
        processo.MonitoringStatus = Input.MonitoringStatus;
        processo.MonitoringEnabled = Input.MonitoringEnabled;
        processo.MonitoredKeywords = (Input.KeywordsText ?? string.Empty)
            .Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (idAlterado)
        {
            // Mantém a escrita dupla em ProcessSource (ver ProcessSourceUpsert) com o novo id.
            await ProcessSourceUpsert.EnsureAsync(
                db, processo.Id, processo.CompanyId, PortalIds.ComprasGov, ConnectorIds.ComprasGovBrowser,
                comprasGovId!, ConnectorCatalog.GetForPortal(PortalIds.ComprasGov).GetProcessUrl(comprasGovId!), null);
        }

        await db.SaveChangesAsync();

        // Identificador novo (ex.: modalidade corrigida) — busca itens/resultado oficial já,
        // sem esperar o ciclo de 1h. Falha aqui não desfaz a edição; o ciclo tenta de novo.
        if (idAlterado)
        {
            // Itens oficiais do identificador antigo são de outra contratação.
            await db.ItensOficiais.Where(i => i.ProcessId == id).ExecuteDeleteAsync();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
                cts.CancelAfter(TimeSpan.FromSeconds(30));
                await apiSync.SyncAsync(db, id, cts.Token);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha na sincronização oficial após edição do processo {ProcessId}", id);
            }
        }

        return RedirectToPage("Details", new { id });
    }

    public sealed class InputModel
    {
        public bool VincularComprasGov { get; set; }
        [Required]
        [Range(0, 999_999, ErrorMessage = "UASG deve ter até 6 dígitos.")]
        public int Uasg { get; set; }

        [Required]
        [Range(0, 99, ErrorMessage = "Modalidade deve ter até 2 dígitos.")]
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

        [Display(Name = "Status de monitoramento")]
        public MonitoringStatus MonitoringStatus { get; set; }

        [Display(Name = "Monitoramento ativo")]
        public bool MonitoringEnabled { get; set; }

        [Display(Name = "Palavras-chave / concorrentes a monitorar")]
        public string? KeywordsText { get; set; }
    }
}
