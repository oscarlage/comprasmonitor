using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector;

/// <summary>
/// Sincroniza itens e resultado final de um processo via <see cref="ComprasApiClient"/> (API
/// oficial, pública, sem captcha). Upsert por (ProcessId, IdCompraItem) em
/// <see cref="ItemOficial"/> — nunca toca em ProcessItem (ver nota de classe de ItemOficial
/// sobre por que as numerações não são casadas).
/// </summary>
public sealed class ComprasApiSyncService(ComprasApiClient client)
{
    /// <summary>Mensagem gravada no histórico quando a API não conhece o idCompra.</summary>
    public const string NaoEncontradaMensagem =
        "Contratação não encontrada na API oficial. Confira UASG, modalidade, número e ano — ou o " +
        "certame é anterior à Lei 14.133, que esta API não cobre.";

    /// <summary>
    /// Retorna quantos itens foram sincronizados, ou null se a contratação não foi encontrada na
    /// API. Toda chamada vira uma linha de <see cref="SyncRun"/> (origem API oficial) — inclusive
    /// "não encontrada" e falha — para o histórico do processo mostrar o que aconteceu.
    /// </summary>
    public async Task<int?> SyncAsync(ComprasMonitorDbContext db, Guid processId, CancellationToken ct = default)
    {
        var process = await db.Processes.FirstOrDefaultAsync(p => p.Id == processId, ct);
        if (process?.ComprasGovId is null)
            return null;

        var run = new SyncRun
        {
            Id = Guid.NewGuid(), ProcessId = processId, StartedAt = DateTimeOffset.UtcNow,
            Origem = SyncRunOrigens.ApiOficial,
        };
        try
        {
            var count = await SincronizarAsync(db, process, run, ct);
            return count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // O contexto pode ter ficado com alterações inválidas (ex.: violação de índice) —
            // descarta antes de gravar a falha, senão o registro do erro falharia junto.
            db.ChangeTracker.Clear();
            run.Status = SyncRunStatus.Failed;
            run.FinishedAt = DateTimeOffset.UtcNow;
            run.ErrorMessage = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            db.SyncRuns.Add(run);
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<int?> SincronizarAsync(ComprasMonitorDbContext db, Process process, SyncRun run, CancellationToken ct)
    {
        var processId = process.Id;
        run.EndpointsCalled = 1;
        var contratacao = await client.BuscarContratacaoAsync(process.ComprasGovId!, ct);
        if (contratacao is null)
        {
            run.Status = SyncRunStatus.Succeeded;
            run.FinishedAt = DateTimeOffset.UtcNow;
            run.ErrorMessage = NaoEncontradaMensagem;
            db.SyncRuns.Add(run);
            await db.SaveChangesAsync(ct);
            return null;
        }

        // Cadastro manual só traz UASG/modalidade/número/ano — completa o que o usuário deixou
        // em branco, nunca sobrescreve o que ele digitou (mesma regra de PncpImportService).
        process.Object ??= contratacao.ObjetoCompra;
        process.OrgaoNome ??= contratacao.OrgaoEntidadeRazaoSocial;
        // Datas são do órgão e podem ser remarcadas — sempre as da última consulta. O
        // encerramento das propostas é a data do certame na ausência da abertura da sessão.
        process.PncpAberturaProposta = contratacao.DataAberturaPropostaPncp ?? process.PncpAberturaProposta;
        process.PncpEncerramentoProposta = contratacao.DataEncerramentoPropostaPncp ?? process.PncpEncerramentoProposta;

        var itens = await client.BuscarItensAsync(contratacao.IdCompra, ct);
        run.EndpointsCalled = 2;
        var agora = DateTimeOffset.UtcNow;

        // A API pode repetir o mesmo idCompraItem na mesma resposta (visto em produção em
        // 24/09/2026) — o dicionário também cobre os itens adicionados neste lote, senão o
        // segundo Add viola IX_ItensOficiais_ProcessId_IdCompraItem. Vale a última ocorrência.
        var porId = await db.ItensOficiais.Where(x => x.ProcessId == processId)
            .ToDictionaryAsync(x => x.IdCompraItem, ct);

        foreach (var item in itens)
        {
            if (!porId.TryGetValue(item.IdCompraItem, out var existing))
            {
                existing = new ItemOficial { ProcessId = processId, IdCompraItem = item.IdCompraItem };
                db.ItensOficiais.Add(existing);
                porId[item.IdCompraItem] = existing;
            }

            existing.NumeroItemCompra = item.NumeroItemCompra;
            existing.NumeroItemPncp = item.NumeroItemPncp;
            existing.NumeroGrupo = item.NumeroGrupo;
            existing.DescricaoResumida = item.DescricaoResumida;
            existing.DescricaoDetalhada = item.DescricaoDetalhada;
            existing.SituacaoCompraItem = item.SituacaoCompraItem;
            existing.SituacaoCompraItemNome = item.SituacaoCompraItemNome;
            existing.Quantidade = item.Quantidade;
            existing.ValorUnitarioEstimado = item.ValorUnitarioEstimado;
            existing.ValorTotalEstimado = item.ValorTotalEstimado;
            existing.TemResultado = item.TemResultado ?? false;
            existing.FornecedorCodigo = item.CodFornecedor;
            existing.FornecedorNome = item.NomeFornecedor;
            existing.QuantidadeResultado = item.QuantidadeResultado;
            existing.ValorUnitarioResultado = item.ValorUnitarioResultado;
            existing.ValorTotalResultado = item.ValorTotalResultado;
            existing.DataResultado = item.DataResultado;
            existing.DataAtualizacaoPncp = item.DataAtualizacaoPncp;
            existing.ConsultadoEm = agora;
        }

        run.Status = SyncRunStatus.Succeeded;
        run.FinishedAt = DateTimeOffset.UtcNow;
        run.ItemsFound = itens.Count;
        db.SyncRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return itens.Count;
    }
}
