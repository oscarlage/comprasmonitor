using System.Globalization;
using System.Text.RegularExpressions;

namespace ComprasMonitor.Collector.Alerting;

public sealed record ExtractedEvento(DateTimeOffset DataHoraEvento, string TrechoOriginal);

/// <summary>
/// Extrai data/hora de reabertura de sessão de uma mensagem do chat. Sempre ancorado em
/// <c>referenciaUtc</c> (o horário da PRÓPRIA mensagem — <see cref="ComprasMonitor.Domain.Entities.Message.DataHoraPortal"/>),
/// nunca no relógio do servidor: "amanhã" só significa alguma coisa em relação a quando a
/// mensagem foi publicada, não a quando ela é processada.
///
/// Cobre só o caso SESSION_REOPENING (ver AgendaEventoTipos) — os demais tipos do motor de
/// eventos esperam exemplo real de texto do portal antes de ganhar extração própria.
///
/// Regra inegociável (oposta ao DeadlineExtractor): se o gatilho bate mas nenhuma data é
/// reconhecida, retorna null — não faz sentido colocar um evento sem data na agenda.
/// </summary>
public static partial class SessaoEventoExtractor
{
    private static readonly TimeZoneInfo Brasilia = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    // Stems (não a palavra completa) para cobrir conjugações/flexões: retom[ar/aremos/ada],
    // retorn[ar/aremos/o], reab[rir/riremos/erta/erto/ertura].
    [GeneratedRegex(@"(retom|retorn|reab).{0,30}?sess[ãa]o|sess[ãa]o.{0,30}?(retom|retorn|reab)", RegexOptions.IgnoreCase)]
    private static partial Regex Gatilho();

    // "dia 18/09/2026 às 09:00" ou "18/09/2026, 13:30" ou "18/09/2026 as 13h"
    [GeneratedRegex(@"(?<data>\d{2}/\d{2}/\d{4})[,\s]+(?:às?|as)?\s*(?<hora>\d{1,2})(?::(?<min>\d{2}))?h?", RegexOptions.IgnoreCase)]
    private static partial Regex DataAbsolutaComAno();

    // "dia 20/09 às 14h" — sem ano
    [GeneratedRegex(@"(?<dia>\d{2})/(?<mes>\d{2})(?!/\d)[,\s]+(?:às?|as)?\s*(?<hora>\d{1,2})(?::(?<min>\d{2}))?h?", RegexOptions.IgnoreCase)]
    private static partial Regex DataAbsolutaSemAno();

    // "amanhã às 13:30" / "amanha as 13h"
    [GeneratedRegex(@"amanh[ãa]\s*,?\s*(?:às?|as)?\s*(?<hora>\d{1,2})(?::(?<min>\d{2}))?h?", RegexOptions.IgnoreCase)]
    private static partial Regex Amanha();

    // "hoje às 15h"
    [GeneratedRegex(@"\bhoje\s*,?\s*(?:às?|as)?\s*(?<hora>\d{1,2})(?::(?<min>\d{2}))?h?", RegexOptions.IgnoreCase)]
    private static partial Regex Hoje();

    // "em 10 minutos"
    [GeneratedRegex(@"em\s+(?<qtd>\d{1,3})\s+minutos?", RegexOptions.IgnoreCase)]
    private static partial Regex EmMinutos();

    // "às 15:00" sem "hoje"/"amanhã"/data — comum em mensagens de reagendamento no mesmo dia
    // ("A sessão será retomada às 15:00."). Assume o dia da própria mensagem; é a checagem
    // mais genérica, por isso fica por último.
    [GeneratedRegex(@"\bàs?\s*(?<hora>\d{1,2})(?::(?<min>\d{2}))?h?\b", RegexOptions.IgnoreCase)]
    private static partial Regex SoHorario();

    public static ExtractedEvento? ExtractReaberturaSessao(string texto, DateTimeOffset referenciaUtc)
    {
        if (!Gatilho().IsMatch(texto))
            return null;

        var referenciaBrasilia = TimeZoneInfo.ConvertTime(referenciaUtc, Brasilia);

        var match = DataAbsolutaComAno().Match(texto);
        if (match.Success)
        {
            var data = DateTime.ParseExact(match.Groups["data"].Value, "dd/MM/yyyy", CultureInfo.InvariantCulture);
            return Build(match.Value, data.Year, data.Month, data.Day, HoraDe(match));
        }

        match = DataAbsolutaSemAno().Match(texto);
        if (match.Success)
        {
            var dia = int.Parse(match.Groups["dia"].Value, CultureInfo.InvariantCulture);
            var mes = int.Parse(match.Groups["mes"].Value, CultureInfo.InvariantCulture);
            return Build(match.Value, referenciaBrasilia.Year, mes, dia, HoraDe(match));
        }

        match = Amanha().Match(texto);
        if (match.Success)
        {
            var amanha = referenciaBrasilia.AddDays(1);
            return Build(match.Value, amanha.Year, amanha.Month, amanha.Day, HoraDe(match));
        }

        match = Hoje().Match(texto);
        if (match.Success)
            return Build(match.Value, referenciaBrasilia.Year, referenciaBrasilia.Month, referenciaBrasilia.Day, HoraDe(match));

        match = EmMinutos().Match(texto);
        if (match.Success)
        {
            var minutos = int.Parse(match.Groups["qtd"].Value, CultureInfo.InvariantCulture);
            return new ExtractedEvento(referenciaUtc.AddMinutes(minutos), match.Value);
        }

        match = SoHorario().Match(texto);
        if (match.Success)
            return Build(match.Value, referenciaBrasilia.Year, referenciaBrasilia.Month, referenciaBrasilia.Day, HoraDe(match));

        return null;
    }

    private static (int Hora, int Minuto) HoraDe(Match match) => (
        int.Parse(match.Groups["hora"].Value, CultureInfo.InvariantCulture),
        match.Groups["min"].Success ? int.Parse(match.Groups["min"].Value, CultureInfo.InvariantCulture) : 0);

    private static ExtractedEvento? Build(string trecho, int ano, int mes, int dia, (int Hora, int Minuto) hora)
    {
        if (hora.Hora is < 0 or > 23 || hora.Minuto is < 0 or > 59)
            return null;
        try
        {
            var local = new DateTime(ano, mes, dia, hora.Hora, hora.Minuto, 0, DateTimeKind.Unspecified);
            var comOffset = new DateTimeOffset(local, Brasilia.GetUtcOffset(local));
            return new ExtractedEvento(comOffset.ToUniversalTime(), trecho);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
