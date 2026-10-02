using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ComprasMonitor.Collector;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// "Adicionar aos processos" de uma oportunidade de conector — usado pela lista de oportunidades
/// e pela decisão "Participar" em /Oportunidades/Fortes. Oportunidade do PNCP vira processo PNCP
/// (mesmo caminho da Busca no PNCP: metadados PNCP e índice único (CompanyId, PncpId)); as demais
/// passam por OportunidadeParaProcesso e já fazem a primeira leitura do portal.
/// </summary>
public sealed class OportunidadeAdicionar(
    ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, ConnectorProcessSyncService conectorSync,
    PncpImportService pncpImport, ILogger<OportunidadeAdicionar> logger)
{
    public sealed record Resultado(Guid? ProcessId, string? Erro);

    public async Task<Resultado?> AdicionarAsync(Guid opportunityId, CancellationToken ct)
    {
        var pncpId = await db.Opportunities.Where(o => o.Id == opportunityId && o.Portal == PortalIds.Pncp)
            .Select(o => o.ExternalId).FirstOrDefaultAsync(ct);
        if (pncpId is not null)
        {
            try { return new Resultado(await pncpImport.ImportAsync(pncpId, ct), null); }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or ValidationException
                || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Falha ao importar oportunidade PNCP {PncpId}", pncpId);
                return new Resultado(null, "Não foi possível confirmar os dados no PNCP. A oportunidade não foi adicionada; tente novamente.");
            }
        }

        var resultado = await OportunidadeParaProcesso.AdicionarAsync(db, currentCompany.CompanyId, opportunityId, ct);
        if (resultado is not { } r) return null;
        if (r.Novo)
        {
            // Já abre o processo com itens, esclarecimentos e documentos do portal; se o portal
            // não responder agora, o ciclo automático completa depois.
            try { await conectorSync.SyncAsync(db, r.ProcessId, ct: ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Primeira leitura do portal falhou para o processo {ProcessId}", r.ProcessId);
            }
        }
        return new Resultado(r.ProcessId, null);
    }
}
