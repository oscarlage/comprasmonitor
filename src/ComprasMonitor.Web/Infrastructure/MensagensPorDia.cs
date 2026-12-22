namespace ComprasMonitor.Web.Infrastructure;

/// <summary>Um dia (calendário de Brasília) da seção de mensagens, com quantas mensagens tem.</summary>
public sealed record DiaMensagens(DateOnly Dia, int Quantidade);

/// <summary>Dias de uma página da seção de mensagens e o intervalo UTC que eles cobrem.</summary>
public sealed record PaginaDias(IReadOnlyList<DiaMensagens> Dias, int Pagina, int TotalPaginas, DateTime InicioUtc, DateTime FimUtc);

/// <summary>
/// Paginação das mensagens do certame por dia, em vez de por quantidade: cada página traz
/// dias inteiros (os mais recentes primeiro), e a tela mostra cada dia numa seção recolhível.
/// Paginar por quantidade cortava o dia no meio entre duas páginas. O dia é o do calendário de
/// Brasília (o horário gravado é UTC): agrupar pela data UTC jogaria as mensagens da noite,
/// depois das 21h, no dia seguinte.
/// </summary>
public static class MensagensPorDia
{
    public const int DiasPorPagina = 7;

    public static DateOnly Dia(DateTime utc) => BrasiliaTime.Date(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)));

    /// <summary>Monta a página a partir dos horários (UTC) de todas as mensagens do filtro — só
    /// os horários, para não carregar o texto de mensagens de outras páginas.</summary>
    public static PaginaDias Paginar(IEnumerable<DateTime> horariosUtc, int pagina, int diasPorPagina = DiasPorPagina)
    {
        var dias = horariosUtc.GroupBy(Dia).Select(g => new DiaMensagens(g.Key, g.Count()))
            .OrderByDescending(d => d.Dia).ToList();
        var totalPaginas = Math.Max(1, (int)Math.Ceiling(dias.Count / (double)diasPorPagina));
        pagina = Math.Clamp(pagina, 1, totalPaginas);
        var daPagina = dias.Skip((pagina - 1) * diasPorPagina).Take(diasPorPagina).ToList();
        if (daPagina.Count == 0)
            return new PaginaDias(daPagina, pagina, totalPaginas, DateTime.MinValue, DateTime.MinValue);

        var inicio = BrasiliaTime.ToUtc(daPagina[^1].Dia.ToDateTime(TimeOnly.MinValue)).UtcDateTime;
        var fim = BrasiliaTime.ToUtc(daPagina[0].Dia.AddDays(1).ToDateTime(TimeOnly.MinValue)).UtcDateTime;
        return new PaginaDias(daPagina, pagina, totalPaginas, inicio, fim);
    }
}
