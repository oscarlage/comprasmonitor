using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;

namespace ComprasMonitor.UnitTests;

public class ParItemOficialTests
{
    [Fact]
    public void ItemAvulso_MostraASituacaoDoPortal()
    {
        var itens = new[] { Item(9, "I", 215, homologado: true), Item(11, "I", 176, fase: "AR") };
        var nove = ParItemOficial.Situacao(Oficial(9, 215), itens);
        Assert.Equal(("Homologado", true), (nove!.Rotulo, nove.Homologado));
        Assert.Equal("Julgado e habilitado (aberto para recursos)", ParItemOficial.Situacao(Oficial(11, 176), itens)!.Rotulo);
    }

    [Fact]
    public void QuantidadeDiferenteOuItemNaoCapturado_NaoAtribuiSituacao()
    {
        var itens = new[] { Item(9, "I", 215, homologado: true) };
        Assert.Null(ParItemOficial.Situacao(Oficial(9, 100), itens));
        Assert.Null(ParItemOficial.Situacao(Oficial(10, 215), itens));
    }

    [Fact]
    public void ItemDeGrupo_UsaASituacaoDoGrupo()
    {
        var grupo = Item(-1, "G", null, homologado: true);
        grupo.Identificador = "G1";
        var item = Item(1, "S", 5, fase: "E");
        item.ParentItemId = grupo.Id;
        Assert.Equal("Homologado", ParItemOficial.Situacao(Oficial(1, 5, grupo: 1), [grupo, item])!.Rotulo);
    }

    private static ProcessItem Item(int numero, string tipo, int? qtd, string? fase = "AE", bool homologado = false) => new()
    {
        Id = Guid.NewGuid(), Numero = numero, Tipo = tipo, Identificador = numero.ToString(), QuantidadeSolicitada = qtd,
        Situacao = "1", Fase = fase, Homologado = homologado, ContentHash = "h", ParserVersion = "t",
    };

    private static ItemOficial Oficial(int numero, decimal qtd, int? grupo = null) =>
        new() { IdCompraItem = $"x{numero}", NumeroItemCompra = numero, Quantidade = qtd, NumeroGrupo = grupo };
}
