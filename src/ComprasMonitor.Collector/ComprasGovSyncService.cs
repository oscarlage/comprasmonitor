using ComprasMonitor.Collector.Parsing;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector;

/// <summary>
/// Orquestra uma sincronização completa de um processo com o Compras.gov.br:
/// descobre a estrutura (grupos/itens), coleta propostas, chat e informativos,
/// grava o bruto de cada chamada (ApiRequest) e normaliza nas entidades de domínio.
/// Ver COMPRASGOV_API_MAPEADA.md para o mapeamento que sustenta esta implementação.
/// O parsing+upsert em si vive em <see cref="ComprasGovIngestion"/>, compartilhado com
/// o caminho de ingestão alimentado pela extensão de navegador.
/// </summary>
public sealed class ComprasGovSyncService(string connectionString)
{
    private const int MaxChatPages = 50;

    public async Task<Guid> SyncAsync(Guid processId, CancellationToken cancellationToken = default)
    {
        Guid companyId;
        string comprasGovId;
        await using (var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            var process = await lookupDb.Processes.IgnoreQueryFilters()
                .FirstOrDefaultAsync(p => p.Id == processId, cancellationToken)
                ?? throw new InvalidOperationException($"Processo {processId} não encontrado.");
            companyId = process.CompanyId;
            comprasGovId = process.ComprasGovId
                ?? throw new InvalidOperationException("Este processo ainda não possui vínculo confirmado com o Compras.gov.");
        }

        await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);

        var syncRun = new SyncRun
        {
            Id = Guid.NewGuid(),
            ProcessId = processId,
            StartedAt = DateTimeOffset.UtcNow,
            Status = SyncRunStatus.Running,
            Origem = SyncRunOrigens.Coletor,
        };
        db.SyncRuns.Add(syncRun);
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            await using var client = await ComprasGovClient.CreateAsync(comprasGovId);

            var itensResponse = await client.GetItensAsync(comprasGovId);
            await ComprasGovIngestion.RecordApiRequestAsync(
                db, processId, "comprasnet-fase-externa", "itens", ApiRequestSource.Collector,
                itensResponse.HttpStatus, itensResponse.Body, itensResponse.Headers,
                ComprasGovClient.XVersionNumber, itensResponse.ResponseTimeMs, cancellationToken);
            syncRun.EndpointsCalled++;

            var parsedItems = ItemsParser.Parse(itensResponse.Body);
            var itemIdByIdentificador = new Dictionary<string, Guid>();
            var itemIdsAlterados = new List<Guid>();

            // Grupos (tipo G) primeiro, para existirem quando um item "S" precisar do ParentItemId.
            foreach (var parsedItem in parsedItems.OrderBy(i => i.Tipo == "S" ? 1 : 0))
            {
                ComprasGovResponse? detalhamento = null;
                try
                {
                    detalhamento = await client.GetDetalhamentoAsync(comprasGovId, parsedItem.Numero);
                    await ComprasGovIngestion.RecordApiRequestAsync(
                        db, processId, "comprasnet-fase-externa", $"itens/{parsedItem.Numero}/detalhamento", ApiRequestSource.Collector,
                        detalhamento.HttpStatus, detalhamento.Body, detalhamento.Headers,
                        ComprasGovClient.XVersionNumber, detalhamento.ResponseTimeMs, cancellationToken);
                    syncRun.EndpointsCalled++;
                }
                catch
                {
                    // Detalhamento é enriquecimento — segue sem ele se a chamada falhar.
                }

                var merged = detalhamento is not null
                    ? ItemsParser.MergeDetalhamento(parsedItem, detalhamento.Body)
                    : parsedItem;

                var (itemId, _, changed) = await ComprasGovIngestion.UpsertItemAsync(db, processId, merged, itemIdByIdentificador, cancellationToken);
                itemIdByIdentificador[merged.Identificador] = itemId;
                if (changed) itemIdsAlterados.Add(itemId);
                syncRun.ItemsFound++;

                var propostasResponse = await client.GetPropostasAsync(comprasGovId, merged.Numero);
                await ComprasGovIngestion.RecordApiRequestAsync(
                    db, processId, "comprasnet-fase-externa", $"itens/{merged.Numero}/propostas", ApiRequestSource.Collector,
                    propostasResponse.HttpStatus, propostasResponse.Body, propostasResponse.Headers,
                    ComprasGovClient.XVersionNumber, propostasResponse.ResponseTimeMs, cancellationToken);
                syncRun.EndpointsCalled++;

                foreach (var parsedProposal in PropostasParser.Parse(propostasResponse.Body))
                {
                    var participantId = await ComprasGovIngestion.UpsertParticipantAsync(db, processId, parsedProposal, cancellationToken);
                    await ComprasGovIngestion.UpsertProposalAsync(db, processId, itemId, participantId, parsedProposal, cancellationToken);
                    syncRun.ProposalsFound++;
                }
            }

