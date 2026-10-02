using System.Security.Claims;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Oportunidades;

/// <summary>
/// Fila de decisão das oportunidades fortes (score >= OpportunitySyncService.AlertThreshold,
/// atuais/futuras) — destino do alerta único "N oportunidades fortes encontradas". Cada uma é
/// decidida aqui: Participar (vira processo monitorado e abre o processo) ou Não participar. Some da fila o que já
/// foi adicionado aos processos ou decidido; a aba Decididas mostra o histórico e permite desfazer.
/// </summary>
public class FortesModel(ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, OportunidadeAdicionar adicionar) : PageModel
{
    public const int Limite = 200;

    [BindProperty(SupportsGet = true)] public bool Decididas { get; set; }
    [BindProperty(SupportsGet = true)] public OpportunityOrigin Origem { get; set; }
    [BindProperty(SupportsGet = true)] public OpportunitySphere? Esfera { get; set; }
    [BindProperty(SupportsGet = true)] public string? Uf { get; set; }
    [BindProperty(SupportsGet = true)] public string? Cidade { get; set; }
    public LocalFiltroModel Local { get; set; } = new(null, null, [], []);

    /// <summary>Pendentes agrupadas por esfera (Federal, Estadual, Municipal, Distrital, sem esfera).</summary>
    public IEnumerable<(string Titulo, List<Opportunity> Itens)> PorEsfera =>
        Pendentes.GroupBy(o => o.Sphere)
            .OrderBy(g => g.Key is null ? int.MaxValue : (int)g.Key)
            .Select(g => (OpportunityFilters.SphereLabel(g.Key), g.ToList()));
    public List<Opportunity> Pendentes { get; set; } = [];
    public int TotalPendentes { get; set; }
    public List<OpportunityDecision> Historico { get; set; } = [];
    /// <summary>Oportunidades do histórico que viraram processo: id da oportunidade → processo.</summary>
    public Dictionary<Guid, Guid> Processos { get; set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var semLocal = PendentesQuery(aplicarLocal: false);
        Local = new LocalFiltroModel(Uf, Cidade,
            await semLocal.Where(o => o.Uf != null).Select(o => o.Uf!).Distinct().OrderBy(x => x).ToListAsync(ct),
            await semLocal.ByUf(Uf).Where(o => o.City != null).Select(o => o.City!).Distinct().OrderBy(x => x).ToListAsync(ct));
        TotalPendentes = await PendentesQuery().CountAsync(ct);
        if (Decididas)
        {
            Historico = await db.OpportunityDecisions.AsNoTracking()
                .Include(d => d.Opportunity).Include(d => d.DecidedByUser)
                .Where(d => Esfera == null || d.Opportunity!.Sphere == Esfera)
                .Where(d => Uf == null || d.Opportunity!.Uf == Uf)
                .Where(d => Cidade == null || d.Opportunity!.City == Cidade)
                .Where(d => Origem == OpportunityOrigin.Todas
                    || (Origem == OpportunityOrigin.Pncp) == (d.Opportunity!.Portal == Domain.Connectors.PortalIds.Pncp))
                .OrderByDescending(d => d.DecidedAt).Take(Limite).ToListAsync(ct);
            var externos = Historico.Select(d => d.Opportunity!.ExternalId).Distinct().ToList();
            var fontes = await db.ProcessSources.AsNoTracking().Where(ps => externos.Contains(ps.ExternalProcessId))
                .Select(ps => new { ps.Portal, ps.ExternalProcessId, ps.ProcessId }).ToListAsync(ct);
            Processos = Historico
                .Select(d => (d.OpportunityId, Fonte: fontes.FirstOrDefault(f => f.Portal == d.Opportunity!.Portal && f.ExternalProcessId == d.Opportunity.ExternalId)))
                .Where(x => x.Fonte is not null)
                .ToDictionary(x => x.OpportunityId, x => x.Fonte!.ProcessId);
            return;
        }

        Pendentes = await PendentesQuery().Include(o => o.KeywordHits).Include(o => o.Items).AsSplitQuery()
            .OrderByDescending(o => o.RelevanceScore).ThenBy(o => o.SessionAt ?? o.ProposalEndAt)
            .Take(Limite).ToListAsync(ct);
    }

