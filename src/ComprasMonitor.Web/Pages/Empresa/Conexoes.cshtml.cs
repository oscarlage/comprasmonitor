using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ComprasMonitor.Web.Pages.Empresa;

/// <summary>Central de Conexões (versão inicial) — status agregado do Browser Connector. Ver
/// docs/ARQUITETURA_CONECTORES.md para o que ainda não é mostrado aqui e por quê.</summary>
public class ConexoesModel(ComprasMonitorDbContext db) : PageModel
{
    public ConnectorStatusViewModel Status { get; set; } = null!;

    public async Task OnGetAsync() => Status = await ConnectorStatus.ForCompanyAsync(db);
}
