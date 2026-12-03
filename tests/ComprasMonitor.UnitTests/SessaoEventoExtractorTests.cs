using ComprasMonitor.Collector.Alerting;

namespace ComprasMonitor.UnitTests;

public class SessaoEventoExtractorTests
{
    // Segunda-feira, 14/09/2026 10:00 em Brasília = 13:00 UTC.
    private static readonly DateTimeOffset Referencia = new(2026, 9, 14, 13, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DataAbsolutaComAno_IsExtracted()
    {
        var resultado = SessaoEventoExtractor.ExtractReaberturaSessao(
            "A sessão será reaberta em 18/09/2026 às 09:00.", Referencia);

        Assert.NotNull(resultado);
        Assert.Equal(new DateTimeOffset(2026, 9, 18, 12, 0, 0, TimeSpan.Zero), resultado.DataHoraEvento);
    }

    [Fact]
    public void DataAbsolutaSemAno_UsaAnoDaReferencia()
    {
        var resultado = SessaoEventoExtractor.ExtractReaberturaSessao(
            "Retornaremos a sessão dia 20/09 às 14h.", Referencia);

        Assert.NotNull(resultado);
        Assert.Equal(new DateTimeOffset(2026, 9, 20, 17, 0, 0, TimeSpan.Zero), resultado.DataHoraEvento);
    }

    [Fact]
    public void Amanha_UsaDiaSeguinteAoDaMensagem()
    {
        var resultado = SessaoEventoExtractor.ExtractReaberturaSessao(
            "Retomaremos a sessão amanhã às 13:30.", Referencia);

        Assert.NotNull(resultado);
        // 14/09 (referência) + 1 dia = 15/09, 13:30 Brasília = 16:30 UTC.
        Assert.Equal(new DateTimeOffset(2026, 9, 15, 16, 30, 0, TimeSpan.Zero), resultado.DataHoraEvento);
    }

    [Fact]
    public void Hoje_UsaMesmoDiaDaMensagem()
    {
        var resultado = SessaoEventoExtractor.ExtractReaberturaSessao(
            "A sessão será reaberta hoje às 15h.", Referencia);

        Assert.NotNull(resultado);
        Assert.Equal(new DateTimeOffset(2026, 9, 14, 18, 0, 0, TimeSpan.Zero), resultado.DataHoraEvento);
    }

    [Fact]
    public void EmMinutos_SomaSobreOHorarioDaMensagem()
    {
        var resultado = SessaoEventoExtractor.ExtractReaberturaSessao(
            "Em 10 minutos reabriremos a sessão.", Referencia);

        Assert.NotNull(resultado);
        Assert.Equal(Referencia.AddMinutes(10), resultado.DataHoraEvento);
    }

    [Fact]
    public void SoHorario_SemHojeOuAmanha_AssumeODiaDaMensagem()
    {
        var resultado = SessaoEventoExtractor.ExtractReaberturaSessao(
            "A sessão será retomada às 15:00.", Referencia);

        Assert.NotNull(resultado);
        Assert.Equal(new DateTimeOffset(2026, 9, 14, 18, 0, 0, TimeSpan.Zero), resultado.DataHoraEvento);
    }

    [Fact]
    public void SemGatilho_RetornaNull()
    {
        var resultado = SessaoEventoExtractor.ExtractReaberturaSessao(
            "A proposta vence em 10/09/2026 às 17:00.", Referencia);

        Assert.Null(resultado);
    }

    [Fact]
    public void GatilhoSemDataReconhecivel_RetornaNull()
    {
        var resultado = SessaoEventoExtractor.ExtractReaberturaSessao(
            "Em breve retomaremos a sessão, aguardem novo aviso.", Referencia);

        Assert.Null(resultado);
    }
}
