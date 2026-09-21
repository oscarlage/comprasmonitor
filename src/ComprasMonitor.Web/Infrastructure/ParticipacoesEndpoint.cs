using System.Text.Json;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Connectors;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ComprasMonitor.Web.Infrastructure;

public sealed record ParticipacaoCapturaRequest(string Url, int HttpStatus, string Body, DateTimeOffset CapturedAt);

public sealed record ParticipacoesIngestRequest(List<ParticipacaoCapturaRequest> Capturas);

public sealed record ParticipacaoResultado(string ComprasGovId, string? OrgaoNome, bool Novo);

public sealed record ParticipacoesResponse(List<ParticipacaoResultado> Processos);

/// <summary>
/// Lógica do POST /api/ingest/comprasgov/participacoes — descoberta automática de processos
/// vinculados à empresa via login gov.br, alimentada pela extensão de navegador a partir de
/// <c>/comprasnet-fase-externa/v1/compras/participacoes</c> (mapeado em
/// docs/descoberta-processos-empresa.md, 21/09/2026 — fase de diagnóstico). Diferente do
/// endpoint de ingestão normal (POST /api/ingest/comprasgov), este não exige Process
/// cadastrado: é justamente quem cria, um por entrada da listagem que a empresa ainda não
/// tinha cadastrado (dedup por ComprasGovId, mesmo índice único do cadastro manual).
///
/// Criação é automática e silenciosa — decisão explícita do usuário (mesmo espírito do
/// cadastro manual): origem <see cref="ProcessOrigin.Agente"/>, monitoramento ligado por
/// padrão. Nunca sobrescreve um processo já existente (mesma regra de nunca perder dado já
/// confirmado manualmente usada em IngestResponsavelOperacaoAsync).
/// </summary>
public static class ParticipacoesEndpoint
{
    public static async Task<IResult> HandleAsync(
        ComprasMonitorDbContext db, Guid companyId, ParticipacoesIngestRequest payload, CancellationToken cancellationToken)
    {
        if (payload.Capturas is null || payload.Capturas.Count == 0)
            return Results.BadRequest(new { error = "Nenhuma captura informada." });

        var connector = ConnectorCatalog.GetForPortal(PortalIds.ComprasGov);
        var resultados = new List<ParticipacaoResultado>();

        foreach (var captura in payload.Capturas)
        {
            if (captura is null || string.IsNullOrWhiteSpace(captura.Url)
                || !Uri.TryCreate(new Uri("https://cnetmobile.estaleiro.serpro.gov.br"), captura.Url, out var uri)
                || uri.Scheme != "https" || uri.Host != "cnetmobile.estaleiro.serpro.gov.br")
                return Results.BadRequest(new { error = "Origem da captura inválida." });

            if (captura.HttpStatus is < 200 or >= 300 || captura.HttpStatus == 204)
                continue;

            List<JsonElement> entradas;
            try
            {
                using var document = JsonDocument.Parse(captura.Body);
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                    continue;
                entradas = [.. document.RootElement.EnumerateArray().Select(e => e.Clone())];
            }
            catch (JsonException)
            {
                continue;
            }

            foreach (var entry in entradas)
            {
                if (!entry.TryGetProperty("compra", out var compra) || compra.ValueKind != JsonValueKind.Object)
                    continue;
                if (!TryGetInt(compra, "numeroUasg", out var uasg) || !TryGetInt(compra, "modalidade", out var modalidade)
                    || !TryGetInt(compra, "numero", out var numero) || !TryGetInt(compra, "ano", out var ano))
                    continue;

                string comprasGovId;
                try { comprasGovId = ComprasGovIdentifier.Build(uasg, modalidade, numero, ano); }
                catch (ArgumentOutOfRangeException) { continue; }

                var orgaoNome = TryGetString(compra, "nomeOrgao");
                var objeto = TryGetString(compra, "objetoCompra");
                // A listagem devolve a chave em formato compacto (25 dígitos, sem
                // separadores) — precisa ser convertida pro identificador canônico que o
                // resto do app espera (ver PncpClient.FromChaveCompraPncp).
                var chaveCompraPncp = PncpClient.FromChaveCompraPncp(TryGetString(compra, "chaveCompraPncp"));

                var existing = await db.Processes.FirstOrDefaultAsync(p => p.ComprasGovId == comprasGovId, cancellationToken);
                if (existing is not null)
                {
                    resultados.Add(new ParticipacaoResultado(comprasGovId, orgaoNome, false));
                    continue;
                }

                // Nunca vincula o PNCP se já pertence a outro processo da empresa (evita
                // violar o índice único (CompanyId, PncpId) — mesma regra defensiva de
                // ComprasGovIngestion.IngestResponsavelOperacaoAsync).
                var pncpColide = chaveCompraPncp is not null
                    && await db.Processes.AnyAsync(p => p.PncpId == chaveCompraPncp, cancellationToken);

                var process = new Process
                {
                    Id = Guid.NewGuid(),
                    CompanyId = companyId,
                    Uasg = uasg,
                    ModalidadeCodigo = modalidade,
                    Numero = numero,
                    Ano = ano,
                    ComprasGovId = comprasGovId,
                    Object = objeto,
                    OrgaoNome = orgaoNome,
                    PncpId = pncpColide ? null : chaveCompraPncp,
                    Origin = ProcessOrigin.Agente,
                    MonitoringStatus = MonitoringStatus.Interesse,
                    MonitoringEnabled = true,
                };
                db.Processes.Add(process);

                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    // Corrida entre duas requisições quase simultâneas descobrindo o mesmo
                    // processo (ex.: dois lotes da extensão sobrepostos) — trata como já
                    // conhecido, nunca derruba o restante do lote.
                    db.Entry(process).State = EntityState.Detached;
                    resultados.Add(new ParticipacaoResultado(comprasGovId, orgaoNome, false));
                    continue;
                }

                await ProcessSourceUpsert.EnsureAsync(
                    db, process.Id, companyId, PortalIds.ComprasGov, ConnectorIds.ComprasGovBrowser,
                    comprasGovId, connector.GetProcessUrl(comprasGovId), null, cancellationToken);
                if (process.PncpId is not null)
                {
                    await ProcessSourceUpsert.EnsureAsync(
                        db, process.Id, companyId, PortalIds.Pncp, ConnectorIds.PncpApi,
                        process.PncpId, null, null, cancellationToken);
                }
                await db.SaveChangesAsync(cancellationToken);

                resultados.Add(new ParticipacaoResultado(comprasGovId, orgaoNome, true));
            }
        }

        return Results.Ok(new ParticipacoesResponse(resultados));
    }

    private static bool TryGetInt(JsonElement obj, string propertyName, out int value)
    {
        value = 0;
        return obj.TryGetProperty(propertyName, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value);
    }

    private static string? TryGetString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
}
