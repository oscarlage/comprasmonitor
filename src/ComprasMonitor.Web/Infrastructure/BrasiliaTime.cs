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

    /// <summary>Dia (no calendário de Brasília) de um horário UTC — para agrupar por data.</summary>
    public static DateOnly Date(DateTimeOffset utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc.UtcDateTime, Zone));

    /// <summary>Converte um horário informado pelo usuário (ex.: campo datetime-local de um
    /// formulário), sempre tratado como Brasília, para UTC — para gravar no banco.</summary>
    public static DateTimeOffset ToUtc(DateTime brasiliaLocal) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(brasiliaLocal, DateTimeKind.Unspecified), Zone);
}
