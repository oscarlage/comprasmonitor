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
    public const string Fiemt = "fiemt";
    public const string Fiec = "fiec";
    public const string Findes = "findes";
    public const string Firjan = "firjan";
    public const string Fieg = "fieg";
    public const string Fiepi = "fiepi";
    public const string Fiern = "fiern";
    public const string Fiesc = "fiesc";
    public const string Fiergs = "fiergs";
    public const string Fiems = "fiems";
    public const string Fieam = "fieam";
    public const string Fiero = "fiero";
    public const string Fieac = "fieac";
    public const string SenaiSp = "senaisp";
    public const string SesiSp = "sesisp";
}
