using System.Text.Json;

namespace ComprasMonitor.Collector.Parsing;

public sealed record ParsedDiligencia(
    long Id, string? Motivo, string? Situacao, string? SituacaoUltimaSolicitacaoAnexos, DateTimeOffset? CriadaEm,
    IReadOnlyList<ParsedAnexo> AnexosGoverno, IReadOnlyList<ParsedAnexo> AnexosParticipante);

/// <summary>
/// Diligências do fornecedor no item: a lista é um array; o detalhe (".../diligencias/{id}") é um
/// objeto com os mesmos campos mais anexosGoverno[] e anexosParticipante[] (fixtures
/// diligencias_lista.json e diligencia_detalhe.json, dez/2026).
/// </summary>
public static class DiligenciasParser
{
    /// <summary>Nulo quando o corpo não tem a estrutura conhecida.</summary>
    public static IReadOnlyList<ParsedDiligencia>? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        IEnumerable<JsonElement> entradas = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray() : [root];

        var diligencias = new List<ParsedDiligencia>();
        foreach (var d in entradas)
        {
            if (d.ValueKind != JsonValueKind.Object || !d.TryGetProperty("id", out var idJson)
                || idJson.ValueKind != JsonValueKind.Number || !idJson.TryGetInt64(out var id)
                || AnexosParser.Parse(d.GetArray("anexosGoverno")) is not { } governo
                || AnexosParser.Parse(d.GetArray("anexosParticipante")) is not { } participante)
                return null;
            diligencias.Add(new ParsedDiligencia(
                id, d.GetString("motivo"), d.GetString("situacao"), d.GetString("situacaoUltimaSolicitacaoAnexos"),
                AnexosParser.ParseDataHora(d.GetString("dataHoraCriacao")), governo, participante));
        }
        return diligencias;
    }
}
