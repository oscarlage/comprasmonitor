namespace ComprasMonitor.Collector;

/// <summary>
/// Versão do parser gravada em cada registro normalizado (ApiRequest, ProcessItem,
/// Proposal...). Incrementar sempre que a lógica de mapeamento do JSON bruto mudar,
/// para permitir reprocessar dados antigos com a versão certa.
/// </summary>
public static class ParserVersion
{
    public const string Current = "1.0.0";
}
