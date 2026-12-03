using System.Text.RegularExpressions;

namespace ComprasMonitor.Collector.Alerting;

/// <summary>
/// Detecta palavras-chave/concorrentes cadastrados livremente por processo (ver
/// Process.MonitoredKeywords) em texto de mensagens/informativos. Mesmo critério de
/// alta confiança do MencaoDetector: exige limite de palavra, nunca substring solta.
/// </summary>
public static class KeywordDetector
{
    public static IReadOnlyList<string> Detecta(string texto, IReadOnlyCollection<string> keywords)
    {
        if (keywords.Count == 0)
            return [];

        var encontradas = new List<string>();
        foreach (var keyword in keywords)
        {
            var normalizada = keyword.Trim();
            if (normalizada.Length == 0)
                continue;

            if (Regex.IsMatch(texto, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(normalizada)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase))
                encontradas.Add(normalizada);
        }

        return encontradas;
    }
}
