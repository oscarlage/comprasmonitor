using System.Text.Json;

namespace ComprasMonitor.Collector.Parsing;

/// <summary>Mensagem do chat do certame (ver COMPRASGOV_API_MAPEADA.md §5.3).</summary>
public sealed record ParsedMessage(
    string ChaveMensagemOrigem,
    string? IdentificadorItem,
    string Texto,
    string? Categoria,
    string DataHoraTexto,
    string? TipoRemetente,
    string? IdentificadorRemetente,
    string? IdentificadorDestinatario);

/// <summary>
/// A resposta pode vir como array direto ou envelopada — o wrapper exato não está
/// confirmado (§4.5 retorna 206 Partial Content). Aceita ambas as formas.
/// </summary>
public static class ChatParser
{
    private static readonly string[] PossibleArrayKeys = ["content", "mensagens", "items", "data"];

    public static IReadOnlyList<ParsedMessage> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        IEnumerable<JsonElement> items = root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray()
            : PossibleArrayKeys.SelectMany(key => root.GetArray(key));

        var results = new List<ParsedMessage>();
        foreach (var m in items)
        {
            if (m.GetString("chaveMensagemNaOrigem") is not { } chave)
                continue;

            results.Add(new ParsedMessage(
                ChaveMensagemOrigem: chave,
                IdentificadorItem: m.GetString("identificadorItem"),
                Texto: m.GetString("texto") ?? string.Empty,
                Categoria: m.GetString("categoria"),
                DataHoraTexto: m.GetString("dataHora") ?? string.Empty,
                TipoRemetente: m.GetString("tipoRemetente"),
                IdentificadorRemetente: m.GetString("identificadorRemetente"),
                IdentificadorDestinatario: m.GetString("identificadorDestinatario")));
        }

        return results;
    }
}
