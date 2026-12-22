using System.Text.RegularExpressions;

namespace ComprasMonitor.Domain.Entities;

/// <summary>
/// Itens do certame que interessam à empresa, como o usuário escreve: "1-10, 15, 22". Guardada
/// em <see cref="Process.MeusItens"/> já normalizada (ordenada, sem repetição, faixas unidas).
/// Aceita números ainda não capturados — a lista do portal pode não ter sido aberta.
/// </summary>
public static partial class SelecaoItens
{
    private const int MaiorItem = 9999;

    [GeneratedRegex(@"^\s*(\d{1,4})(?:\s*-\s*(\d{1,4}))?\s*$")]
    private static partial Regex Parte();

    /// <summary>Devolve os números, ou null se o texto não puder ser entendido por inteiro.</summary>
    public static IReadOnlyList<int>? Ler(string? texto)
    {
        var numeros = new SortedSet<int>();
        foreach (var parte in (texto ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Parte().Match(parte) is not { Success: true } m) return null;
            var de = int.Parse(m.Groups[1].Value);
            var ate = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : de;
            if (de < 1 || ate < de || ate > MaiorItem) return null;
            numeros.UnionWith(Enumerable.Range(de, ate - de + 1));
        }
        return [.. numeros];
    }

    /// <summary>Forma normalizada; null quando não há item.</summary>
    public static string? Escrever(IReadOnlyList<int> numerosOrdenados)
    {
        var partes = new List<string>();
        for (var i = 0; i < numerosOrdenados.Count; i++)
        {
            var inicio = numerosOrdenados[i];
            while (i + 1 < numerosOrdenados.Count && numerosOrdenados[i + 1] == numerosOrdenados[i] + 1) i++;
            partes.Add(inicio == numerosOrdenados[i] ? $"{inicio}" : $"{inicio}-{numerosOrdenados[i]}");
        }
        return partes.Count == 0 ? null : string.Join(", ", partes);
    }
}
