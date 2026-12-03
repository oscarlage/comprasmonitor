using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Ordem de exibição de grupos e itens: grupos em ordem crescente (G1, G2, ...), depois itens
/// avulsos em ordem crescente, cada grupo seguido dos seus próprios itens. Não usa
/// <see cref="ProcessItem.Numero"/> para grupos: ele é negativo e o último grupo é sempre -1
/// (COMPRASGOV_API_MAPEADA.md, seção 3), então ordenar por |Numero| invertia os grupos.
/// </summary>
public static class OrdemItens
{
    public static IReadOnlyList<ProcessItem> Ordenar(IEnumerable<ProcessItem> itens)
    {
        var todos = itens.ToList();
        var filhosPorGrupo = todos.Where(i => i.ParentItemId is not null).ToLookup(i => i.ParentItemId);
        return todos.Where(i => i.ParentItemId is null)
            .OrderBy(i => i.Tipo == "G" ? 0 : 1).ThenBy(Posicao).ThenBy(i => i.Identificador)
            .SelectMany(raiz => new[] { raiz }.Concat(filhosPorGrupo[raiz.Id].OrderBy(Posicao).ThenBy(i => i.Numero)))
            .ToList();
    }

    /// <summary>Número do identificador ("G3" → 3, "12" → 12); sem dígitos, cai no |Numero|.</summary>
    public static int Posicao(ProcessItem item)
    {
        var digitos = new string(item.Identificador.Where(char.IsDigit).ToArray());
        return int.TryParse(digitos, out var n) ? n : Math.Abs(item.Numero);
    }
}
