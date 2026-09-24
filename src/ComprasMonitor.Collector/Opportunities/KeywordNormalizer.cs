using System.Globalization;
using System.Text;

namespace ComprasMonitor.Collector.Opportunities;

/// <summary>
/// Normalização usada por todo o motor de interesse comercial: case insensitive e accent
/// insensitive (Wi-Fi / WI-FI / wifi / wi-fi devem comparar igual depois de normalizados). Não
/// depende de LIKE '%termo%' cru — ver RelevanceEngine para os limites de palavra.
/// </summary>
public static class KeywordNormalizer
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var formD = text.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var c in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }

        return sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }
}
