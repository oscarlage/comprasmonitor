namespace ComprasMonitor.Web.Infrastructure;

/// <summary>Formatação única de horário em America/Sao_Paulo — todo horário armazenado no
/// banco é UTC; a UI sempre mostra Brasília.</summary>
public static class BrasiliaTime
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    public static string Format(DateTime utc, string format = "dd/MM/yyyy HH:mm") =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone).ToString(format);

    public static string Format(DateTimeOffset utc, string format = "dd/MM/yyyy HH:mm") =>
        Format(utc.UtcDateTime, format);
}
