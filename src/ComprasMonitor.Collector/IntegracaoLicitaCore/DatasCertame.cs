using System.Globalization;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

/// <summary>
/// As datas do certame como o LicitaCore as recebe (UTC, <c>yyyy-MM-ddTHH:mm:ssZ</c>). As fontes gravam as datas
/// do <see cref="Process"/> como texto, sem fuso e em horário de Brasília (mesma regra de <c>DataCertame</c> na camada
/// web, que o Collector não enxerga). Texto que não interpretar vira nulo: nada é inventado.
/// </summary>
public static class DatasCertame
{
    public static readonly string[] Campos =
        ["publicacao", "inicio_propostas", "fim_propostas", "sessao", "limite_esclarecimento", "limite_impugnacao"];

    private static readonly TimeZoneInfo Brasilia = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    private static readonly string[] Formatos =
    [
        "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy",
        "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd",
    ];

    public static string? Iso(DateTimeOffset? data) =>
        data?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Data/hora no formato exibido ao usuário, em Brasília.</summary>
    public static string Brasil(DateTimeOffset data) =>
        TimeZoneInfo.ConvertTime(data, Brasilia).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Dia (calendário de Brasília) de um instante: chave da novidade diária "estado".</summary>
    public static string DiaBrasilia(DateTimeOffset instante) =>
        TimeZoneInfo.ConvertTime(instante, Brasilia).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Horário de parede de Brasília (qualquer Kind, tratado como Unspecified) para UTC.</summary>
    public static DateTimeOffset DeBrasilia(DateTime parede)
    {
        var naoEspecificado = DateTime.SpecifyKind(parede, DateTimeKind.Unspecified);
        try
        {
            var utc = TimeZoneInfo.ConvertTimeToUtc(naoEspecificado, Brasilia);
            return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        }
        catch (ArgumentException)
        {
            // Hora inexistente na virada de horário de verão: usa o deslocamento padrão (-03:00).
            return new DateTimeOffset(DateTime.SpecifyKind(naoEspecificado.AddHours(3), DateTimeKind.Utc));
        }
    }

    public static DateTimeOffset? Ler(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return null;
        texto = texto.Trim();
        // Com fuso explícito (Z ou ±hh:mm), vale o fuso da fonte.
        if ((texto.EndsWith('Z') || texto.LastIndexOfAny(['+', '-']) > 10)
            && DateTimeOffset.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.None, out var comFuso))
            return comFuso.ToUniversalTime();
        if (!DateTime.TryParseExact(texto, Formatos, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return null;
        try
        {
            var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Brasilia);
            return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Datas atuais do processo (com a oportunidade do conector como reserva), por campo do contrato.</summary>
    public static Dictionary<string, DateTimeOffset?> Atuais(Process processo, Opportunity? oportunidade) => new()
    {
        ["publicacao"] = oportunidade?.PublishedAt,
        ["inicio_propostas"] = Ler(processo.PeriodoPropostaInicioTexto) ?? Ler(processo.PncpAberturaProposta) ?? oportunidade?.ProposalStartAt,
        ["fim_propostas"] = Ler(processo.PncpEncerramentoProposta) ?? Ler(processo.PeriodoPropostaFimTexto) ?? oportunidade?.ProposalEndAt,
        ["sessao"] = Ler(processo.DataPrevistaAberturaSessaoTexto) ?? oportunidade?.SessionAt,
        ["limite_esclarecimento"] = null,
        ["limite_impugnacao"] = null,
    };
}
