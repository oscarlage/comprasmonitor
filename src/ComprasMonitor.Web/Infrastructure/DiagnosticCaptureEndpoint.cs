using ComprasMonitor.Collector;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

public sealed record DiagnosticCapturaRequest(string Url, int HttpStatus, string Body, DateTimeOffset CapturedAt);

public sealed record DiagnosticIngestRequest(List<DiagnosticCapturaRequest> Capturas);

/// <summary>
/// Lógica do POST /api/ingest/comprasgov/diagnostico — alimentado pelo "modo diagnóstico"
/// (opt-in, desligado por padrão) da extensão de navegador quando o usuário navega numa área
/// do Compras.gov ainda não mapeada em <see cref="ComprasGovIngestion.Classifiers"/>, em
/// especial a listagem de processos vinculados à empresa via login gov.br — ver
/// docs/descoberta-processos-empresa.md. Diferente de /api/ingest/comprasgov, não exige
/// Process cadastrado: o objetivo é descobrir o formato de um endpoint ainda desconhecido.
///
/// Só grava dado bruto para inspeção humana (ver Pages/Empresa/Descoberta) — nenhum parsing
/// automático acontece aqui, porque a estrutura do endpoint ainda não foi observada/mapeada
/// (ver ADENDO 3 e a regra do projeto de nunca implementar capability sem suporte real).
/// </summary>
public static class DiagnosticCaptureEndpoint
{
    /// <summary>Limite de capturas retidas por empresa — esta tabela é uma ferramenta de
    /// mapeamento temporária, não um repositório permanente. Capturas mais antigas são
    /// descartadas quando o limite é excedido.</summary>
    public const int MaxCapturasPorEmpresa = 500;

    /// <summary>Corpo de captura maior que isso é truncado — endpoints de mapeamento não
    /// deveriam devolver payloads enormes, e isso evita abuso do endpoint como storage
    /// genérico.</summary>
    private const int MaxBodyLength = 200_000;

    public static async Task<IResult> HandleAsync(
        ComprasMonitorDbContext db, Guid companyId, DiagnosticIngestRequest payload, CancellationToken cancellationToken)
    {
        if (payload.Capturas is null || payload.Capturas.Count == 0)
            return Results.BadRequest(new { error = "Nenhuma captura informada." });

        var novas = new List<DiagnosticCapture>();
        foreach (var captura in payload.Capturas)
        {
            if (captura is null || string.IsNullOrWhiteSpace(captura.Url)
                || !Uri.TryCreate(new Uri("https://cnetmobile.estaleiro.serpro.gov.br"), captura.Url, out var uri)
                || uri.Scheme != "https" || uri.Host != "cnetmobile.estaleiro.serpro.gov.br")
                return Results.BadRequest(new { error = "Origem da captura inválida." });

            // Nunca persiste o token captcha — mesma blindagem do endpoint de ingestão normal.
            var query = QueryHelpers.ParseQuery(uri.Query)
                .Where(kv => !string.Equals(kv.Key, "captcha", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var normalizedUrl = uri.AbsolutePath + (query.Count == 0
                ? ""
                : "?" + string.Join("&", query.SelectMany(kv => kv.Value.Select(v => $"{kv.Key}={v}"))));

            var body = captura.Body ?? "";
            if (body.Length > MaxBodyLength)
                body = body[..MaxBodyLength] + "…(truncado)";

            novas.Add(new DiagnosticCapture
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                Url = normalizedUrl,
                HttpStatus = captura.HttpStatus,
                Body = body,
                BodyHash = ComprasGovIngestion.Sha256Hex(body),
                CapturedAt = captura.CapturedAt,
                RecordedAt = DateTimeOffset.UtcNow,
            });
        }

        db.DiagnosticCaptures.AddRange(novas);
        await db.SaveChangesAsync(cancellationToken);

        // Ordena em memória — DateTimeOffset em ORDER BY não traduz em todo provider (ex.:
        // SQLite, usado nos testes), mesmo caso de ConnectorStatus.ForCompanyAsync.
        var todas = await db.DiagnosticCaptures.Select(x => new { x.Id, x.RecordedAt }).ToListAsync(cancellationToken);
        var excedentesIds = todas.OrderByDescending(x => x.RecordedAt).Skip(MaxCapturasPorEmpresa).Select(x => x.Id).ToHashSet();
        if (excedentesIds.Count > 0)
        {
            var excedentes = await db.DiagnosticCaptures.Where(x => excedentesIds.Contains(x.Id)).ToListAsync(cancellationToken);
            db.DiagnosticCaptures.RemoveRange(excedentes);
            await db.SaveChangesAsync(cancellationToken);
        }

        return Results.Ok(new { armazenadas = novas.Count });
    }
}
