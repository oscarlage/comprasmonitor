using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ComprasMonitor.Web.Pages;

/// <summary>
/// "/" nunca teve conteúdo próprio — era a página de boas-vindas do template padrão do
/// ASP.NET Core, nunca substituída. Redireciona para a área autenticada; como "/Dashboard" é
/// protegida (ver AuthorizeFolder em Program.cs), o próprio middleware de autenticação leva
/// quem não está logado para /Account/Login.
/// </summary>
public class IndexModel : PageModel
{
    public IActionResult OnGet() => RedirectToPage("/Dashboard/Index");
}
