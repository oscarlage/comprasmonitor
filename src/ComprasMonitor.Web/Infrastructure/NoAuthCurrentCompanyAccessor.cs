using ComprasMonitor.Domain;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Placeholder até existir autenticação real: sempre resolve para "nenhuma empresa",
/// então os query filters de <see cref="ComprasMonitor.Persistence.ComprasMonitorDbContext"/>
/// não vazam dado nenhum. Precisa ser substituído por uma implementação que lê o
/// company_id da sessão autenticada antes de expor qualquer dado real.
/// </summary>
public sealed class NoAuthCurrentCompanyAccessor : ICurrentCompanyAccessor
{
    public Guid CompanyId => Guid.Empty;
}
