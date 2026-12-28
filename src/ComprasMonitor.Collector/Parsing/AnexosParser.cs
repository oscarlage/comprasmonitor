using System.Globalization;
using System.Text.Json;

namespace ComprasMonitor.Collector.Parsing;

public sealed record ParsedAnexo(string Nome, string? DataHoraTexto, DateTimeOffset? EnviadoEm);

/// <summary>
/// Anexos do fornecedor num item: array de {{ dataHora, localizacao, nome, nomeOriginal,
/// permitidoExcluir }} (rota e campos vistos em 21/12/2026, ver docs/ingest-chat-api-v2.md).
/// `localizacao` é a posição interna do arquivo no portal e não é lida.
/// </summary>
public static class AnexosParser
{
    /// <summary>Nulo quando o corpo não tem a estrutura conhecida — o chamador guarda o bruto em
    /// vez de dar a lista como capturada.</summary>
    public static IReadOnlyList<ParsedAnexo>? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return null;

        var anexos = new List<ParsedAnexo>();
        foreach (var entrada in document.RootElement.EnumerateArray())
        {
            if (entrada.ValueKind != JsonValueKind.Object || entrada.GetStringAny("nomeOriginal", "nome") is not { } nome)
                return null;
            var dataHora = entrada.GetString("dataHora");
            anexos.Add(new ParsedAnexo(nome, dataHora, ParseDataHora(dataHora)));
        }
        return anexos;
    }

    /// <summary>Sem fuso declarado vale o horário de Brasília, como nas mensagens do chat.</summary>
    private static DateTimeOffset? ParseDataHora(string? texto)
    {
        if (!DateTime.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var data))
            return null;
        var utc = data.Kind == DateTimeKind.Unspecified
            ? TimeZoneInfo.ConvertTimeToUtc(data, TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"))
            : data.ToUniversalTime();
        return new DateTimeOffset(utc, TimeSpan.Zero);
    }
}
