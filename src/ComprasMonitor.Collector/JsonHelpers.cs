using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ComprasMonitor.Collector;

internal static class JsonHelpers
{
    public static string Sha256Hex(string content)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static string? GetString(this JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined
            ? value.ToString()
            : null;

    /// <summary>
    /// Tenta várias chaves candidatas em ordem, retornando o primeiro valor não vazio.
    /// Usado quando o nome exato do campo é HIPÓTESE (endpoint mapeado só pela tela
    /// renderizada, sem ter visto o JSON bruto ainda) — nunca lança se nenhuma bater.
    /// </summary>
    public static string? GetStringAny(this JsonElement element, params string[] properties)
    {
        foreach (var property in properties)
        {
            if (element.GetString(property) is { Length: > 0 } value)
                return value;
        }
        return null;
    }

    public static bool GetBool(this JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False && value.GetBoolean();

    public static int? GetInt(this JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.Number && value.TryGetInt32(out var i)
            ? i
            : null;

    public static decimal? GetDecimal(this JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.Number && value.TryGetDecimal(out var d)
            ? d
            : null;

    public static JsonElement? GetObject(this JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.Object
            ? value
            : null;

    public static IEnumerable<JsonElement> GetArray(this JsonElement element, string property)
    {
        if (element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
                yield return item;
        }
    }
}
