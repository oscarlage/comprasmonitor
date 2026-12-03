namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Credencial de acesso ao endpoint de ingestão (POST /api/ingest/comprasgov), usada pela
/// extensão de navegador para autenticar as capturas de uma empresa. O valor bruto
/// (formato "cme_{32 hex}") só existe no momento da criação — aqui só fica o hash.
/// </summary>
public sealed class ApiKey
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }

    public required string Name { get; set; }
    public required string Prefix { get; set; }
    public required string KeyHash { get; set; }

    public Guid CreatedByUserId { get; set; }
    public User? CreatedByUser { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }

    public bool IsActive => RevokedAt is null;
}
