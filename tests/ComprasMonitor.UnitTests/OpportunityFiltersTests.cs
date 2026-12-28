using System.Text.RegularExpressions;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class OpportunityFiltersTests
{
    private static readonly DateTimeOffset Agora = new(2026, 9, 24, 12, 0, 0, TimeSpan.Zero);

    private static Opportunity Opp(string id, string? objeto = null, DateTimeOffset? prazo = null, DateTimeOffset? sessao = null,
        DateTimeOffset? inicio = null, string? orgao = null) => new()
    {
        Id = Guid.NewGuid(), Portal = "fiec", Connector = "fiec.mural", ExternalId = id,
        Object = objeto, ProposalEndAt = prazo, SessionAt = sessao, ProposalStartAt = inicio, BuyerEntity = orgao,
        RawHash = "", ContentHash = ""
    };

    [Fact]
    public void ByPeriod_UsaPrazoDepoisAberturaDepoisInicio()
    {
        var dados = new[]
        {
            Opp("prazo-futuro", prazo: Agora.AddDays(1), sessao: Agora.AddDays(-10)),
            Opp("prazo-passado", prazo: Agora.AddDays(-1), sessao: Agora.AddDays(10)),
            Opp("so-sessao-futura", sessao: Agora.AddHours(2)),
            Opp("so-inicio-passado", inicio: Agora.AddDays(-3)),
            Opp("sem-data"),
        }.AsQueryable();

        Assert.Equal(["prazo-futuro", "so-sessao-futura"], dados.ByPeriod(OpportunityPeriod.Futuros, Agora).Select(o => o.ExternalId));
        Assert.Equal(["prazo-passado", "so-inicio-passado"], dados.ByPeriod(OpportunityPeriod.Historico, Agora).Select(o => o.ExternalId));
        Assert.Equal(5, dados.ByPeriod(OpportunityPeriod.Todos, Agora).Count());
    }

    [Fact]
    public void ByCertameDate_UsaSessaoDepoisPrazoEExcluiSemData()
    {
        var dados = new[]
        {
            Opp("sessao-dentro", prazo: Agora.AddDays(-30), sessao: Agora.AddDays(2)),
            Opp("sessao-fora", prazo: Agora.AddDays(2), sessao: Agora.AddDays(20)),
            Opp("so-prazo-dentro", prazo: Agora.AddDays(3)),
            Opp("no-limite-final", sessao: Agora.AddDays(5)),
            Opp("sem-data", inicio: Agora.AddDays(2)),
        }.AsQueryable();

        var resultado = dados.ByCertameDate(Agora, Agora.AddDays(5)).Select(o => o.ExternalId);

        Assert.Equal(["sessao-dentro", "so-prazo-dentro"], resultado);
        Assert.Equal(5, dados.ByCertameDate(null, null).Count());
    }

    [Fact]
    public void BySearch_IgnoraAcentoECaixaEExigeTodosOsTermos()
    {
        var dados = new[]
        {
            Opp("1", objeto: "Aquisição de CÂMERAS IP e switch gerenciável"),
            Opp("2", objeto: "Aquisição de camera fotográfica"),
            Opp("3", objeto: "Serviço de limpeza", orgao: "SESI Câmara Setorial"),
            Opp("4", objeto: null),
        }.AsQueryable();

        Assert.Equal(["1", "2"], dados.BySearch("camera").Select(o => o.ExternalId));
        Assert.Equal(["1"], dados.BySearch("  câmeras   SWITCH ").Select(o => o.ExternalId));
        Assert.Equal(["3"], dados.BySearch("camara").Select(o => o.ExternalId));
        Assert.Equal(4, dados.BySearch("   ").Count());
    }

    [Fact]
    public void ByKeywordHit_LigadoMostraSoQuemTemPalavraEncontrada()
    {
        var comHit = Opp("com-hit");
        comHit.KeywordHits.Add(new OpportunityKeywordHit { Id = Guid.NewGuid(), OpportunityId = comHit.Id, Keyword = "switch", NormalizedKeyword = "switch" });
        var dados = new[] { comHit, Opp("sem-hit") }.AsQueryable();

        Assert.Equal(["com-hit"], dados.ByKeywordHit(true).Select(o => o.ExternalId));
        Assert.Equal(2, dados.ByKeywordHit(false).Count());
    }

    [Fact]
    public void PorUf_OrdemAlfabetica_SemUfPorUltimo_MantendoAOrdemInterna()
    {
        Opportunity ComUf(string id, string? uf) { var o = Opp(id); o.Uf = uf; return o; }

        var grupos = OpportunityFilters.PorUf(
            [ComUf("1", null), ComUf("2", "SP"), ComUf("3", "BA"), ComUf("4", "SP"), ComUf("5", " ")]).ToList();

        Assert.Equal(["BA", "SP", "Sem UF informada"], grupos.Select(g => g.Titulo));
        Assert.Equal(["2", "4"], grupos[1].Itens.Select(o => o.ExternalId));
        Assert.Equal(["1", "5"], grupos[2].Itens.Select(o => o.ExternalId));
    }

    [Theory]
    [InlineData("wi-fi", "Rede WI-FI corporativa")]
    [InlineData("c++", "curso de C++")]
    [InlineData("001/2026", "Processo 001/2026")]
    public void AccentInsensitivePattern_EscapaCaracteresEspeciais(string termo, string texto)
    {
        Assert.Matches(new Regex(OpportunityFilters.AccentInsensitivePattern(termo), RegexOptions.IgnoreCase), texto);
    }
}
