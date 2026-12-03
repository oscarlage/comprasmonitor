using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Usuarios;

public class IndexModel(ComprasMonitorDbContext db) : PageModel
{
    public IList<User> Usuarios { get; set; } = [];

    public async Task OnGetAsync()
    {
        Usuarios = await db.Users.OrderBy(u => u.Name).ToListAsync();
    }
}
