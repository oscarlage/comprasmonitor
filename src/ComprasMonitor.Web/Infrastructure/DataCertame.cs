using System.Globalization;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Data do certame de um processo: a informada pelo usuário, se houver; senão, a mesma regra das Oportunidades (OpportunityFilters): abertura
/// da sessão; sem ela, o fim do prazo de propostas. As fontes gravam essas datas como texto, sem
/// fuso e em horário de Brasília: extensão (abertura da sessão), API oficial/PNCP (encerramento
/// das propostas, ISO) e conectores como a FIEB (fim do período de propostas, "dd/MM/yyyy HH:mm").
/// </summary>
public static class DataCertame
{
    private static readonly string[] Formatos =
    [
        "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy",
        "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd",
    ];

    /// <summary>Em UTC, ou nulo quando nenhuma fonte informou.</summary>
    public static DateTimeOffset? De(Process processo) => processo.DataCertameManual ?? DoPortal(processo);

    /// <summary>Só o que as fontes informaram, ignorando o ajuste manual.</summary>
    public static DateTimeOffset? DoPortal(Process processo) =>
        Ler(processo.DataPrevistaAberturaSessaoTexto)
        ?? Ler(processo.PncpEncerramentoProposta)
        ?? Ler(processo.PeriodoPropostaFimTexto);

    public static DateTimeOffset? Ler(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return null;
        texto = texto.Trim();
        // Com fuso explícito (Z ou ±hh:mm), vale o fuso da fonte.
        if ((texto.EndsWith('Z') || texto.LastIndexOfAny(['+', '-']) > 10)
            && DateTimeOffset.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.None, out var comFuso))
            return comFuso.ToUniversalTime();
        return DateTime.TryParseExact(texto, Formatos, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? BrasiliaTime.ToUtc(local)
            : null;
    }

    /// <summary>"Hoje", "Amanhã", "em 3 dias", "há 2 dias" — pelo calendário de Brasília.</summary>
    public static string Relativo(DateTimeOffset certameUtc, DateTimeOffset agoraUtc)
    {
        var dias = BrasiliaTime.Date(certameUtc).DayNumber - BrasiliaTime.Date(agoraUtc).DayNumber;
        return dias switch
        {
            0 => "Hoje",
            1 => "Amanhã",
            -1 => "Ontem",
            > 1 => $"em {dias} dias",
            _ => $"há {-dias} dias",
        };
    }
}
