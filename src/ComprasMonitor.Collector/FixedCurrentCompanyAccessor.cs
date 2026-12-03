using ComprasMonitor.Domain;

namespace ComprasMonitor.Collector;

/// <summary>
/// Usado pelo coletor, que roda fora do ciclo de requisição HTTP: a empresa é conhecida
/// de antemão (a do processo sendo sincronizado), não vem de sessão nem de claim.
/// </summary>
public sealed class FixedCurrentCompanyAccessor(Guid companyId) : ICurrentCompanyAccessor
{
    public Guid CompanyId => companyId;
}
