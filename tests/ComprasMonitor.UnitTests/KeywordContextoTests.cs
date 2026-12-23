using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

/// <summary>
/// Contexto das palavras ambíguas: "Wi-Fi" é solução de rede em "access point Wi-Fi", mas não em
/// "Smart TV com Wi-Fi" ou "impressora multifuncional Wi-Fi".
/// </summary>
public class KeywordContextoTests
{
    private static ConnectorKeyword Linha(Guid empresa, string? confirma, string? descarta, bool exige = false) => new()
    {
        Id = Guid.NewGuid(), CompanyId = empresa, Keyword = "Wi-Fi", NormalizedKeyword = "wi-fi", Weight = 40,
        KeywordType = KeywordType.Technology, MatchType = KeywordMatchType.Word,
        ContextoConfirma = confirma, ContextoDescarta = descarta, ExigeContexto = exige,
        Aliases = [new ConnectorKeywordAlias { Id = Guid.NewGuid(), Alias = "wifi", NormalizedAlias = "wifi", Active = true }],
    };

    private static EffectiveKeyword WiFi(string? confirma = "access point, ponto de acesso, controladora, rede sem fio",
        string? descarta = "televisor, smart tv, impressora, câmera, notebook", bool exige = false) =>
        Assert.Single(KeywordService.Efetivas([Linha(Guid.NewGuid(), confirma, descarta, exige)]));

    private static NormalizedOpportunity Oportunidade(string? objeto, params string[] itens) => new()
    {
        Portal = "pncp", Connector = "pncp.api", SourceType = OpportunitySourceType.Processo, ExternalId = "X",
        Object = objeto, Items = itens.Select((d, i) => new NormalizedItem(i + 1, d, 1, "UN")).ToList(),
    };

    [Theory]
    [InlineData("Aquisição de Smart TV 55 polegadas com Wi-Fi")]
    [InlineData("Registro de preços de impressoras multifuncionais com wifi")]
    [InlineData("Aquisição de câmeras de segurança Wi-Fi")]
    [InlineData("Notebooks com Wi-Fi 6 e Bluetooth")]
    public void Descarte_NoMesmoTrecho_NaoPontua(string objeto)
    {
        var resultado = RelevanceEngine.Score(Oportunidade(objeto), [WiFi()]);
        Assert.Equal(0, resultado.Score);
        Assert.Empty(resultado.Hits);
    }

    [Theory]
    [InlineData("Aquisição de access points Wi-Fi 6 e controladora")]
    [InlineData("Solução de rede sem fio Wi-Fi com pontos de acesso")]
    // Objeto misto: o termo de confirmação vence o de descarte.
    [InlineData("Aquisição de notebooks e access points Wi-Fi")]
    public void Confirmacao_NoMesmoTrecho_Pontua_MesmoComDescarte(string objeto)
        => Assert.Equal(40, RelevanceEngine.Score(Oportunidade(objeto), [WiFi()]).Score);

    [Fact]
    public void SemContextoNenhum_PontuaQuandoNaoExige_ENaoPontuaQuandoExige()
    {
        const string objeto = "Contratação de solução Wi-Fi corporativa";
        Assert.Equal(40, RelevanceEngine.Score(Oportunidade(objeto), [WiFi()]).Score);
        Assert.Equal(0, RelevanceEngine.Score(Oportunidade(objeto), [WiFi(exige: true)]).Score);
    }

    [Fact]
    public void ContextoValePorTrecho_ItemDeTvNaoAnulaItemDeRede()
    {
        var oportunidade = Oportunidade("Aquisição de equipamentos diversos",
            "Smart TV 50 polegadas com Wi-Fi integrado",
            "Access point Wi-Fi 6 dual band");

        var resultado = RelevanceEngine.Score(oportunidade, [WiFi()]);

        Assert.Equal(40, resultado.Score);
        var hit = Assert.Single(resultado.Hits);
        Assert.Equal("Item 2", hit.SourceReference);
    }

    [Fact]
    public void TermoDeContexto_CasaPalavraInteira_ComPlural()
    {
        // "tv" no descarte pega o plural "tvs"; "ap" na confirmação não pega "aparelho".
        var wifi = WiFi(confirma: "ap", descarta: "tv");
        Assert.Equal(0, RelevanceEngine.Score(Oportunidade("Aquisição de TVs com Wi-Fi"), [wifi]).Score);
        Assert.Equal(40, RelevanceEngine.Score(Oportunidade("Aquisição de aparelho com Wi-Fi"), [wifi]).Score);
        Assert.Equal(40, RelevanceEngine.Score(Oportunidade("Aquisição de APs Wi-Fi e TV corporativa"), [wifi]).Score);
    }

    [Fact]
    public void SemContextoConfigurado_ComportamentoAnterior()
    {
        var wifi = WiFi(confirma: null, descarta: null);
        Assert.Equal(40, RelevanceEngine.Score(Oportunidade("Aquisição de Smart TV com Wi-Fi"), [wifi]).Score);
    }

    [Fact]
    public void UniaoEntreEmpresas_UsaCriterioMaisAmplo()
    {
        var a = Linha(Guid.NewGuid(), "access point", "televisor\nimpressora", exige: true);
        var b = Linha(Guid.NewGuid(), "controladora", "impressora", exige: false);

        var efetiva = Assert.Single(KeywordService.Efetivas([a, b]));

        Assert.Equal(["access point", "controladora"], efetiva.ContextoConfirma);
        Assert.Equal(["impressora"], efetiva.ContextoDescarta);
        Assert.False(efetiva.ExigeContexto);
    }

    [Fact]
    public void TermosContexto_SeparaPorVirgulaLinhaEPontoEVirgula_ENormaliza()
        => Assert.Equal(["camera", "smart tv", "impressora"],
            KeywordService.TermosContexto(" Câmera, Smart TV\r\nimpressora; ,CAMERA ").ToList());
}
