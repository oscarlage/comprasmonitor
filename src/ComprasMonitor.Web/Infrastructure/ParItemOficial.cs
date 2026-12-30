using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Casa o item capturado no portal com o da API de dados abertos. A numeração das duas fontes não
/// tem correspondência confirmada (ver <see cref="ItemOficial"/>), então o número igual só vale se
/// grupo e quantidade, quando conhecidos nas duas, não o desmentirem. Só para exibição: nada disso
/// é gravado.
/// </summary>
public static class ParItemOficial
{
    public static bool Corresponde(ProcessItem item, ItemOficial oficial, IReadOnlyCollection<ProcessItem> itens)
    {
        if (item.Tipo == "G")
            // Só enquanto os itens do grupo não foram capturados; depois, quem casa são eles.
            return !itens.Any(i => i.ParentItemId == item.Id) && oficial.NumeroGrupo is > 0 && oficial.NumeroGrupo == OrdemItens.Posicao(item);
        if (oficial.NumeroItemCompra != item.Numero) return false;
        var grupo = item.ParentItemId is { } pai ? itens.FirstOrDefault(i => i.Id == pai) : null;
        if (oficial.NumeroGrupo is > 0 && (item.Tipo == "I" || (grupo is not null && OrdemItens.Posicao(grupo) != oficial.NumeroGrupo)))
            return false;
        return item.QuantidadeSolicitada is not { } q || oficial.Quantidade is not { } qo || q == qo;
    }

    /// <summary>
    /// Situação no portal do item oficial, ou nulo sem par único. Em grupo vale a do grupo, que é
    /// quem é julgado e homologado; a do item fica como estava quando a página dele foi aberta.
    /// </summary>
    public static SituacaoPortal? Situacao(ItemOficial oficial, IReadOnlyCollection<ProcessItem> itens)
    {
        var pares = itens.Where(i => Corresponde(i, oficial, itens)).Take(2).ToList();
        if (pares.Count != 1) return null;
        var fonte = pares[0].ParentItemId is { } pai && itens.FirstOrDefault(i => i.Id == pai) is { } grupo ? grupo : pares[0];
        return SituacaoItem.Rotulo(fonte) is { } rotulo
            ? new SituacaoPortal(rotulo, SituacaoItem.ClasseSelo(fonte), fonte.Homologado, fonte.CollectedAt)
            : null;
    }
}

public sealed record SituacaoPortal(string Rotulo, string ClasseSelo, bool Homologado, DateTimeOffset CapturadaEm);