            if (itemIdsAlterados.Count > 0)
            {
                var itensAlterados = await db.ProcessItems.Where(i => itemIdsAlterados.Contains(i.Id)).ToListAsync(cancellationToken);
                await Alerting.AlertEngine.EvaluateItensAlteradosAsync(db, companyId, processId, itensAlterados, cancellationToken);
            }

            syncRun.MessagesNew = await CollectChatAsync(db, client, companyId, processId, comprasGovId, syncRun, cancellationToken);
            syncRun.InformativosNew = await CollectInformativosAsync(db, client, companyId, processId, comprasGovId, syncRun, cancellationToken);

            var process = await db.Processes.FirstAsync(p => p.Id == processId, cancellationToken);
            process.LastSyncAt = DateTimeOffset.UtcNow;
            if (syncRun.MessagesNew > 0)
                process.LastMessageAt = DateTimeOffset.UtcNow;

            syncRun.Status = SyncRunStatus.Succeeded;
        }
        catch (Exception ex)
        {
            syncRun.Status = SyncRunStatus.Failed;
            syncRun.ErrorMessage = ex.Message;
        }
        finally
        {
            syncRun.FinishedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }

        return syncRun.Id;
    }

    private static async Task<int> CollectChatAsync(
        Persistence.ComprasMonitorDbContext db, ComprasGovClient client, Guid companyId, Guid processId, string comprasGovId,
        SyncRun syncRun, CancellationToken cancellationToken)
    {
        var newCount = 0;

        for (var page = 0; page < MaxChatPages; page++)
        {
            var response = await client.GetChatAsync(comprasGovId, page);
            await ComprasGovIngestion.RecordApiRequestAsync(
                db, processId, "comprasnet-mensagem", $"chat?page={page}", ApiRequestSource.Collector,
                response.HttpStatus, response.Body, response.Headers,
                ComprasGovClient.XVersionNumber, response.ResponseTimeMs, cancellationToken);
            syncRun.EndpointsCalled++;

            var (pageNewCount, reachedKnownMessage, pageEmpty) = await ComprasGovIngestion.IngestChatPageAsync(
                db, companyId, processId, response.Body, cancellationToken);
            newCount += pageNewCount;

            if (pageEmpty)
                break;
            if (reachedKnownMessage)
                break;
        }

        return newCount;
    }

    private static async Task<int> CollectInformativosAsync(
        Persistence.ComprasMonitorDbContext db, ComprasGovClient client, Guid companyId, Guid processId, string comprasGovId,
        SyncRun syncRun, CancellationToken cancellationToken)
    {
        ComprasGovResponse response;
        try
        {
            response = await client.GetInformativosAsync(comprasGovId);
        }
        catch
        {
            return 0;
        }

        await ComprasGovIngestion.RecordApiRequestAsync(
            db, processId, "comprasnet-fase-externa", "informativos", ApiRequestSource.Collector,
            response.HttpStatus, response.Body, response.Headers,
            ComprasGovClient.XVersionNumber, response.ResponseTimeMs, cancellationToken);
        syncRun.EndpointsCalled++;

        return await ComprasGovIngestion.IngestInformativosAsync(db, companyId, processId, response.Body, cancellationToken);
    }
}
