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

        var formD = ReplaceInvalidSurrogates(text.Trim()).Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var c in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }

        return sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    /// <summary>Troca surrogates UTF-16 soltos por U+FFFD. Textos de portais (ex.: PNCP) às vezes
    /// trazem um caractere cortado ao meio, e string.Normalize lança ArgumentException ("String
    /// contains invalid Unicode code points") — o que derrubava o ciclo inteiro do conector.</summary>
    public static string ReplaceInvalidSurrogates(string text)
    {
        char[]? chars = null;
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            if (!char.IsSurrogate(text[i])) continue;
            chars ??= text.ToCharArray();
            chars[i] = '\uFFFD';
        }
        return chars is null ? text : new string(chars);
    }
}
