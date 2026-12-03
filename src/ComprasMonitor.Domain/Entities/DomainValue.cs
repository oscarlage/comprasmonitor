namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Tabela de domínio alimentada por observação — traduz códigos brutos do portal
/// (situacao, fase, categoria, tipoRemetente, ...) em rótulos legíveis. Nunca vira
/// enum rígido no código: código desconhecido é gravado e exibido, não quebra.
/// </summary>
public sealed class DomainValue
{
    public Guid Id { get; set; }

    public required string Provider { get; set; }
    public required string FieldName { get; set; }
    public required string Code { get; set; }
    public string? Label { get; set; }
    public string? Description { get; set; }

    public bool Confirmed { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
}
