using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ComprasMonitor.Web.Pages.Conectores;

/// <summary>Endereço antigo da lista de oportunidades dos conectores, que passou para
/// /Oportunidades. Mantido porque alertas já entregues apontam para cá.</summary>
public class OportunidadesRedirectModel : PageModel
{
    public IActionResult OnGet() => LocalRedirect("/Oportunidades" + Request.QueryString);
}
