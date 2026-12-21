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
/// Resultado da leitura de uma página do chat. <see cref="EstruturaReconhecida"/> é falso
/// quando o corpo é JSON válido, mas não tem a forma conhecida (nenhum array de mensagens,
/// ou um array cujos elementos não trazem <c>chaveMensagemNaOrigem</c> em formato GUID) —
/// sem essa distinção, uma mudança de formato do portal viraria "processado, 0 novos" em
/// silêncio.
/// </summary>
public sealed record ChatPageParse(IReadOnlyList<ParsedMessage> Mensagens, bool EstruturaReconhecida, int ElementosDescartados);

/// <summary>
/// A resposta pode vir como array direto ou envelopada — o wrapper exato não está
/// confirmado (§4.5 retorna 206 Partial Content). Aceita ambas as formas.
/// </summary>
public static class ChatParser
{
    private static readonly string[] PossibleArrayKeys = ["content", "mensagens", "items", "data"];

    public static IReadOnlyList<ParsedMessage> Parse(string json) => Analisar(json).Mensagens;

    /// <summary>Lê a página e informa se a estrutura é a conhecida. Lança <see cref="JsonException"/>
    /// para corpo que não é JSON.</summary>
    public static ChatPageParse Analisar(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        List<JsonElement> items;
        if (root.ValueKind == JsonValueKind.Array)
        {
            items = root.EnumerateArray().ToList();
        }
        else if (root.ValueKind == JsonValueKind.Object
                 && PossibleArrayKeys.Any(key => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array))
        {
            items = PossibleArrayKeys.SelectMany(key => root.GetArray(key)).ToList();
        }
        else
        {
            return new ChatPageParse([], false, 0);
        }

        var results = new List<ParsedMessage>();
        var descartados = 0;
        foreach (var m in items)
        {
            if (m.ValueKind != JsonValueKind.Object || m.GetString("chaveMensagemNaOrigem") is not { } chave)
            {
                descartados++;
                continue;
            }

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

        // Página vazia é legítima (fim da paginação). Página com elementos em que nenhum traz
        // uma chave GUID não é: a dedup depende dela (Message.ChaveMensagemOrigem é Guid).
        var reconhecida = items.Count == 0 || results.Any(r => Guid.TryParse(r.ChaveMensagemOrigem, out _));
        return new ChatPageParse(results, reconhecida, descartados);
    }
}
