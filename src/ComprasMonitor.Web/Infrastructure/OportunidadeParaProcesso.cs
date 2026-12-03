using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>
/// Transforma uma oportunidade dos conectores (dado público, global) num <see cref="Process"/>
/// monitorado pela empresa, com o vínculo ao portal de origem em <see cref="ProcessSource"/>.
/// Idempotente: se a empresa já adicionou a mesma oportunidade (mesmo portal + id externo,
/// índice único de ProcessSource), devolve o processo existente.
/// </summary>
public static class OportunidadeParaProcesso
{
    public static async Task<(Guid ProcessId, bool Novo)?> AdicionarAsync(
        ComprasMonitorDbContext db, Guid companyId, Guid opportunityId, CancellationToken ct = default)
    {
        var opp = await db.Opportunities.AsNoTracking().FirstOrDefaultAsync(o => o.Id == opportunityId, ct);
        if (opp is null) return null;

        var existente = await db.ProcessSources.AsNoTracking()
            .Where(s => s.Portal == opp.Portal && s.ExternalProcessId == opp.ExternalId)
            .Select(s => (Guid?)s.ProcessId).FirstOrDefaultAsync(ct);
        if (existente is { } id) return (id, false);

        string? Texto(DateTimeOffset? d) => d is { } v ? BrasiliaTime.Format(v) : null;
        var orgao = string.Join(" · ", new[] { opp.BuyerEntity, opp.BuyerUnit }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
        var processo = new Process
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            // Ano é obrigatório na edição (2000–9999); os demais campos Compras.gov ficam zerados.
            Ano = (opp.PublishedAt ?? opp.SessionAt ?? opp.FirstSeenAt).Year,
            Title = opp.Title ?? string.Join(" ", new[] { opp.Modality, opp.ProcessNumber ?? opp.ExternalId }.Where(x => !string.IsNullOrWhiteSpace(x))),
            Object = opp.Object ?? opp.Description,
            OrgaoNome = orgao.Length == 0 ? null : orgao,
            PeriodoPropostaInicioTexto = Texto(opp.ProposalStartAt),
            PeriodoPropostaFimTexto = Texto(opp.ProposalEndAt),
            DataPrevistaAberturaSessaoTexto = Texto(opp.SessionAt),
            Origin = ProcessOrigin.Conector,
            MonitoringStatus = MonitoringStatus.Interesse,
            MonitoringEnabled = true,
        };
        db.Processes.Add(processo);
        db.ProcessSources.Add(new ProcessSource
        {
            Id = Guid.NewGuid(),
            ProcessId = processo.Id,
            CompanyId = companyId,
            Portal = opp.Portal,
            Connector = opp.Connector,
            ExternalProcessId = opp.ExternalId,
            ExternalUrl = opp.DetailUrl ?? opp.SourceUrl,
            StatusPortal = opp.Status,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync(ct);
        return (processo.Id, true);
    }
}
