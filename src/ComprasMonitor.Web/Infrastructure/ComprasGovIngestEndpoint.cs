using ComprasMonitor.Collector;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

public sealed record IngestCaptura(string Url, int HttpStatus, string Body, DateTimeOffset CapturedAt);

public sealed record IngestRequest(string ComprasGovId, List<IngestCaptura> Capturas);

public sealed record IngestResultado(string Url, string ClassificadoComo, bool Processado, int? Novos);

public sealed record IngestResponse(Guid? ProcessId, List<IngestResultado> Resultados);

/// <summary>
/// Lógica do POST /api/ingest/comprasgov — alimentado pela extensão de navegador (captura
/// passiva no navegador comum do usuário, ver COMPRASGOV_API_MAPEADA.md ADENDO 3 e
/// browser-extension/). Só grava dado de um certame já cadastrado manualmente pela empresa
/// — um comprasGovId sem Process correspondente é ignorado silenciosamente (200, sem
/// gravação nenhuma), por decisão de produto. Nunca persiste a URL bruta capturada: o
/// `Endpoint` gravado em ApiRequest é sempre derivado do tipo classificado, nunca o valor
/// literal recebido — blindagem extra contra vazamento do token `captcha`.
/// </summary>
internal static class ComprasGovIngestEndpoint
{
    public static async Task<IResult> HandleAsync(
        ComprasMonitorDbContext db, Guid companyId, IngestRequest payload, CancellationToken cancellationToken)
    {
        var process = await db.Processes.FirstOrDefaultAsync(p => p.ComprasGovId == payload.ComprasGovId, cancellationToken);
        if (process is null)
            return Results.Ok(new IngestResponse(null, []));

        var resultados = new List<IngestResultado>();

        foreach (var captura in payload.Capturas)
        {
            var classified = ComprasGovIngestion.ClassifyUrl(captura.Url);
            if (classified is null)
            {
                resultados.Add(new IngestResultado(captura.Url, "Desconhecido", false, null));
                continue;
            }

            var (kind, match) = classified.Value;
            int? novos = null;

            switch (kind)
            {
                case "Itens":
                    await ComprasGovIngestion.RecordApiRequestAsync(
                        db, process.Id, "comprasnet-fase-externa", "itens", ApiRequestSource.Extensao,
                        captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                    var itens = await ComprasGovIngestion.IngestItensAsync(db, process.Id, captura.Body, cancellationToken);
                    novos = itens.Count(r => r.IsNew);
                    break;

                case "Detalhamento":
                {
                    var numero = int.Parse(match.Groups["numero"].Value);
                    await ComprasGovIngestion.RecordApiRequestAsync(
                        db, process.Id, "comprasnet-fase-externa", $"itens/{numero}/detalhamento", ApiRequestSource.Extensao,
                        captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                    await ComprasGovIngestion.IngestDetalhamentoAsync(db, process.Id, numero, captura.Body, cancellationToken);
                    break;
                }

                case "Propostas":
                {
                    var numero = int.Parse(match.Groups["numero"].Value);
                    await ComprasGovIngestion.RecordApiRequestAsync(
                        db, process.Id, "comprasnet-fase-externa", $"itens/{numero}/propostas", ApiRequestSource.Extensao,
                        captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                    var propostas = await ComprasGovIngestion.IngestPropostasAsync(db, process.Id, numero, captura.Body, cancellationToken);
                    novos = propostas.NewCount;
                    break;
                }

                case "ChatPage":
                {
                    var page = QueryHelpers.ParseQuery(new Uri(captura.Url).Query).TryGetValue("page", out var pageValues)
                        && int.TryParse(pageValues, out var parsedPage)
                        ? parsedPage
                        : 0;
                    await ComprasGovIngestion.RecordApiRequestAsync(
                        db, process.Id, "comprasnet-mensagem", $"chat?page={page}", ApiRequestSource.Extensao,
                        captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                    var (newCount, _, _) = await ComprasGovIngestion.IngestChatPageAsync(db, companyId, process.Id, captura.Body, cancellationToken);
                    novos = newCount;
                    break;
                }

                case "Informativos":
                    await ComprasGovIngestion.RecordApiRequestAsync(
                        db, process.Id, "comprasnet-fase-externa", "informativos", ApiRequestSource.Extensao,
                        captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                    novos = await ComprasGovIngestion.IngestInformativosAsync(db, process.Id, captura.Body, cancellationToken);
                    break;
            }

            resultados.Add(new IngestResultado(captura.Url, kind, true, novos));
        }

        process.LastSyncAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok(new IngestResponse(process.Id, resultados));
    }
}
