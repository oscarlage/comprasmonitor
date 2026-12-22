using ComprasMonitor.Web.Infrastructure;

namespace ComprasMonitor.UnitTests;

public class MensagensPorDiaTests
{
    private static DateTime Utc(int dia, int hora, int minuto = 0) => new(2026, 12, dia, hora, minuto, 0, DateTimeKind.Utc);

    [Fact]
    public void Dia_UsaCalendarioDeBrasilia()
    {
        // 14/12 às 23:30 em Brasília = 15/12 02:30 UTC: continua sendo o dia 14.
        Assert.Equal(new DateOnly(2026, 12, 14), MensagensPorDia.Dia(Utc(15, 2, 30)));
        Assert.Equal(new DateOnly(2026, 12, 15), MensagensPorDia.Dia(Utc(15, 3, 0)));
    }

    [Fact]
    public void Paginar_AgrupaPorDia_MaisRecentePrimeiro_ComIntervaloUtcDosDias()
    {
        var horarios = new[] { Utc(14, 13), Utc(14, 16), Utc(15, 2, 30), Utc(15, 12), Utc(18, 10) };

        var pagina = MensagensPorDia.Paginar(horarios, 1);

        Assert.Equal(
            [new DiaMensagens(new DateOnly(2026, 12, 18), 1), new DiaMensagens(new DateOnly(2026, 12, 15), 1), new DiaMensagens(new DateOnly(2026, 12, 14), 3)],
            pagina.Dias);
        Assert.Equal(1, pagina.TotalPaginas);
        // De 14/12 00:00 a 19/12 00:00 em Brasília (UTC-3).
        Assert.Equal(Utc(14, 3), pagina.InicioUtc);
        Assert.Equal(Utc(19, 3), pagina.FimUtc);
        Assert.All(horarios, h => Assert.InRange(h, pagina.InicioUtc, pagina.FimUtc.AddTicks(-1)));
    }

    [Fact]
    public void Paginar_DiasInteirosPorPagina_ELimitaPagina()
    {
        var horarios = Enumerable.Range(1, 10).SelectMany(d => new[] { Utc(d, 12), Utc(d, 13) }).ToList();

        var primeira = MensagensPorDia.Paginar(horarios, 1, diasPorPagina: 7);
        var segunda = MensagensPorDia.Paginar(horarios, 2, diasPorPagina: 7);
        var alemDoFim = MensagensPorDia.Paginar(horarios, 99, diasPorPagina: 7);

        Assert.Equal(2, primeira.TotalPaginas);
        Assert.Equal(7, primeira.Dias.Count);
        Assert.Equal(new DateOnly(2026, 12, 10), primeira.Dias[0].Dia);
        Assert.Equal(3, segunda.Dias.Count);
        Assert.Equal(new DateOnly(2026, 12, 1), segunda.Dias[^1].Dia);
        Assert.All(primeira.Dias.Concat(segunda.Dias), d => Assert.Equal(2, d.Quantidade));
        Assert.Equal(2, alemDoFim.Pagina);
    }

    [Fact]
    public void Paginar_SemMensagens_UmaPaginaVazia()
    {
        var pagina = MensagensPorDia.Paginar([], 1);
        Assert.Empty(pagina.Dias);
        Assert.Equal(1, pagina.TotalPaginas);
    }
}
