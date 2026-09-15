using ComprasMonitor.Collector.Connectors;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ComprasMonitor.Collector;

public sealed class PncpImportService(ComprasMonitorDbContext db, ICurrentCompanyAccessor company, PncpClient client)
{
    public async Task<Guid> ImportAsync(string pncpId, CancellationToken ct = default)
    {
        // Busca novamente na fonte: o formulário envia apenas a identidade, nunca metadados confiáveis.
        var compra = await client.GetCompraAsync(pncpId, ct);
        var existing = await db.Processes.FirstOrDefaultAsync(p => p.PncpId == compra.NumeroControlePNCP, ct);
        if (existing is not null) return existing.Id;
        var process = new Process
        {
            Id = Guid.NewGuid(), CompanyId = company.CompanyId, PncpId = compra.NumeroControlePNCP,
            Ano = compra.AnoCompra, Origin = ProcessOrigin.Pncp,
            Title = $"{compra.ModalidadeNome} {compra.NumeroCompra}/{compra.AnoCompra}",
            Object = compra.ObjetoCompra, OrgaoNome = compra.OrgaoEntidade.RazaoSocial,
            PncpUnidadeCodigo = compra.UnidadeOrgao.CodigoUnidade, PncpUf = compra.UnidadeOrgao.UfSigla,
            PncpNumeroCompra = compra.NumeroCompra, PncpModalidadeNome = compra.ModalidadeNome,
            PncpAberturaProposta = compra.DataAberturaProposta, PncpEncerramentoProposta = compra.DataEncerramentoProposta,
            PncpConsultadoEm = DateTimeOffset.UtcNow, PncpUrl = compra.PortalUrl,
            MonitoringStatus = MonitoringStatus.Interesse, MonitoringEnabled = true
        };
        db.Processes.Add(process);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Processes_CompanyId_PncpId" })
        {
            db.Entry(process).State = EntityState.Detached;
            return await db.Processes.Where(p => p.PncpId == compra.NumeroControlePNCP).Select(p => p.Id).SingleAsync(ct);
        }

        await ProcessSourceUpsert.EnsureAsync(
            db, process.Id, company.CompanyId, PortalIds.Pncp, ConnectorIds.PncpApi,
            process.PncpId, process.PncpUrl, process.PncpConsultadoEm, ct);
        await db.SaveChangesAsync(ct);
        return process.Id;
    }
}
