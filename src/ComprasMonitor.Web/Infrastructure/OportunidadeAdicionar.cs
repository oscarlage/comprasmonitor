using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ComprasMonitor.Collector;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>Contrato do "adicionar aos processos": existe para o Participar (<see cref="OportunidadeParticipar"/>) ser testável sem rede.</summary>
public interface IOportunidadeAdicionar
{
    Task<OportunidadeAdicionar.Resultado?> AdicionarAsync(Guid opportunityId, CancellationToken ct, bool consultarPncp = true);
}

/// <summary>
/// "Adicionar aos processos" de uma oportunidade de conector — usado pela lista de oportunidades
/// e pela decisão "Participar" em /Oportunidades/Fortes. Oportunidade do PNCP vira processo PNCP
/// (mesmo caminho da Busca no PNCP: metadados PNCP e índice único (CompanyId, PncpId)); as demais
/// passam por OportunidadeParaProcesso e já fazem a primeira leitura do portal.
/// </summary>
public sealed class OportunidadeAdicionar(
    ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, ConnectorProcessSyncService conectorSync,
    PncpImportService pncpImport, ILogger<OportunidadeAdicionar> logger) : IOportunidadeAdicionar
{
    /// <summary>`Aviso`: o processo foi criado, mas com dados parciais (ex.: PNCP fora do ar).</summary>
    public sealed record Resultado(Guid? ProcessId, string? Erro, string? Aviso = null);

    /// <param name="consultarPncp">false = processo PNCP direto com os dados da coleta (decisão em
    /// lote: consultar o PNCP para cada uma estouraria o tempo da requisição); o ciclo em segundo
    /// plano completa depois.</param>
    public async Task<Resultado?> AdicionarAsync(Guid opportunityId, CancellationToken ct, bool consultarPncp = true)
    {
        var oportunidadePncp = await db.Opportunities.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == opportunityId && o.Portal == PortalIds.Pncp, ct);
        if (oportunidadePncp is not null && !consultarPncp)
            return new Resultado(await pncpImport.CriarComDadosDaColetaAsync(oportunidadePncp, ct), null);
        if (oportunidadePncp is not null)
        {
            try { return new Resultado(await pncpImport.ImportAsync(oportunidadePncp.ExternalId, ct), null); }
            catch (Exception ex) when (ex is HttpRequestException or JsonException
                || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                // PNCP instável: cria com o que a coleta já tem e o ciclo em segundo plano
                // (ConnectorProcessSyncBackgroundService) completa quando o PNCP responder.
                logger.LogWarning(ex, "PNCP indisponível ao importar {PncpId}; criando com os dados da coleta", oportunidadePncp.ExternalId);
                db.ChangeTracker.Clear();
                return new Resultado(await pncpImport.CriarComDadosDaColetaAsync(oportunidadePncp, ct), null,
                    "O PNCP não respondeu agora. O processo foi criado com os dados já coletados e será completado automaticamente.");
            }
            catch (ValidationException ex)
            {
                logger.LogWarning(ex, "Identificador PNCP inválido {PncpId}", oportunidadePncp.ExternalId);
                return new Resultado(null, "Identificador PNCP inválido nesta oportunidade.");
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