    private IQueryable<Opportunity> PendentesQuery(bool aplicarLocal = true) =>
        (aplicarLocal ? db.Opportunities.AsNoTracking().ByUf(Uf).ByCity(Cidade) : db.Opportunities.AsNoTracking())
            .Where(o => o.RelevanceScore >= OpportunitySyncService.AlertThreshold)
            .ByPeriod(OpportunityPeriod.Futuros, DateTimeOffset.UtcNow)
            .ByOrigin(Origem)
            .BySphere(Esfera)
            // ProcessSources e OpportunityDecisions já filtram pela empresa atual (query filter + RLS).
            .Where(o => !db.ProcessSources.Any(ps => ps.Portal == o.Portal && ps.ExternalProcessId == o.ExternalId))
            .Where(o => !db.OpportunityDecisions.Any(d => d.OpportunityId == o.Id));

    /// <summary>Volta para a lista já posicionada num cartão (âncora #opp-{id}), para não perder
    /// o lugar depois de decidir.</summary>
    private RedirectToPageResult VoltarParaLista(Guid? ancora) =>
        RedirectToPage(pageName: null, pageHandler: null, routeValues: new { Origem, Esfera, Uf, Cidade }, fragment: ancora is { } id ? $"opp-{id}" : null);

    public async Task<IActionResult> OnPostParticiparAsync(Guid opportunityId, CancellationToken ct)
    {
        var resultado = await adicionar.AdicionarAsync(opportunityId, ct);
        if (resultado is null) return NotFound();
        if (resultado.Erro is not null)
        {
            TempData["Erro"] = resultado.Erro;
            return VoltarParaLista(opportunityId);
        }
        await DecidirAsync(opportunityId, OpportunityDecisionType.Participar, ct);
        if (resultado.Aviso is not null)
            TempData["OficialStatus"] = resultado.Aviso;
        return RedirectToPage("/Processos/Details", new { id = resultado.ProcessId });
    }

    /// <param name="proximo">Cartão seguinte na lista — onde a página volta, já que este some.</param>
    public async Task<IActionResult> OnPostNaoParticiparAsync(Guid opportunityId, Guid? proximo, CancellationToken ct)
    {
        if (!await db.Opportunities.AnyAsync(o => o.Id == opportunityId, ct)) return NotFound();
        await DecidirAsync(opportunityId, OpportunityDecisionType.NaoParticipar, ct);
        TempData["Ok"] = "Oportunidade marcada como não participar.";
        return VoltarParaLista(proximo);
    }

    /// <summary>Volta a oportunidade para a fila. Se ela já virou processo, o processo continua —
    /// e por isso ela não reaparece nos pendentes.</summary>
    public async Task<IActionResult> OnPostDesfazerAsync(Guid decisionId, CancellationToken ct)
    {
        var decisao = await db.OpportunityDecisions.FirstOrDefaultAsync(d => d.Id == decisionId, ct);
        if (decisao is null) return NotFound();
        db.OpportunityDecisions.Remove(decisao);
        await db.SaveChangesAsync(ct);
        TempData["Ok"] = "Decisão desfeita.";
        return RedirectToPage(new { Decididas = true, Origem, Esfera, Uf, Cidade });
    }

    private async Task DecidirAsync(Guid opportunityId, OpportunityDecisionType tipo, CancellationToken ct)
    {
        var decisao = await db.OpportunityDecisions.FirstOrDefaultAsync(d => d.OpportunityId == opportunityId, ct);
        if (decisao is null)
        {
            decisao = new OpportunityDecision { Id = Guid.NewGuid(), CompanyId = currentCompany.CompanyId, OpportunityId = opportunityId };
            db.OpportunityDecisions.Add(decisao);
        }
        decisao.Decision = tipo;
        decisao.DecidedAt = DateTimeOffset.UtcNow;
        decisao.DecidedByUserId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : null;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) when (db.Entry(decisao).State == EntityState.Added)
        {
            // Duplo clique / dois usuários ao mesmo tempo: a outra decisão já foi gravada.
            db.Entry(decisao).State = EntityState.Detached;
        }
    }
}
