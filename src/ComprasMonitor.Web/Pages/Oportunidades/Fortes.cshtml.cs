using System.Security.Claims;
using ComprasMonitor.Collector.Integracao.Cowork;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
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
public class FortesModel(
    ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, IOportunidadeAdicionar adicionar,
    AnaliseService analise, CoworkOptions cowork,
    ComprasMonitor.Collector.Extracao.ExtracaoOptions extracaoOpcoes,
    OportunidadeParticipar participar, AcompanhamentoOptions acompOpcoes) : PageModel
{
    /// <summary>Tempo total que o Participar em lote gasta tentando enviar na hora; o resto fica para o serviço de fundo.</summary>
    private static readonly TimeSpan OrcamentoLote = TimeSpan.FromSeconds(15);

    /// <summary>Participar cria a Oportunidade no LicitaCore (LICITACORE_PROCESSOS_ATIVO). Desligado, a tela é a de sempre.</summary>
    public bool Integra => acompOpcoes.Ativo;
    /// <summary>Motivo pelo qual esta empresa/usuário não pode participar (empresa sem LicitaCore, demo...). Nulo = pode.</summary>
    public string? AvisoParticipar { get; set; }
    public int AguardandoCnpj { get; set; }
    /// <summary>Oportunidades pendentes cujo CNPJ do órgão já foi resolvido: as demais mostram o campo "CNPJ do órgão".</summary>
    public HashSet<Guid> CnpjResolvido { get; set; } = [];
    /// <summary>Histórico: oportunidade → acompanhamento no LicitaCore (só com a integração ligada).</summary>
    public Dictionary<Guid, AcompanhamentoLicitaCore> Acompanhamentos { get; set; } = [];

    private Guid? UsuarioId => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private bool Trial => User.HasClaim(c => c.Type == AppClaimTypes.TrialExpiresAt);

    private async Task CarregarIntegracaoAsync(CancellationToken ct)
    {
        AguardandoCnpj = await db.AcompanhamentosLicitaCore.CountAsync(
            a => a.Estado == EstadoAcompanhamento.Ativo && a.EnvioCriacao == SituacaoEnvioCriacao.RequerCnpj, ct);
        if (!Trial && UsuarioId is { } uid)
            AvisoParticipar = (await participar.VerificarAsync(uid, false, ct)).Erro;
    }

    public const int Limite = 200;

    [BindProperty(SupportsGet = true)] public bool Decididas { get; set; }
    /// <summary>Aba "Em análise": oportunidades à espera do apoio do fabricante para decidir.</summary>
    [BindProperty(SupportsGet = true)] public bool EmAnalise { get; set; }
    [BindProperty(SupportsGet = true)] public OpportunityOrigin Origem { get; set; }
    [BindProperty(SupportsGet = true)] public List<OpportunitySphere> Esfera { get; set; } = [];
    [BindProperty(SupportsGet = true)] public List<string> Uf { get; set; } = [];
    [BindProperty(SupportsGet = true)] public List<string> Cidade { get; set; } = [];
    /// <summary>Período da data do certame (dias de Brasília, inclusivos).</summary>
    [BindProperty(SupportsGet = true)] public DateOnly? CertameDe { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? CertameAte { get; set; }
    public LocalFiltroModel Local { get; set; } = new([], [], [], []);

    /// <summary>Filtros atuais como pares nome/valor (listas viram o nome repetido) — para os
    /// campos ocultos dos forms POST e para os links/redirects que preservam a filtragem.</summary>
    public IEnumerable<KeyValuePair<string, string?>> FiltroCampos(bool comDatas = true)
    {
        yield return new("Origem", Origem.ToString());
        foreach (var e in Esfera) yield return new("Esfera", e.ToString());
        foreach (var u in Uf) yield return new("Uf", u);
        foreach (var c in Cidade) yield return new("Cidade", c);
        if (comDatas && CertameDe is { } de) yield return new("CertameDe", de.ToString("yyyy-MM-dd"));
        if (comDatas && CertameAte is { } ate) yield return new("CertameAte", ate.ToString("yyyy-MM-dd"));
    }

    /// <summary>URL desta página com os filtros atuais.</summary>
    public string Link(bool decididas, bool comDatas = true, string? fragmento = null, bool emAnalise = false)
    {
        var campos = FiltroCampos(comDatas);
        if (decididas) campos = campos.Prepend(new("Decididas", "true"));
        else if (emAnalise) campos = campos.Prepend(new("EmAnalise", "true"));
        return Url.Page("/Oportunidades/Fortes") + QueryString.Create(campos) + (fragmento is null ? "" : $"#{fragmento}");
    }

    /// <summary>Pendentes agrupadas por esfera (Federal, Estadual, Municipal, Distrital, sem esfera).</summary>
    public IEnumerable<(string Titulo, List<Opportunity> Itens)> PorEsfera =>
        Pendentes.GroupBy(o => o.Sphere)
            .OrderBy(g => g.Key is null ? int.MaxValue : (int)g.Key)
            .Select(g => (OpportunityFilters.SphereLabel(g.Key), g.ToList()));
    public List<Opportunity> Pendentes { get; set; } = [];
    public int TotalPendentes { get; set; }
    public int TotalEmAnalise { get; set; }
    public List<OpportunityDecision> Historico { get; set; } = [];
    /// <summary>Oportunidades do histórico que viraram processo: id da oportunidade → processo.</summary>
    public Dictionary<Guid, Guid> Processos { get; set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (Integra)
            await CarregarIntegracaoAsync(ct);
        var semLocal = PendentesQuery(aplicarLocal: false);
        Local = new LocalFiltroModel(Uf, Cidade,
            await semLocal.Where(o => o.Uf != null).Select(o => o.Uf!).Distinct().OrderBy(x => x).ToListAsync(ct),
            await semLocal.ByUf(Uf).Where(o => o.City != null).Select(o => o.City!).Distinct().OrderBy(x => x).ToListAsync(ct));
        TotalPendentes = await PendentesQuery().CountAsync(ct);
        TotalEmAnalise = await db.OpportunityDecisions.CountAsync(d => d.Decision == OpportunityDecisionType.EmAnalise, ct);
        if (Decididas || EmAnalise)
        {
            DateTimeOffset? de = CertameDe is { } d0 ? BrasiliaTime.ToUtc(d0.ToDateTime(TimeOnly.MinValue)) : null;
            DateTimeOffset? ateExclusivo = CertameAte is { } d1 ? BrasiliaTime.ToUtc(d1.AddDays(1).ToDateTime(TimeOnly.MinValue)) : null;
            var decisoes = db.OpportunityDecisions.AsNoTracking()
                .Where(d => Decididas ? d.Decision != OpportunityDecisionType.EmAnalise : d.Decision == OpportunityDecisionType.EmAnalise);
            Historico = await decisoes
                .Include(d => d.Opportunity).Include(d => d.DecidedByUser)
                .Where(d => Esfera.Count == 0 || (d.Opportunity!.Sphere != null && Esfera.Contains(d.Opportunity.Sphere.Value)))
                .Where(d => Uf.Count == 0 || (d.Opportunity!.Uf != null && Uf.Contains(d.Opportunity.Uf)))
                .Where(d => Cidade.Count == 0 || (d.Opportunity!.City != null && Cidade.Contains(d.Opportunity.City)))
                .Where(d => de == null || (d.Opportunity!.SessionAt ?? d.Opportunity.ProposalEndAt) >= de)
                .Where(d => ateExclusivo == null || (d.Opportunity!.SessionAt ?? d.Opportunity.ProposalEndAt) < ateExclusivo)
                .Where(d => Origem == OpportunityOrigin.Todas
                    || (Origem == OpportunityOrigin.Pncp) == (d.Opportunity!.Portal == Domain.Connectors.PortalIds.Pncp))
                .OrderByDescending(d => d.DecidedAt).Take(Limite).ToListAsync(ct);
            if (EmAnalise && !Decididas)
            {
                // Mais urgente primeiro: o prazo do certame é o que força a decisão.
                Historico = Historico.OrderBy(d => d.Opportunity!.SessionAt ?? d.Opportunity.ProposalEndAt ?? DateTimeOffset.MaxValue).ToList();
                return;
            }
            var externos = Historico.Select(d => d.Opportunity!.ExternalId).Distinct().ToList();
            var fontes = await db.ProcessSources.AsNoTracking().Where(ps => externos.Contains(ps.ExternalProcessId))
                .Select(ps => new { ps.Portal, ps.ExternalProcessId, ps.ProcessId }).ToListAsync(ct);
            Processos = Historico
                .Select(d => (d.OpportunityId, Fonte: fontes.FirstOrDefault(f => f.Portal == d.Opportunity!.Portal && f.ExternalProcessId == d.Opportunity.ExternalId)))
                .Where(x => x.Fonte is not null)
                .ToDictionary(x => x.OpportunityId, x => x.Fonte!.ProcessId);
            if (Integra && Processos.Count > 0)
            {
                var processoIds = Processos.Values.Distinct().ToList();
                var acomps = await db.AcompanhamentosLicitaCore.AsNoTracking().Where(a => processoIds.Contains(a.ProcessId)).ToListAsync(ct);
                Acompanhamentos = Processos
                    .Select(x => (x.Key, Acomp: acomps.FirstOrDefault(a => a.ProcessId == x.Value)))
                    .Where(x => x.Acomp is not null)
                    .ToDictionary(x => x.Key, x => x.Acomp!);
            }
            return;
        }

        Pendentes = await PendentesQuery().Include(o => o.KeywordHits).Include(o => o.Items).AsSplitQuery()
            .OrderByDescending(o => o.RelevanceScore).ThenBy(o => o.SessionAt ?? o.ProposalEndAt)
            .Take(Limite).ToListAsync(ct);
        if (Integra && Pendentes.Count > 0)
        {
            var resolvidos = await ResolucaoCnpjOrgao.ResolverAsync(db, Pendentes.Select(ResolucaoCnpjOrgao.EntradaDeOportunidade).ToList(), ct);
            CnpjResolvido = [.. resolvidos.Keys];
        }
    }

    private IQueryable<Opportunity> PendentesQuery(bool aplicarLocal = true) =>
        (aplicarLocal ? db.Opportunities.AsNoTracking().ByUf(Uf).ByCity(Cidade) : db.Opportunities.AsNoTracking())
            // Datas digitadas são dias de Brasília; o banco guarda UTC.
            .ByCertameDate(
                CertameDe is { } de ? BrasiliaTime.ToUtc(de.ToDateTime(TimeOnly.MinValue)) : null,
                CertameAte is { } ate ? BrasiliaTime.ToUtc(ate.AddDays(1).ToDateTime(TimeOnly.MinValue)) : null)
            .Pendentes(db, DateTimeOffset.UtcNow)
            .ByOrigin(Origem)
            .BySphere(Esfera);

    /// <summary>Volta para a lista já posicionada num cartão (âncora #opp-{id}), para não perder
    /// o lugar depois de decidir.</summary>
    private RedirectResult VoltarParaLista(Guid? ancora) =>
        Redirect(Link(decididas: false, fragmento: ancora is { } id ? $"opp-{id}" : null, emAnalise: EmAnalise));

    /// <summary>"Analisar": a empresa vai buscar apoio do fabricante antes de decidir. Sai da fila
    /// (e dos alertas) e espera na aba Em análise.</summary>
    public async Task<IActionResult> OnPostAnalisarAsync(Guid opportunityId, Guid? proximo, CancellationToken ct)
    {
        if (!await db.Opportunities.AnyAsync(o => o.Id == opportunityId, ct)) return NotFound();
        await DecidirAsync(opportunityId, OpportunityDecisionType.EmAnalise, ct);
        TempData["Ok"] = "Oportunidade em análise — decida depois na aba Em análise.";
        return VoltarParaLista(proximo);
    }

    public async Task<IActionResult> OnPostParticiparAsync(Guid opportunityId, string? cnpjOrgao, CancellationToken ct)
    {
        if (Integra)
            return await ParticiparIntegradoAsync(opportunityId, cnpjOrgao, ct);
        var resultado = await adicionar.AdicionarAsync(opportunityId, ct);
        if (resultado is null) return NotFound();
        if (resultado.Erro is not null)
        {
            TempData["Erro"] = resultado.Erro;
            return VoltarParaLista(opportunityId);
        }
        await DecidirAsync(opportunityId, OpportunityDecisionType.Participar, ct);
        await EnfileirarAnaliseAsync(resultado.ProcessId!.Value, ct);
        if (resultado.Aviso is not null)
            TempData["OficialStatus"] = resultado.Aviso;
        return RedirectToPage("/Processos/Details", new { id = resultado.ProcessId });
    }

    /// <summary>
    /// Participar com a integração ligada: registra a decisão e o acompanhamento e tenta criar a Oportunidade no
    /// LicitaCore na hora (tempo curto). O que não for enviado fica na fila, visível em /Oportunidades/Envios.
    /// </summary>
    private async Task<IActionResult> ParticiparIntegradoAsync(Guid opportunityId, string? cnpjOrgao, CancellationToken ct)
    {
        var uid = UsuarioId;
        if (uid is null) return Forbid();
        var r = await participar.ParticiparOportunidadeAsync(uid.Value, Trial, opportunityId, cnpjOrgao, true, true, ct);
        switch (r.Situacao)
        {
            case SituacaoParticipar.NaoEncontrada:
                return NotFound();
            case SituacaoParticipar.Bloqueado or SituacaoParticipar.CnpjInvalido or SituacaoParticipar.Falha when r.ProcessId is null:
                TempData["Erro"] = r.Erro;
                return VoltarParaLista(opportunityId);
        }
        await EnfileirarAnaliseAsync(r.ProcessId!.Value, ct);
        TempData[r.Situacao is SituacaoParticipar.Falha or SituacaoParticipar.Revisao ? "Erro" : "Ok"] = r.Situacao switch
        {
            SituacaoParticipar.Entregue => "Oportunidade criada no LicitaCore.",
            SituacaoParticipar.RequerCnpj => "Participação registrada. Informe o CNPJ do órgão para enviar ao LicitaCore.",
            SituacaoParticipar.Aguardando => "Participação registrada. O envio ao LicitaCore será tentado de novo automaticamente.",
            SituacaoParticipar.Revisao => "Participação registrada, mas o LicitaCore pediu revisão: " + r.Erro,
            _ => "Participação registrada, mas o envio ao LicitaCore falhou: " + r.Erro,
        } + (r.Aviso is null ? "" : " " + r.Aviso);
        return RedirectToPage("/Oportunidades/Envios");
    }

    /// <summary>
    /// Decisão em lote das oportunidades marcadas. "Participar" cria um processo por oportunidade
    /// (as do PNCP com os dados da coleta, completadas em segundo plano) e continua na lista com um
    /// resumo — não abre cada processo. Falha numa não impede as demais.
    /// </summary>
    public async Task<IActionResult> OnPostLoteAsync(Guid[] selecionadas, string acao, CancellationToken ct)
    {
        var ids = selecionadas.Distinct().ToList();
        if (ids.Count == 0)
        {
            TempData["Erro"] = "Nenhuma oportunidade selecionada.";
            return VoltarParaLista(null);
        }

        if (acao == "extrair")
        {
            // Mesmo limite da extração em lote da aba Conectores; a decisão de participar continua pendente.
            var selecionados = ids.Take(100).ToList();
            foreach (var id in selecionados)
                await ComprasMonitor.Collector.Extracao.ExtracaoService.SolicitarAsync(db, id, DateTimeOffset.UtcNow, ct);
            TempData["Ok"] = extracaoOpcoes.Ativa
                ? $"{selecionados.Count} extração(ões) no topo da fila — o resultado aparece em alguns minutos."
                : $"{selecionados.Count} extração(ões) registrada(s), mas o extrator está desativado neste ambiente.";
            return VoltarParaLista(null);
        }

        if (acao == "analisar")
        {
            var existentes = await db.Opportunities.Where(o => ids.Contains(o.Id)).Select(o => o.Id).ToListAsync(ct);
            foreach (var id in existentes)
                await DecidirAsync(id, OpportunityDecisionType.EmAnalise, ct);
            TempData["Ok"] = $"{existentes.Count} oportunidade(s) em análise — decida depois na aba Em análise.";
            return VoltarParaLista(null);
        }

        if (acao != "participar")
        {
            var existentes = await db.Opportunities.Where(o => ids.Contains(o.Id)).Select(o => o.Id).ToListAsync(ct);
            foreach (var id in existentes)
                await DecidirAsync(id, OpportunityDecisionType.NaoParticipar, ct);
            TempData["Ok"] = $"{existentes.Count} oportunidade(s) marcada(s) como não participar.";
            return VoltarParaLista(null);
        }

        if (Integra)
            return await ParticiparLoteIntegradoAsync(ids, ct);

        int criados = 0, parciais = 0, falhas = 0;
        foreach (var id in ids)
        {
            var resultado = await adicionar.AdicionarAsync(id, ct, consultarPncp: false);
            if (resultado is null || resultado.Erro is not null) { falhas++; continue; }
            await DecidirAsync(id, OpportunityDecisionType.Participar, ct);
            await EnfileirarAnaliseAsync(resultado.ProcessId!.Value, ct);
            criados++;
            if (resultado.Aviso is not null) parciais++;
        }
        var resumo = $"{criados} oportunidade(s) adicionada(s) aos processos — veja em Processos (status Interesse).";
        if (parciais > 0) resumo += $" {parciais} com dados parciais (serão completadas automaticamente).";
        if (falhas > 0) resumo += $" {falhas} não puderam ser adicionadas.";
        TempData[falhas > 0 && criados == 0 ? "Erro" : "Ok"] = resumo;
        return VoltarParaLista(null);
    }

    private async Task<IActionResult> ParticiparLoteIntegradoAsync(List<Guid> ids, CancellationToken ct)
    {
        var uid = UsuarioId;
        if (uid is null) return Forbid();
        var inicio = DateTimeOffset.UtcNow;
        int enviadas = 0, aguardando = 0, requerCnpj = 0, falhas = 0;
        string? bloqueio = null;
        foreach (var id in ids)
        {
            // Passado o orçamento, só registra: o serviço de fundo envia o resto.
            var r = await participar.ParticiparOportunidadeAsync(uid.Value, Trial, id, null, false, DateTimeOffset.UtcNow - inicio < OrcamentoLote, ct);
            if (r.Situacao == SituacaoParticipar.Bloqueado) { bloqueio = r.Erro; break; }
            if (r.ProcessId is { } processoId)
                await EnfileirarAnaliseAsync(processoId, ct);
            switch (r.Situacao)
            {
                case SituacaoParticipar.Entregue: enviadas++; break;
                case SituacaoParticipar.Aguardando: aguardando++; break;
                case SituacaoParticipar.RequerCnpj: requerCnpj++; break;
                default: falhas++; break;
            }
        }
        if (bloqueio is not null)
        {
            TempData["Erro"] = bloqueio;
            return VoltarParaLista(null);
        }
        TempData[falhas > 0 && enviadas + aguardando + requerCnpj == 0 ? "Erro" : "Ok"] =
            $"{enviadas} enviada(s) ao LicitaCore, {aguardando} aguardando envio, {requerCnpj} requerem o CNPJ do órgão, {falhas} com falha. Acompanhe em Envios.";
        return RedirectToPage("/Oportunidades/Envios");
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
        var decisao = await db.OpportunityDecisions.Include(d => d.Opportunity).FirstOrDefaultAsync(d => d.Id == decisionId, ct);
        if (decisao is null) return NotFound();
        if (Integra && decisao.Decision == OpportunityDecisionType.Participar && decisao.Opportunity is { } oportunidade)
        {
            // Depois que a Oportunidade foi criada no LicitaCore o desfazer é bloqueado: lá já existe trabalho.
            var processoId = await db.ProcessSources.Where(ps => ps.Portal == oportunidade.Portal && ps.ExternalProcessId == oportunidade.ExternalId)
                .Select(ps => (Guid?)ps.ProcessId).FirstOrDefaultAsync(ct);
            if (processoId is { } pid)
            {
                var desfazer = await participar.DesfazerAsync(pid, ct);
                if (desfazer is ResultadoDesfazer.Bloqueado or ResultadoDesfazer.EmAndamento)
                {
                    TempData["Erro"] = desfazer == ResultadoDesfazer.Bloqueado
                        ? "A oportunidade já foi criada no LicitaCore: não é possível desfazer a participação aqui."
                        : "O envio ao LicitaCore está em andamento. Tente desfazer em alguns instantes.";
                    return Redirect(Link(decididas: true));
                }
            }
        }
        db.OpportunityDecisions.Remove(decisao);
        await db.SaveChangesAsync(ct);
        TempData["Ok"] = "Decisão desfeita.";
        return Redirect(Link(decididas: !EmAnalise, emAnalise: EmAnalise));
    }

    /// <summary>Participar também envia o processo para a análise técnica no Cowork (em segundo
    /// plano — ver EnviarParaAnaliseBackgroundService), se a integração estiver ativa.</summary>
    private async Task EnfileirarAnaliseAsync(Guid processId, CancellationToken ct)
    {
        if (cowork.Ativa)
            await analise.MarcarParaAnaliseAsync(processId, MotivoEnvio.Participar, ct);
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
