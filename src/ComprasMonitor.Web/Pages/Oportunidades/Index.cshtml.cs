using System.Security.Claims;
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
    ComprasMonitorDbContext db,
    IOportunidadeAdicionar adicionar,
    ComprasMonitor.Collector.Extracao.ExtracaoOptions extracaoOpcoes,
    OportunidadeParticipar participar,
    ComprasMonitor.Collector.IntegracaoLicitaCore.AcompanhamentoOptions acompOpcoes) : PageModel
{
    public List<Opportunity> Oportunidades { get; set; } = [];
    /// <summary>Resumo da extração de dados por oportunidade exibida (só contadores — o detalhe
    /// fica em /Oportunidades/Extracao, para não pesar a listagem).</summary>
    public Dictionary<Guid, ExtracaoEdital> Extracoes { get; set; } = [];
    public bool ExtracaoAtiva => extracaoOpcoes.Ativa;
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

    /// <summary>Grupos exibidos: por dia de coleta (padrão) ou por esfera (Federal, Estadual,
    /// Municipal, Distrital e, por último, os murais sem esfera).</summary>
    public IEnumerable<(string Titulo, List<Opportunity> Itens)> Grupos => AgruparEsfera
        ? Oportunidades
            .OrderByDescending(o => o.RelevanceScore).ThenByDescending(o => o.LastSeenAt)
            .GroupBy(o => o.Sphere)
            .OrderBy(g => g.Key is null ? int.MaxValue : (int)g.Key)
            .Select(g => (OpportunityFilters.SphereLabel(g.Key), g.ToList()))
        : PorDataDeColeta.Select(g => ($"Coletadas em {g.Key:dd/MM/yyyy}", g.ToList()));

    public string? Portal { get; set; }
    public OpportunitySourceType? SourceType { get; set; }
    public string? Status { get; set; }
    public int MinScore { get; set; }
    public OpportunityPeriod Periodo { get; set; }
    public string? Busca { get; set; }
    public bool ComPalavraChave { get; set; }
    public OpportunityOrigin Origem { get; set; }
    public List<OpportunitySphere> Esfera { get; set; } = [];
    public bool AgruparEsfera { get; set; }
    public LocalFiltroModel Local { get; set; } = new([], [], [], []);
    public DateOnly? CertameDe { get; set; }
    public DateOnly? CertameAte { get; set; }
    /// <summary>Intervalo do dia de coleta (primeira vez vista). A lista mostra só as 100 mais
    /// recentes, então sem ele os dias mais antigos ficam inalcançáveis.</summary>
    public DateOnly? ColetaDe { get; set; }
    public DateOnly? ColetaAte { get; set; }

    public List<string> StatusDisponiveis { get; set; } = [];

    public async Task OnGetAsync(
        string? portal, OpportunitySourceType? sourceType, string? status, int minScore = 0,
        OpportunityPeriod periodo = OpportunityPeriod.Futuros, string? busca = null, bool comPalavraChave = false,
        DateOnly? certameDe = null, DateOnly? certameAte = null, OpportunityOrigin origem = OpportunityOrigin.Todas,
        List<OpportunitySphere>? esfera = null, bool agruparEsfera = false, List<string>? uf = null, List<string>? cidade = null,
        DateOnly? coletaDe = null, DateOnly? coletaAte = null)
    {
        uf = uf?.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList() ?? [];
        cidade = cidade?.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList() ?? [];
        Origem = origem;
        Esfera = esfera?.Distinct().ToList() ?? [];
        AgruparEsfera = agruparEsfera;
        CertameDe = certameDe;
        CertameAte = certameAte;
        ColetaDe = coletaDe;
        ColetaAte = coletaAte;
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

        var query = db.Opportunities.Include(o => o.KeywordHits).Include(o => o.Items).AsSplitQuery().AsQueryable()
            .ByPeriod(Periodo, DateTimeOffset.UtcNow)
            .BySearch(Busca)
            .ByKeywordHit(ComPalavraChave)
            .ByOrigin(Origem)
            .BySphere(Esfera)
            // Datas digitadas são dias de Brasília; o banco guarda UTC.
            .ByCertameDate(
                CertameDe is { } de ? BrasiliaTime.ToUtc(de.ToDateTime(TimeOnly.MinValue)) : null,
                CertameAte is { } ate ? BrasiliaTime.ToUtc(ate.AddDays(1).ToDateTime(TimeOnly.MinValue)) : null);

        if (ColetaDe is { } coletaInicio)
        {
            var inicio = BrasiliaTime.ToUtc(coletaInicio.ToDateTime(TimeOnly.MinValue));
            query = query.Where(o => o.FirstSeenAt >= inicio);
        }
        if (ColetaAte is { } coletaFim)
        {
            var fim = BrasiliaTime.ToUtc(coletaFim.AddDays(1).ToDateTime(TimeOnly.MinValue));
            query = query.Where(o => o.FirstSeenAt < fim);
        }
        if (Portal is not null)
            query = query.Where(o => o.Portal == Portal);
        if (SourceType is not null)
            query = query.Where(o => o.SourceType == SourceType);
        if (Status is not null)
            query = query.Where(o => o.Status == Status);
        if (MinScore > 0)
            query = query.Where(o => o.RelevanceScore >= MinScore);

        // Opções de UFs/cidades = o que existe na lista com os demais filtros aplicados.
        var ufs = await query.Where(o => o.Uf != null).Select(o => o.Uf!).Distinct().OrderBy(x => x).ToListAsync();
        var cidades = await query.ByUf(uf).Where(o => o.City != null).Select(o => o.City!).Distinct().OrderBy(x => x).ToListAsync();
        Local = new LocalFiltroModel(uf, cidade, ufs, cidades);
        query = query.ByUf(uf).ByCity(cidade);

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

        var oppIds = Oportunidades.Select(o => o.Id).ToList();
        Extracoes = await db.ExtracoesEditais.AsNoTracking()
            .Where(e => oppIds.Contains(e.OpportunityId))
            .Select(e => new ExtracaoEdital
            {
                Id = e.Id, OpportunityId = e.OpportunityId, Situacao = e.Situacao, ConcluidaEm = e.ConcluidaEm,
                QtdEmails = e.QtdEmails, QtdTelefones = e.QtdTelefones, QtdResponsaveis = e.QtdResponsaveis,
                QtdOrganizacoes = e.QtdOrganizacoes, Sincronizacao = e.Sincronizacao,
                RegimeDeclarado = e.RegimeDeclarado, SituacaoRegime = e.SituacaoRegime
            })
            .ToDictionaryAsync(e => e.OpportunityId);
    }

    /// <summary>Extração manual de um edital (ou reprocessamento): vai para o topo da fila do worker.</summary>
    public async Task<IActionResult> OnPostExtrairAsync(Guid opportunityId, CancellationToken ct)
    {
        await ComprasMonitor.Collector.Extracao.ExtracaoService.SolicitarAsync(db, opportunityId, DateTimeOffset.UtcNow, ct);
        TempData["Info"] = MensagemExtracao(1);
        return RedirectToPage();
    }

    /// <summary>Extração em lote dos editais selecionados na lista (até 100, o tamanho da página).</summary>
    public async Task<IActionResult> OnPostExtrairLoteAsync(List<Guid> ids, CancellationToken ct)
    {
        var selecionados = ids.Distinct().Take(100).ToList();
        foreach (var id in selecionados)
            await ComprasMonitor.Collector.Extracao.ExtracaoService.SolicitarAsync(db, id, DateTimeOffset.UtcNow, ct);
        TempData[selecionados.Count == 0 ? "Erro" : "Info"] = selecionados.Count == 0
            ? "Selecione ao menos uma oportunidade para extrair."
            : MensagemExtracao(selecionados.Count);
        return RedirectToPage();
    }

    private string MensagemExtracao(int total) => ExtracaoAtiva
        ? $"{total} extração(ões) no topo da fila — o resultado aparece em alguns minutos."
        : $"{total} extração(ões) registrada(s), mas o extrator está desativado neste ambiente.";

    /// <summary>Adiciona a oportunidade aos processos monitorados e abre o processo criado (ou o
    /// já existente, se a empresa já a tinha adicionado).</summary>
    public async Task<IActionResult> OnPostAdicionarAsync(Guid opportunityId, CancellationToken ct)
    {
        if (acompOpcoes.Ativo)
        {
            // Com a integração ligada, adicionar é participar: cria também a Oportunidade no LicitaCore.
            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid)) return Forbid();
            var r = await participar.ParticiparOportunidadeAsync(
                uid, User.HasClaim(c => c.Type == AppClaimTypes.TrialExpiresAt), opportunityId, null, true, true, ct);
            if (r.Situacao == SituacaoParticipar.NaoEncontrada) return NotFound();
            if (r.ProcessId is null)
            {
                TempData["Erro"] = r.Erro;
                return RedirectToPage();
            }
            TempData[r.Situacao is SituacaoParticipar.Falha or SituacaoParticipar.Revisao ? "Erro" : "Info"] = r.Situacao switch
            {
                SituacaoParticipar.Entregue => "Oportunidade adicionada e criada no LicitaCore.",
                SituacaoParticipar.RequerCnpj => "Oportunidade adicionada. Informe o CNPJ do órgão para enviar ao LicitaCore.",
                SituacaoParticipar.Aguardando => "Oportunidade adicionada. O envio ao LicitaCore será tentado de novo automaticamente.",
                _ => "Oportunidade adicionada, mas o envio ao LicitaCore pede atenção: " + r.Erro,
            };
            return RedirectToPage("/Oportunidades/Envios");
        }
        var resultado = await adicionar.AdicionarAsync(opportunityId, ct);
        if (resultado is null) return NotFound();
        if (resultado.Erro is not null)
        {
            TempData["Erro"] = resultado.Erro;
            return RedirectToPage();
        }
        if (resultado.Aviso is not null)
            TempData["OficialStatus"] = resultado.Aviso;
        return RedirectToPage("/Processos/Details", new { id = resultado.ProcessId });
    }
}
