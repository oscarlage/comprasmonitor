using ComprasMonitor.Collector.Parsing;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class SituacaoItemTests
{
    [Theory]
    [InlineData("AR", "1", false, "Julgado e habilitado (aberto para recursos)")]
    [InlineData("AC", "1", false, "Julgado e habilitado (aberto para contrarrazões)")]
    [InlineData("HE", "1", false, "Julgado e habilitado (aguardando adjudicação)")]
    [InlineData("AE", "1", false, "Adjudicado (aguardando homologação)")]
    [InlineData("AE", "1", true, "Homologado")]
    [InlineData("E", "1", false, "Aguardando julgamento")]
    [InlineData("JE", "1", false, "Aguardando habilitação")]
    [InlineData("LA", "1", false, "Etapa aberta")]
    [InlineData("E", "8", false, "Fracassado")]
    [InlineData("AR", "8", false, "Fracassado (aberto para recursos)")]
    [InlineData("AE", "4", true, "Homologado (revogado)")]
    [InlineData("ZZ", "1", false, "Fase ZZ")]
    [InlineData(null, "99", false, "Situação 99")]
    [InlineData(null, null, false, null)]
    public void Rotulo_UsaOTextoDoPortal(string? fase, string? situacao, bool homologado, string? esperado) =>
        Assert.Equal(esperado, SituacaoItem.Rotulo(Item(i => { i.Fase = fase; i.Situacao = situacao; i.Homologado = homologado; })));

    [Theory]
    [InlineData("9", false, "Sem benefícios ME/EPP")]
    [InlineData("1", true, "Participação exclusiva ME/EPP")]
    [InlineData("3", false, "Cota reservada ME/EPP")]
    [InlineData(null, false, "Nenhum")]
    [InlineData("4", false, "Código 4")]
    public void BeneficioMeEpp(string? codigo, bool exclusiva, string esperado) =>
        Assert.Equal(esperado, SituacaoItem.BeneficioMeEpp(Item(i => { i.TipoTratamentoDiferenciadoMeEpp = codigo; i.ParticipacaoExclusivaMeEpp = exclusiva; })));

    [Theory]
    [InlineData(true, "2", "Com margem de preferência (CICS)")]
    [InlineData(true, null, "Com margem de preferência")]
    [InlineData(false, "2", null)]
    public void MargemPreferencia(bool utiliza, string? resolucao, string? esperado) =>
        Assert.Equal(esperado, SituacaoItem.MargemPreferencia(Item(i => { i.UtilizaMargemPreferencia = utiliza; i.ResolucaoMargemPreferencia = resolucao; })));

    /// <summary>Nomes de campo lidos no código da página do portal; ainda sem resposta real capturada.</summary>
    [Fact]
    public void Parser_LeQuantidadesDoRegistroDePrecoEResolucaoDaMargem()
    {
        var item = Assert.Single(ItemsParser.Parse("""[{"numero":11,"tipo":"I","identificador":"11","fase":"AR","situacao":"1","utilizaMargemPreferencia":true,"resolucaoMargemPreferencia":"2","quantidadeSolicitada":176,"qtdeAceitaSrp":176}]"""));
        Assert.Equal((176, (int?)null, "2"), (item.QtdeAceita, item.QtdeAdjudicada, item.ResolucaoMargemPreferencia));
    }

    private static ProcessItem Item(Action<ProcessItem> ajustar)
    {
        var item = new ProcessItem { Tipo = "I", Identificador = "11", ContentHash = "h", ParserVersion = "t" };
        ajustar(item);
        return item;
    }
}
