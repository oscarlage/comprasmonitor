using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Oportunidades;

/// <summary>
/// Lista as oportunidades apuradas pelos conectores, com filtro por período (futuros/histórico),
/// busca livre, "só com palavra-chave encontrada", portal, fonte, status e relevância — o "resultado" do que os conectores
/// descobriram, para revisão humana. Padrão é "futuros": a maior parte da base é histórico.
/// </summary>
public class IndexModel(
    ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany,
    ComprasMonitor.Collector.ConnectorProcessSyncService conectorSync, ComprasMonitor.Collector.PncpImportService pncpImport,
    ILogger<IndexModel> logger) : PageModel
{
    public List<Opportunity> Oportunidades { get; set; } = [];
    /// <summary>Oportunidades da lista que a empresa já adicionou aos processos: chave
    /// "portal|idExterno" → processo.</summary>
    public Dictionary<string, Guid> Adicionadas { get; set; } = [];
    public static string Chave(string portal, string externalId) => $"{portal}|{externalId}";
    public int Total { get; set; }

    /// <summary>Oportunidades agrupadas pelo dia (Brasília) em que foram coletadas pela primeira
    /// vez, dias mais recentes primeiro; dentro do dia, por relevância.</summary>
    public IEnumerable<IGrouping<DateOnly, Opportunity>> PorDataDeColeta =>
        Oportunidades
            .OrderByDescending(o => o.RelevanceScore).ThenByDescending(o => o.LastSeenAt)
            .GroupBy(o => BrasiliaTime.Date(o.FirstSeenAt))
            .OrderByDescending(g => g.Key);

    public string? Portal { get; set; }
    public OpportunitySourceType? SourceType { get; set; }
    public string? Status { get; set; }
    public int MinScore { get; set; }
    public OpportunityPeriod Periodo { get; set; }
    public string? Busca { get; set; }
    public bool ComPalavraChave { get; set; }
    public DateOnly? CertameDe { get; set; }
    public DateOnly? CertameAte { get; set; }

    public List<string> StatusDisponiveis { get; set; } = [];

    public async Task OnGetAsync(
        string? portal, OpportunitySourceType? sourceType, string? status, int minScore = 0,
        OpportunityPeriod periodo = OpportunityPeriod.Futuros, string? busca = null, bool comPalavraChave = false,
        DateOnly? certameDe = null, DateOnly? certameAte = null)
    {
        CertameDe = certameDe;
        CertameAte = certameAte;
        ComPalavraChave = comPalavraChave;
        Periodo = periodo;
        Busca = string.IsNullOrWhiteSpace(busca) ? null : busca.Trim();
        Portal = string.IsNullOrWhiteSpace(portal) ? null : portal;
        SourceType = sourceType;
        Status = string.IsNullOrWhiteSpace(status) ? null : status;
        MinScore = minScore;

        // Status é texto livre por portal (cada um usa seus próprios rótulos — ver Opportunity.Status),
        // então o filtro lista o que existe de fato na base em vez de um enum fixo.
        StatusDisponiveis = await db.Opportunities
            .Where(o => o.Status != null)
            .Select(o => o.Status!)
            .Distinct()
            .OrderBy(s => s)
            .ToListAsync();

        var query = db.Opportunities.Include(o => o.KeywordHits).AsQueryable()
            .ByPeriod(Periodo, DateTimeOffset.UtcNow)
            .BySearch(Busca)
            .ByKeywordHit(ComPalavraChave)
            // Datas digitadas são dias de Brasília; o banco guarda UTC.
            .ByCertameDate(
                CertameDe is { } de ? BrasiliaTime.ToUtc(de.ToDateTime(TimeOnly.MinValue)) : null,
                CertameAte is { } ate ? BrasiliaTime.ToUtc(ate.AddDays(1).ToDateTime(TimeOnly.MinValue)) : null);

        if (Portal is not null)
            query = query.Where(o => o.Portal == Portal);
        if (SourceType is not null)
            query = query.Where(o => o.SourceType == SourceType);
        if (Status is not null)
            query = query.Where(o => o.Status == Status);
        if (MinScore > 0)
            query = query.Where(o => o.RelevanceScore >= MinScore);

        Total = await query.CountAsync();
        // Mais recentes primeiro: a página agrupa por dia de coleta (ver PorDataDeColeta).
        Oportunidades = await query
            .OrderByDescending(o => o.FirstSeenAt)
            .ThenByDescending(o => o.RelevanceScore)
            .Take(100)
            .ToListAsync();

        var ids = Oportunidades.Select(o => o.ExternalId).Distinct().ToList();
        Adicionadas = (await db.ProcessSources.AsNoTracking()
                .Where(ps => ids.Contains(ps.ExternalProcessId))
                .Select(ps => new { ps.Portal, ps.ExternalProcessId, ps.ProcessId })
                .ToListAsync())
            .GroupBy(x => Chave(x.Portal, x.ExternalProcessId))
            .ToDictionary(g => g.Key, g => g.First().ProcessId);
    }

    /// <summary>Adiciona a oportunidade aos processos monitorados e abre o processo criado (ou o
    /// já existente, se a empresa já a tinha adicionado).</summary>
    public async Task<IActionResult> OnPostAdicionarAsync(Guid opportunityId, CancellationToken ct)
    {
        // Oportunidade do PNCP vira processo PNCP (mesmo caminho da aba Busca no PNCP): preenche
        // os metadados PNCP e respeita o índice único (CompanyId, PncpId).
        var pncpId = await db.Opportunities.Where(o => o.Id == opportunityId && o.Portal == ComprasMonitor.Domain.Connectors.PortalIds.Pncp)
            .Select(o => o.ExternalId).FirstOrDefaultAsync(ct);
        if (pncpId is not null)
        {
            try { return RedirectToPage("/Processos/Details", new { id = await pncpImport.ImportAsync(pncpId, ct) }); }
            catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or System.ComponentModel.DataAnnotations.ValidationException
                || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Falha ao importar oportunidade PNCP {PncpId}", pncpId);
                TempData["Erro"] = "Não foi possível confirmar os dados no PNCP. A oportunidade não foi adicionada; tente novamente.";
                return RedirectToPage();
            }
        }

        var resultado = await OportunidadeParaProcesso.AdicionarAsync(db, currentCompany.CompanyId, opportunityId, ct);
        if (resultado is not { } r) return NotFound();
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
        return RedirectToPage("/Processos/Details", new { id = r.ProcessId });
    }
}
