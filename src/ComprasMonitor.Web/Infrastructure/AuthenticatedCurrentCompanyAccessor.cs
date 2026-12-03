using ComprasMonitor.Domain;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Lê o company_id do claim gravado no cookie de autenticação — nunca de parâmetro
/// de URL, corpo de requisição ou qualquer entrada controlada pelo cliente.
/// Sem sessão autenticada, resolve para Guid.Empty (nenhuma empresa).
/// </summary>
public sealed class AuthenticatedCurrentCompanyAccessor(IHttpContextAccessor httpContextAccessor) : ICurrentCompanyAccessor
{
    public Guid CompanyId
    {
        get
        {
            var claim = httpContextAccessor.HttpContext?.User.FindFirst(AppClaimTypes.CompanyId)?.Value;
            return claim is not null && Guid.TryParse(claim, out var companyId) ? companyId : Guid.Empty;
        }
    }
}
