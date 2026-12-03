using System.Globalization;
using System.Text.RegularExpressions;

namespace ComprasMonitor.Collector.Alerting;

public sealed record ExtractedDeadline(DateTimeOffset PrazoEm, string TrechoOriginal);

/// <summary>
/// Extrai o prazo do texto livre de uma convocação (ver módulo de alertas §7).
/// O portal não declara fuso — assume-se horário de Brasília, mesma premissa de
/// <see cref="ComprasMonitor.Domain.Entities.Message.DataHoraPortal"/>.
///
/// Regra inegociável: se não conseguir extrair, o chamador deve gravar NULL e
/// enviar o alerta assim mesmo — nunca suprimir a convocação por falha do parser.
/// </summary>
public static partial class DeadlineExtractor
{
    private static readonly TimeSpan BrasiliaOffset = TimeSpan.FromHours(-3);

    // "Prazo para encerrar o envio: 17:25:00 do dia 10/09/2026."
    [GeneratedRegex(@"prazo para encerrar o envio:\s*(?<hora>\d{2}:\d{2}:\d{2})\s*do dia\s*(?<data>\d{2}/\d{2}/\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex PrazoComHoraCompleta();

    // "às 17h do dia 10/09/2026"
    [GeneratedRegex(@"às\s*(?<hora>\d{1,2})h\s*do dia\s*(?<data>\d{2}/\d{2}/\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex PrazoComHoraSimples();

    // "até o dia 10/09/2026" — sem horário, assume-se fim do dia (23:59:59).
    [GeneratedRegex(@"até o dia\s*(?<data>\d{2}/\d{2}/\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex AteODia();

    // "encerra-se em 10/09/2026" — sem horário, assume-se fim do dia (23:59:59).
    [GeneratedRegex(@"encerra-se em\s*(?<data>\d{2}/\d{2}/\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex EncerraSeEm();

    public static ExtractedDeadline? Extract(string texto)
    {
        var match = PrazoComHoraCompleta().Match(texto);
        if (match.Success)
            return Build(match, "dd/MM/yyyy HH:mm:ss", $"{match.Groups["data"].Value} {match.Groups["hora"].Value}");

        match = PrazoComHoraSimples().Match(texto);
        if (match.Success)
        {
            var hora = int.Parse(match.Groups["hora"].Value, CultureInfo.InvariantCulture);
            return Build(match, "dd/MM/yyyy HH:mm:ss", $"{match.Groups["data"].Value} {hora:D2}:00:00");
        }

        match = AteODia().Match(texto);
        if (match.Success)
            return Build(match, "dd/MM/yyyy HH:mm:ss", $"{match.Groups["data"].Value} 23:59:59");

        match = EncerraSeEm().Match(texto);
        if (match.Success)
            return Build(match, "dd/MM/yyyy HH:mm:ss", $"{match.Groups["data"].Value} 23:59:59");

        return null;
    }

    private static ExtractedDeadline? Build(Match match, string format, string composed)
    {
        if (!DateTime.TryParseExact(composed, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return null;

        // Npgsql só aceita DateTimeOffset normalizado em UTC (offset zero) para
        // "timestamp with time zone" — o instante representado continua correto,
        // só a representação muda; a hora de Brasília fica só no TrechoOriginal.
        var prazoUtc = new DateTimeOffset(dt, BrasiliaOffset).ToUniversalTime();
        return new ExtractedDeadline(prazoUtc, match.Value);
    }
}
