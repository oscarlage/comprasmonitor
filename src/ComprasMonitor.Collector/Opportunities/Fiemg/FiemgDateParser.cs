using System.Text.RegularExpressions;

namespace ComprasMonitor.Collector.Opportunities.Fiemg;

/// <summary>Parseia o formato de data ASP.NET AJAX "/Date(ms)/" devolvido pelo ASMX da FIEMG.
/// O portal usa esse sentinela para "sem data" — tratado como null.</summary>
public static partial class FiemgDateParser
{
    [GeneratedRegex(@"^/Date\((-?\d+)\)/$")]
    private static partial Regex AspNetDatePattern();

    public static DateTimeOffset? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var match = AspNetDatePattern().Match(value.Trim());
        if (!match.Success || !long.TryParse(match.Groups[1].Value, out var ms))
            return null;

        var result = DateTimeOffset.FromUnixTimeMilliseconds(ms);
        // Sentinela de "sem data" (equivalente a DateTime.MinValue do .NET serializado).
        return result.Year <= 1 ? null : result;
    }
}
