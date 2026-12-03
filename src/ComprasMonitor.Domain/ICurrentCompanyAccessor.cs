namespace ComprasMonitor.Domain;

/// <summary>
/// Única fonte permitida do company_id usado para filtrar dados. Implementado na
/// camada web a partir da sessão autenticada — nunca deve ler de parâmetro de
/// URL, corpo de requisição ou de qualquer entrada controlada pelo cliente.
/// </summary>
public interface ICurrentCompanyAccessor
{
    Guid CompanyId { get; }
}
