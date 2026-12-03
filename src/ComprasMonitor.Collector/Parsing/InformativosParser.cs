using System.Text.Json;

namespace ComprasMonitor.Collector.Parsing;

/// <summary>Aviso do quadro informativo (ver COMPRASGOV_API_MAPEADA.md §5.4). `Resposta` só
/// existe em esclarecimentos/impugnações — avisos não têm.</summary>
public sealed record ParsedInformativo(string? Tipo, string DataHoraInclusaoTexto, string Mensagem, string? Resposta);

/// <summary>Resposta: {{ tipo, quantidade, permitirInclusao, informativos[] }} (§4.6).</summary>
public static class InformativosParser
{
    public static IReadOnlyList<ParsedInformativo> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var items = root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray()
            : root.GetArray("informativos");

        var results = new List<ParsedInformativo>();
        foreach (var i in items)
        {
            var mensagem = i.GetString("mensagem");
            if (string.IsNullOrEmpty(mensagem))
                continue;

            results.Add(new ParsedInformativo(
                Tipo: i.GetString("tipo"),
                DataHoraInclusaoTexto: i.GetString("dataHoraInclusao") ?? string.Empty,
                Mensagem: mensagem,
                Resposta: i.GetString("resposta")));
        }

        return results;
    }
}
