using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;

namespace ComprasMonitor.UnitTests;

public class ResumoFortesTests
{
    /// <summary>Hora de Brasília de hoje (08/10/2026) em UTC.</summary>
    private static DateTimeOffset Bsb(int hora, int minuto = 0, int dia = 8) =>
        BrasiliaTime.ToUtc(new DateTime(2026, 10, dia, hora, minuto, 0));

    [Fact]
    public void AntesDas7_NadaAFazer() =>
        Assert.Null(ResumoFortes.Devido(Bsb(6, 59), ultimoUtc: Bsb(16, 0, dia: 7)));

    [Fact]
    public void As7_ListaCompleta()
    {
        var devido = ResumoFortes.Devido(Bsb(7, 1), ultimoUtc: Bsb(16, 0, dia: 7));
        Assert.Equal((Bsb(7), true), devido);
    }

    [Fact]
    public void As12_SoNovas_DepoisDoEnvioDas7()
    {
        Assert.Null(ResumoFortes.Devido(Bsb(11, 59), ultimoUtc: Bsb(7)));
        Assert.Equal((Bsb(12), false), ResumoFortes.Devido(Bsb(12, 0), ultimoUtc: Bsb(7)));
        Assert.Equal((Bsb(16), false), ResumoFortes.Devido(Bsb(16, 30), ultimoUtc: Bsb(12)));
        Assert.Null(ResumoFortes.Devido(Bsb(23, 0), ultimoUtc: Bsb(16)));
    }

    [Fact]
    public void ServidorForaAte13h_PrimeiroDoDiaSaiCompletoNoHorarioDas12()
    {
        Assert.Equal((Bsb(12), true), ResumoFortes.Devido(Bsb(13, 0), ultimoUtc: Bsb(16, 0, dia: 7)));
        Assert.Equal((Bsb(12), true), ResumoFortes.Devido(Bsb(13, 0), ultimoUtc: null));
    }

    [Fact]
    public void Link_ApontaParaOCartaoNaAbaFortes()
    {
        var id = Guid.NewGuid();
        Assert.Equal($"https://monitor.x.com.br/Oportunidades/Fortes#opp-{id}", ResumoFortes.Link("https://monitor.x.com.br/", id));
    }

    [Fact]
    public void Montar_CompletoTrazTodas_ForaDisso_SoAsNaoEnviadas()
    {
        var now = DateTimeOffset.UtcNow;
        Opportunity Forte(string id) => new()
        {
            Id = Guid.NewGuid(), Portal = "pncp", Connector = "pncp.api", ExternalId = id, Object = $"Switches {id}",
            BuyerEntity = "Prefeitura de Teste", Uf = "SP", City = "Campinas", RelevanceScore = 80, ProposalEndAt = now.AddDays(5)
        };
        var enviada = Forte("A");
        var nova = Forte("B");
        List<Opportunity> fortes = [enviada, nova];

        var completo = ResumoFortes.Montar(fortes, new HashSet<Guid> { enviada.Id }, "https://m", completo: true, now);
        Assert.Equal([enviada.Id, nova.Id], completo!.Oportunidades);
        Assert.Contains("Prefeitura de Teste", completo.Html);
        Assert.Contains("Campinas", completo.Html);
        Assert.Contains($"https://m/Oportunidades/Fortes#opp-{nova.Id}", completo.Html);
        Assert.Equal("Oportunidades fortes: 2 a decidir (1 nova(s))", completo.Assunto);

        var soNovas = ResumoFortes.Montar(fortes, new HashSet<Guid> { enviada.Id }, "https://m", completo: false, now);
        Assert.Equal([nova.Id], soNovas!.Oportunidades);

        Assert.Null(ResumoFortes.Montar(fortes, new HashSet<Guid> { enviada.Id, nova.Id }, "https://m", completo: false, now));
        Assert.Null(ResumoFortes.Montar([], new HashSet<Guid>(), "https://m", completo: true, now));
    }
}
