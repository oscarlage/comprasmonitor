using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class AnaliseOportunidadesTests
{
    private static Opportunity Opp(string id, string uf, string portal, int score, params string[] palavras)
    {
        var agora = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
        var o = new Opportunity
        {
            Id = Guid.NewGuid(), Portal = portal, Connector = portal, SourceType = OpportunitySourceType.Processo, ExternalId = id,
            Uf = uf, RelevanceScore = score, RelevanceLevel = score >= 60 ? RelevanceLevel.Alta : RelevanceLevel.Baixa,
            CapturedAt = agora, FirstSeenAt = agora, LastSeenAt = agora, UpdatedAt = agora,
        };
        foreach (var p in palavras)
            o.KeywordHits.Add(new OpportunityKeywordHit { Id = Guid.NewGuid(), OpportunityId = o.Id, Keyword = p, NormalizedKeyword = p, CreatedAt = agora });
        return o;
    }

    private static async Task<TestDbContextFactory> Banco()
    {
        var f = new TestDbContextFactory(Guid.NewGuid());
        f.Db.Opportunities.AddRange(
            Opp("1", "SP", "sesisp", 80, "Switch", "Wi-Fi"),
            Opp("2", "SP", "senaisp", 10, "Switch"),
            Opp("3", "RN", "fiern", 70),
            Opp("4", "PR", "pncp", 90, "Firewall"));
        await f.Db.SaveChangesAsync();
        return f;
    }

    [Fact]
    public async Task CruzaRegiaoPorPortalComTotais()
    {
        using var f = await Banco();
        var t = await AnaliseOportunidades.CalcularAsync(f.Db.Opportunities, f.Db.OpportunityKeywordHits, new FiltroAnalise(),
            DimensaoAnalise.Regiao, DimensaoAnalise.Portal);

        Assert.Equal(4, t.Total);
        Assert.Equal(["Sudeste", "Nordeste", "Sul"], t.Linhas);
        Assert.Equal(1, t.Celulas[("Sudeste", "sesisp")]);
        Assert.Equal(2, t.TotalLinha["Sudeste"]);
    }

    [Fact]
    public async Task TipoContaOportunidadesDistintasNosTotais()
    {
        using var f = await Banco();
        var t = await AnaliseOportunidades.CalcularAsync(f.Db.Opportunities, f.Db.OpportunityKeywordHits, new FiltroAnalise(),
            DimensaoAnalise.Tipo, DimensaoAnalise.Uf);

        Assert.Equal(3, t.Total); // a "3" não tem palavra-chave; a "1" tem duas mas conta uma vez
        Assert.Equal("Switch", t.Linhas[0]);
        Assert.Equal(2, t.Celulas[("Switch", "SP")]);
        Assert.Equal(2, t.TotalColuna["SP"]);
    }

    [Fact]
    public async Task FiltraPorRelevanciaEUf()
    {
        using var f = await Banco();
        var t = await AnaliseOportunidades.CalcularAsync(f.Db.Opportunities, f.Db.OpportunityKeywordHits,
            new FiltroAnalise(Ufs: ["SP", "RN"], RelevanciaMinima: 60), DimensaoAnalise.Uf, DimensaoAnalise.Nenhuma);

        Assert.Equal(2, t.Total);
        Assert.Equal(1, t.TotalLinha["SP"]);
    }
}
