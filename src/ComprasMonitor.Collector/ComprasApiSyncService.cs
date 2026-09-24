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
    /// <summary>Retorna quantos itens foram sincronizados, ou null se a contratação não foi encontrada na API.</summary>
    public async Task<int?> SyncAsync(ComprasMonitorDbContext db, Guid processId, CancellationToken ct = default)
    {
        var process = await db.Processes.FirstOrDefaultAsync(p => p.Id == processId, ct);
        if (process?.ComprasGovId is null)
            return null;

        var contratacao = await client.BuscarContratacaoAsync(process.ComprasGovId, ct);
        if (contratacao is null)
            return null;

        // Cadastro manual só traz UASG/modalidade/número/ano — completa o que o usuário deixou
        // em branco, nunca sobrescreve o que ele digitou (mesma regra de PncpImportService).
        process.Object ??= contratacao.ObjetoCompra;
        process.OrgaoNome ??= contratacao.OrgaoEntidadeRazaoSocial;

        var itens = await client.BuscarItensAsync(contratacao.IdCompra, ct);
        var agora = DateTimeOffset.UtcNow;

        foreach (var item in itens)
        {
            var existing = await db.ItensOficiais.FirstOrDefaultAsync(
                x => x.ProcessId == processId && x.IdCompraItem == item.IdCompraItem, ct);
            if (existing is null)
            {
                existing = new ItemOficial { ProcessId = processId, IdCompraItem = item.IdCompraItem };
                db.ItensOficiais.Add(existing);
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

        await db.SaveChangesAsync(ct);
        return itens.Count;
    }
}
