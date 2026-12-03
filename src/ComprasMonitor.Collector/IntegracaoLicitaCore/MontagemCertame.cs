using System.Globalization;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

/// <summary>O processo e o que o descreve: fontes por portal e a oportunidade do conector (quando houver).</summary>
public sealed record ContextoProcesso(Process Processo, IReadOnlyList<ProcessSource> Fontes, Opportunity? Oportunidade);

/// <summary>Lê do banco (contexto da empresa) tudo o que o payload de criação precisa.</summary>
public static class MontagemCertame
{
    public static async Task<ContextoProcesso?> CarregarContextoAsync(ComprasMonitorDbContext db, Guid processId, Guid? opportunityId, CancellationToken ct)
    {
        var processo = await db.Processes.AsNoTracking().FirstOrDefaultAsync(p => p.Id == processId, ct);
        if (processo is null)
            return null;
        var fontes = await db.ProcessSources.AsNoTracking().Where(s => s.ProcessId == processId).OrderBy(s => s.CreatedAt).ToListAsync(ct);

        Opportunity? oportunidade = null;
        if (opportunityId is { } id)
            oportunidade = await db.Opportunities.AsNoTracking().Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id, ct);
        else if (fontes.FirstOrDefault() is { } fonte)
            oportunidade = await db.Opportunities.AsNoTracking().Include(o => o.Items)
                .FirstOrDefaultAsync(o => o.Portal == fonte.Portal && o.ExternalId == fonte.ExternalProcessId, ct);
        return new ContextoProcesso(processo, fontes, oportunidade);
    }

    /// <summary>Primeiro texto não vazio: título e órgão são obrigatórios no LicitaCore, e "" não pode vencer um valor válido.</summary>
    private static string? Preenchido(params string?[] valores) => valores.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    public static async Task<DadosCertame?> CarregarAsync(ComprasMonitorDbContext db, AcompanhamentoLicitaCore a, CancellationToken ct)
    {
        var contexto = await CarregarContextoAsync(db, a.ProcessId, a.OpportunityId, ct);
        if (contexto is null || a.OrgaoCnpj is null)
            return null;
        var p = contexto.Processo;
        var opp = contexto.Oportunidade;
        var fonte = contexto.Fontes.FirstOrDefault();

        var oficiais = await db.ItensOficiais.AsNoTracking().Where(i => i.ProcessId == p.Id).OrderBy(i => i.NumeroItemCompra).ToListAsync(ct);
        var analise = await db.ProcessAnalyses.AsNoTracking().FirstOrDefaultAsync(x => x.ProcessId == p.Id, ct);

        string portal, externalId;
        string? conector, url;
        if (fonte is not null)
        {
            portal = fonte.Portal; conector = fonte.Connector; externalId = fonte.ExternalProcessId;
            url = fonte.ExternalUrl ?? opp?.DetailUrl ?? opp?.SourceUrl ?? p.PncpUrl;
        }
        else if (!string.IsNullOrEmpty(p.PncpId))
        {
            portal = PortalIds.Pncp; conector = null; externalId = p.PncpId; url = p.PncpUrl;
        }
        else if (!string.IsNullOrEmpty(p.ComprasGovId))
        {
            portal = PortalIds.ComprasGov; conector = null; externalId = p.ComprasGovId; url = null;
        }
        else
        {
            portal = "manual"; conector = null; externalId = p.Id.ToString("N"); url = null;
        }

        List<ItemCertame> itens;
        if (oficiais.Count > 0)
        {
            itens = oficiais.Select(i => new ItemCertame(
                (i.NumeroItemCompra ?? i.NumeroItemPncp)?.ToString(CultureInfo.InvariantCulture),
                i.DescricaoResumida ?? i.DescricaoDetalhada ?? "", i.Quantidade, null, i.ValorUnitarioEstimado)).ToList();
        }
        else
        {
            var itensProcesso = await db.ProcessItems.AsNoTracking().Where(i => i.ProcessId == p.Id && i.Tipo != "G").OrderBy(i => i.Numero).ToListAsync(ct);
            itens = itensProcesso.Count > 0
                ? itensProcesso.Select(i => new ItemCertame(i.Identificador, i.Descricao ?? i.DescricaoDetalhada ?? "", i.QuantidadeSolicitada, i.UnidadeFornecimento,
                    i.ValorEstimadoUnitario ?? i.ValorEstimado)).ToList()
                : (opp?.Items ?? []).OrderBy(i => i.Number).Select(i => new ItemCertame(i.Number.ToString(CultureInfo.InvariantCulture), i.Description, i.Quantity, i.Unit, null)).ToList();
        }

        decimal? valor = p.ValorEstimadoTotal;
        if (valor is null && oficiais.Any(i => i.ValorTotalEstimado > 0))
            valor = oficiais.Sum(i => i.ValorTotalEstimado ?? 0m);

        var capacidades = CapacidadesAcompanhamento.Para(p, contexto.Fontes, oficiais.Count > 0, analise is { Status: AnaliseStatus.Analisado });
        var datas = DatasCertame.Atuais(p, opp);

        return new DadosCertame(
            a.CompanyId, p.Id, a.OpportunityId, a.Origem == OrigemAcompanhamento.Migracao ? "migracao" : "participar",
            portal, conector, externalId, url,
            a.LocalTenantId,
            a.ResponsavelOrigem, a.ResponsavelEmail, a.ResponsavelIdentidade, a.ResponsavelNome,
            a.OrgaoCnpj, Preenchido(opp?.BuyerEntity, p.OrgaoNome) ?? "Órgão não identificado", opp?.Uf ?? p.PncpUf, opp?.City, a.OrgaoCnpjFonte,
            Preenchido(p.Title, opp?.Title) ?? $"Certame {externalId}", p.Object ?? opp?.Object ?? opp?.Description,
            p.Numero > 0 && p.Ano > 0 ? $"{p.Numero}/{p.Ano}" : p.PncpNumeroCompra ?? opp?.ProcessNumber,
            opp?.ProcessNumber, p.PncpModalidadeNome ?? opp?.Modality, valor,
            datas, itens, capacidades, p.LastSyncAt ?? a.CriadoEm);
    }
}
