using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class CollectionScopeFilterTests
{
    [Fact]
    public void SemConfiguracao_PermiteTudo()
    {
        var filtro = new CollectionScopeFilter(null);
        Assert.False(filtro.Restringe);
        Assert.True(filtro.Permite("AM", "Manaus", OpportunitySphere.Federal));
        Assert.True(filtro.Permite(null, null, null));
    }

    [Theory]
    [InlineData("PR", "Londrina", true)]   // região Sul
    [InlineData("SP", "Campinas", true)]   // cidade avulsa
    [InlineData("SP", "Santos", false)]
    [InlineData("MG", null, false)]
    public void RegiaoMaisCidade_EhUniao(string uf, string? cidade, bool esperado)
    {
        var filtro = new CollectionScopeFilter(new CollectionScope { Regioes = ["Sul"], Cidades = ["Campinas/SP"] });
        Assert.Equal(esperado, filtro.Permite(uf, cidade, null));
    }

    [Fact]
    public void Cidade_IgnoraAcentoECaixa_EExigeAMesmaUf()
    {
        var filtro = new CollectionScopeFilter(new CollectionScope { Cidades = ["São José/SC"] });
        Assert.True(filtro.Permite("sc", "SAO JOSE", null));
        Assert.False(filtro.Permite("SP", "São José", null));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void SemUf_SegueOpcao(bool incluirSemLocal, bool esperado)
    {
        var filtro = new CollectionScopeFilter(new CollectionScope { Ufs = ["RJ"], IncluirSemLocal = incluirSemLocal });
        Assert.Equal(esperado, filtro.Permite(null, null, null));
    }

    [Fact]
    public void Esfera_RestringeEPodeManterSemEsfera()
    {
        var filtro = new CollectionScopeFilter(new CollectionScope { Esferas = ["Municipal", "Estadual"], IncluirSemEsfera = true });
        Assert.True(filtro.Permite("SP", null, OpportunitySphere.Municipal));
        Assert.False(filtro.Permite("SP", null, OpportunitySphere.Federal));
        Assert.True(filtro.Permite("SP", null, null));

        var semFederacoes = new CollectionScopeFilter(new CollectionScope { Esferas = ["Municipal"], IncluirSemEsfera = false });
        Assert.False(semFederacoes.Permite("SP", null, null));
    }

    [Fact]
    public void Federacao_UsaUfDoPortal()
    {
        var filtro = new CollectionScopeFilter(new CollectionScope { Ufs = ["MG"] });
        Assert.True(filtro.Permite(new NormalizedOpportunity { Portal = "fiemg", Connector = "x", SourceType = OpportunitySourceType.Processo, ExternalId = "1" }));
        Assert.False(filtro.Permite(new NormalizedOpportunity { Portal = "fieb", Connector = "x", SourceType = OpportunitySourceType.Processo, ExternalId = "1" }));
    }

    [Theory]
    [InlineData("Curitiba/PR", "curitiba/PR")]
    [InlineData(" Curitiba / pr ", "curitiba/PR")]
    [InlineData("Curitiba", null)]
    [InlineData("Curitiba/Paraná", null)]
    public void ChaveCidade(string entrada, string? esperado) =>
        Assert.Equal(esperado, CollectionScopeFilter.ChaveCidade(entrada));

    [Fact]
    public void Resumo_NuloSemRestricao_EListaAsDimensoes()
    {
        Assert.Null(CollectionScopeFilter.Resumo(null));
        Assert.Null(CollectionScopeFilter.Resumo(new CollectionScope { IncluirSemLocal = false }));
        Assert.Equal("Regiões: Sul · Cidades: Campinas/SP · Esferas: Municipal",
            CollectionScopeFilter.Resumo(new CollectionScope { Regioes = ["Sul"], Cidades = ["Campinas/SP"], Esferas = ["Municipal"] }));
    }
}
