using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class RelevanceEngineTests
{
    private static EffectiveKeyword Include(
        string keyword, KeywordMatchType matchType, int weight,
        KeywordType type = KeywordType.Include, IReadOnlyList<string>? aliases = null, bool scopeDocuments = false) => new(
        Guid.NewGuid(), keyword, KeywordNormalizer.Normalize(keyword), type, matchType, weight,
        SearchRemote: false, ClassifyLocal: true,
        ScopeObject: true, ScopeTitle: true, ScopeDescription: true, ScopeItems: true, ScopeDocuments: scopeDocuments,
        NormalizedAliases: (aliases ?? []).Select(KeywordNormalizer.Normalize).ToList());

    private static NormalizedOpportunity Opportunity(string? objeto = null, string? titulo = null, IReadOnlyList<NormalizedItem>? itens = null) => new()
    {
        Portal = "fieb",
        Connector = "fieb.processos",
        SourceType = OpportunitySourceType.Processo,
        ExternalId = "PRC1",
        Title = titulo,
        Object = objeto,
        Items = itens ?? []
    };

    [Theory]
    [InlineData("Aquisição de pontos de acesso WIFI para a unidade")]
    [InlineData("Aquisição de pontos de acesso Wi-Fi para a unidade")]
    [InlineData("Aquisição de pontos de acesso wi fi para a unidade")]
    [InlineData("Aquisição de pontos de acesso WIRELESS para a unidade")]
    public void Wifi_VariacoesDeEscritaSaoDetectadas(string objeto)
    {
        var keyword = Include("Wi-Fi", KeywordMatchType.Word, 50, aliases: ["wifi", "wi fi", "wireless", "wlan"]);
        var result = RelevanceEngine.Score(Opportunity(objeto: objeto), [keyword]);

        Assert.Equal(50, result.Score);
        Assert.Single(result.Hits);
    }

    [Theory]
    [InlineData("Contratação de Access Point para expansão de rede")]
    [InlineData("Contratação de ACCESS POINTS para expansão de rede")]
    [InlineData("Contratação de access points para expansão de rede")]
    public void AccessPoint_VariacoesDeEscritaSaoDetectadas(string objeto)
    {
        var keyword = Include("Access Point", KeywordMatchType.Phrase, 50, aliases: ["access points"]);
        var result = RelevanceEngine.Score(Opportunity(objeto: objeto), [keyword]);

        Assert.Equal(50, result.Score);
    }

    [Theory]
    [InlineData("Switch")]
    [InlineData("SWITCH")]
    [InlineData("switches")]
    [InlineData("switch PoE+")]
    public void Switch_VariacoesDeEscritaSaoDetectadas(string termo)
    {
        var keyword = Include("Switch", KeywordMatchType.Word, 50, KeywordType.Product, aliases: ["switches", "switch poe+"]);
        var result = RelevanceEngine.Score(Opportunity(objeto: $"Aquisição de {termo} de rede"), [keyword]);

        Assert.Equal(50, result.Score);
    }

    [Fact]
    public void Switch_ComExclusaoNintendoNoMesmoTrecho_NaoPontua()
    {
        var switchKeyword = Include("Switch", KeywordMatchType.Word, 50, KeywordType.Product);
        var exclude = Include("Nintendo Switch", KeywordMatchType.Phrase, 0, KeywordType.Exclude);

        var result = RelevanceEngine.Score(
            Opportunity(objeto: "Aquisição de 5 unidades de Nintendo Switch para a brinquedoteca"),
            [switchKeyword, exclude]);

        Assert.Equal(0, result.Score);
        Assert.Empty(result.Hits);
    }

    [Fact]
    public void Switch_DeRedeEmObjetoDiferente_AindaPontuaMesmoComExclusaoCadastrada()
    {
        var switchKeyword = Include("Switch", KeywordMatchType.Word, 50, KeywordType.Product);
        var exclude = Include("Nintendo Switch", KeywordMatchType.Phrase, 0, KeywordType.Exclude);

        var result = RelevanceEngine.Score(
            Opportunity(objeto: "Aquisição de switch de 48 portas PoE+ para o data center"),
            [switchKeyword, exclude]);

        Assert.Equal(50, result.Score);
    }

    [Fact]
    public void TermoGenerico_SemTermoProdutivo_MarcaComoSomenteGenerico()
    {
        var generic = Include("Material de Informática", KeywordMatchType.Phrase, 10, KeywordType.Generic,
            aliases: ["materiais de informatica"]);

        var result = RelevanceEngine.Score(
            Opportunity(objeto: "Aquisição de materiais de informática para manutenção predial"),
            [generic]);

        Assert.Equal(10, result.Score);
        Assert.True(result.HasOnlyGenericHits);
        Assert.Equal(RelevanceLevel.Baixa, result.Level);
    }

    [Fact]
    public void TermoGenerico_ComTermoDeItemProdutivo_NaoEhMaisSomenteGenerico()
    {
        var generic = Include("Material de Informática", KeywordMatchType.Phrase, 10, KeywordType.Generic,
            aliases: ["materiais de informatica"]);
        var accessPoint = Include("Access Point", KeywordMatchType.Phrase, 50, aliases: ["access points"]);

        var itens = new List<NormalizedItem> { new(1, "20 Access Points Wi-Fi 6", 20, "un") };
        var result = RelevanceEngine.Score(
            Opportunity(objeto: "Aquisição de materiais de informática", itens: itens),
            [generic, accessPoint]);

        Assert.False(result.HasOnlyGenericHits);
        Assert.Equal(60, result.Score);
        Assert.Equal(RelevanceLevel.Analisar, result.Level);
    }

    [Fact]
    public void Score_NuncaUltrapassaCem()
    {
        var keywords = new[]
        {
            Include("Wi-Fi", KeywordMatchType.Word, 50),
            Include("Access Point", KeywordMatchType.Phrase, 50),
            Include("Switch", KeywordMatchType.Word, 50, KeywordType.Product),
        };

        var result = RelevanceEngine.Score(
            Opportunity(objeto: "Aquisição de Wi-Fi, Access Point e Switch para a unidade"),
            keywords);

        Assert.Equal(100, result.Score);
        Assert.Equal(RelevanceLevel.MuitoAlta, result.Level);
    }

    [Theory]
    [InlineData(0, RelevanceLevel.Baixa)]
    [InlineData(39, RelevanceLevel.Baixa)]
    [InlineData(40, RelevanceLevel.Analisar)]
    [InlineData(69, RelevanceLevel.Analisar)]
    [InlineData(70, RelevanceLevel.Alta)]
    [InlineData(89, RelevanceLevel.Alta)]
    [InlineData(90, RelevanceLevel.MuitoAlta)]
    [InlineData(100, RelevanceLevel.MuitoAlta)]
    public void Bandas_DeRelevancia_RespeitamOsLimiares(int peso, RelevanceLevel esperado)
    {
        var keyword = Include("Termo", KeywordMatchType.Word, peso);
        var result = RelevanceEngine.Score(Opportunity(objeto: "Aquisição de Termo para a unidade"), [keyword]);

        Assert.Equal(esperado, result.Level);
    }

    [Fact]
    public void SemPalavrasCadastradas_ScoreZero()
    {
        var result = RelevanceEngine.Score(Opportunity(objeto: "Qualquer objeto"), []);

        Assert.Equal(0, result.Score);
        Assert.Equal(RelevanceLevel.Baixa, result.Level);
        Assert.Empty(result.Hits);
    }
}
