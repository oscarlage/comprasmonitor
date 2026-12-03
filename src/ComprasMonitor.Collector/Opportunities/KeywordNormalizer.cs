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

    /// <summary>Troca por U+FFFD o que faz string.Normalize lançar ArgumentException ("String
    /// contains invalid Unicode code points") e derrubar o ciclo inteiro do conector: surrogates
    /// UTF-16 soltos (caractere cortado ao meio) e não-caracteres Unicode (U+FFFE/U+FFFF de
    /// cada plano e U+FDD0–U+FDEF). O PNCP traz os dois — só os surrogates eram tratados e o
    /// conector falhou em todo ciclo de 03/10 a 15/10/2026.</summary>
    public static string ReplaceInvalidSurrogates(string text)
    {
        char[]? chars = null;
        for (var i = 0; i < text.Length; i++)
        {
            int codePoint;
            var largura = 1;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                codePoint = char.ConvertToUtf32(text[i], text[i + 1]);
                largura = 2;
            }
            else if (char.IsSurrogate(text[i]))
                codePoint = -1;
            else
                codePoint = text[i];

            if (codePoint >= 0 && !IsNonCharacter(codePoint))
            {
                i += largura - 1;
                continue;
            }
            chars ??= text.ToCharArray();
            for (var j = 0; j < largura; j++)
                chars[i + j] = '�';
            i += largura - 1;
        }
        return chars is null ? text : new string(chars);
    }

    private static bool IsNonCharacter(int codePoint) =>
        (codePoint & 0xFFFE) == 0xFFFE || codePoint is >= 0xFDD0 and <= 0xFDEF;
}
