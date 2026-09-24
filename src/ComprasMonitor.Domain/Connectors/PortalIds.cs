namespace ComprasMonitor.Domain.Connectors;

/// <summary>
/// Códigos de portal conhecidos. String livre (não enum) por convenção do projeto — novos
/// portais (Licitanet, BLL, Comprasnet legado, ...) só precisam de uma nova constante aqui,
/// sem migration de schema.
/// </summary>
public static class PortalIds
{
    public const string ComprasGov = "comprasgov";
    public const string Pncp = "pncp";
    public const string Fiemg = "fiemg";
    public const string Fieb = "fieb";
}
