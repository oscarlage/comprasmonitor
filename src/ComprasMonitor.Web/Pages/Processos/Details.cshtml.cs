using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Integracao.Cowork;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Pages.Processos;

public class DetailsModel(
    ComprasMonitorDbContext db, ComprasGovSyncService syncService, ComprasApiSyncService apiSync,
    ConnectorProcessSyncService conectorSync, AnaliseService analiseService, CoworkOptions cowork, DriveAuthState driveAuth,
    ComprasMonitor.Web.Infrastructure.AtualizacaoProcesso atualizacao,
    ILogger<DetailsModel> logger) : PageModel
{
    /// <summary>Análise técnica no Cowork (null = nunca enviado) e o certame.json lido dela.</summary>
    public ProcessAnalysis? Analise { get; set; }
    public CertameAnalise? Certame { get; set; }
    public string? CertameErro { get; set; }
    public bool CoworkAtivo => cowork.Ativa;
    public string? DriveErro => cowork.Ativa ? driveAuth.Erro : null;

    public Process Processo { get; set; } = null!;
    public IList<SyncRun> SyncRuns { get; set; } = [];
    public IList<ProcessAssignment> Responsaveis { get; set; } = [];
    public IList<User> UsuariosElegiveis { get; set; } = [];
    public string? StatusMessage { get; set; }
    public bool StatusIsError { get; set; }
    /// <summary>Resultado do "Atualizar dados", uma linha por fonte; nulo fora desse retorno.</summary>
    public string[]? Atualizacao { get; set; }
    public bool AtualizacaoFalhou { get; set; }
    /// <summary>Última captura da extensão — só ela traz propostas e mensagens do Compras.gov.</summary>
    public DateTimeOffset? UltimaCapturaExtensao { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? ItemId { get; set; }
    [BindProperty(SupportsGet = true)] public int PropostasPagina { get; set; } = 1;
    [BindProperty(SupportsGet = true)] public int MensagensPagina { get; set; } = 1;
    /// <summary>Filtro das mensagens por item (<see cref="ComprasMonitor.Web.Infrastructure.FiltroMensagensItem"/>); vazio = todas.</summary>
    [BindProperty(SupportsGet = true)] public string? MensagensItem { get; set; }
    public IReadOnlyList<ComprasMonitor.Web.Infrastructure.OpcaoFiltroMensagens> OpcoesFiltroMensagens { get; set; } = [];
    /// <summary>Total do certame, sem filtro — <see cref="TotalMensagens"/> é o total do filtro.</summary>
    public int TotalMensagensCertame { get; set; }
    /// <summary>Total antes do seletor de item: igual ao do certame, menos o que o filtro de favoritos tira.</summary>
    public int TotalMensagensSelecionaveis { get; set; }
    /// <summary>Filtro de favoritos: vale para itens, mensagens, participantes e resultado oficial,
    /// e segue para o relatório.</summary>
    [BindProperty(SupportsGet = true)] public bool SoFavoritos { get; set; }
    /// <summary>Valor do filtro para links e formulários; nulo não aparece na URL.</summary>
    public string? RotaFavoritos => SoFavoritos ? "true" : null;
    public ComprasMonitor.Web.Infrastructure.ItensFavoritos Favoritos { get; set; } = null!;
    /// <summary>Reconhece a empresa do processo (CNPJ, nome, alias) para destacá-la na página.</summary>
    public ComprasMonitor.Web.Infrastructure.DestaqueEmpresa Empresa { get; set; } = new(null);
    public IEnumerable<ProcessItem> ItensVisiveis => SoFavoritos ? ItensOrdenados.Where(Favoritos.Contem) : ItensOrdenados;
    public IReadOnlyList<Participant> ParticipantesVisiveis { get; set; } = [];
    public IReadOnlyList<ItemOficial> OficiaisVisiveis { get; set; } = [];
    public IList<ProcessItem> ItensOrdenados { get; set; } = [];
    public ProcessItem? ItemSelecionado { get; set; }
    /// <summary>Item pedido explicitamente na URL (?ItemId=) — só ele abre; sem isso, tudo recolhido.</summary>
    public Guid? ItemExpandido { get; set; }
    public IList<Proposal> Propostas { get; set; } = [];
    public IList<Message> Mensagens { get; set; } = [];
    public IList<ItemOficial> ItensOficiais { get; set; } = [];
    /// <summary>Última consulta à API oficial (qualquer resultado), para explicar lista vazia.</summary>
    public SyncRun? UltimaConsultaOficial { get; set; }
    public static string OrigemLabel(string? origem) => origem switch
    {
        SyncRunOrigens.ApiOficial => "API oficial",
        SyncRunOrigens.Extensao => "Extensão",
        SyncRunOrigens.Conector => "Portal de origem",
        _ => "Coletor automático",
    };
    public IList<Informativo> Informativos { get; set; } = [];
    public IList<ProcessDocument> Documentos { get; set; } = [];
    public ILookup<int, Diligencia> DiligenciasPorItem { get; set; } = Array.Empty<Diligencia>().ToLookup(d => d.ItemNumero);
    public ILookup<long, ParticipacaoAnexo> AnexosPorDiligencia { get; set; } = Array.Empty<ParticipacaoAnexo>().ToLookup(_ => 0L);
    /// <summary>Anexos enviados pelos fornecedores fora de diligência, por número do item.</summary>
    public ILookup<int, ParticipacaoAnexo> AnexosPorItem { get; set; } = Array.Empty<ParticipacaoAnexo>().ToLookup(a => a.ItemNumero);
    /// <summary>Fonte de um portal lido pelo servidor (FIEB) — nulo nos demais processos.</summary>
    public ProcessSource? FonteConector => Processo.Sources.FirstOrDefault(s => ConnectorProcessSyncService.Suporta(s.Portal, s.Connector));
    public DateTimeOffset? DataCertame => ComprasMonitor.Web.Infrastructure.DataCertame.De(Processo);
    public IList<AgendaEvento> EventosAgenda { get; set; } = [];
    public Dictionary<Guid, int> PropostasPorItem { get; set; } = [];
    public Dictionary<Guid, List<Proposal>> TodasPropostasPorItem { get; set; } = [];
    public Dictionary<Guid, List<ComprasMonitor.Web.Infrastructure.Relatorio.PropostaRanqueada>> RankingPorItem { get; set; } = [];
    public int TotalPropostas { get; set; }
    public int TotalMensagens { get; set; }
    public int PaginasPropostas => Math.Max(1, (int)Math.Ceiling(TotalPropostas / 25d));
    /// <summary>Página da seção de mensagens: dias inteiros, ver <see cref="ComprasMonitor.Web.Infrastructure.MensagensPorDia"/>.</summary>
    public ComprasMonitor.Web.Infrastructure.PaginaDias? DiasMensagens { get; set; }
    public int PaginasMensagens => DiasMensagens?.TotalPaginas ?? 1;
    public static string Moeda(decimal? value) => value?.ToString("C2", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")) ?? "Não informado";
    public static string HoraBrasilia(DateTime utc) => ComprasMonitor.Web.Infrastructure.BrasiliaTime.Format(utc, "dd/MM/yyyy HH:mm:ss");
    public string ParticipanteNome(string? document) => string.IsNullOrEmpty(document) ? "Não informado"
        : Processo.Participants.FirstOrDefault(p => p.Identificacao == document)?.Nome is { } name ? $"{name} ({document})" : document;

    [BindProperty]
    public AtribuirInput Atribuir { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(Guid id)
    {
        var processo = await db.Processes
            .AsNoTracking().AsSplitQuery()
            .Include(p => p.Items)
            .Include(p => p.Participants)
            .Include(p => p.Sources)
            .FirstOrDefaultAsync(p => p.Id == id);

        if (processo is null)
            return NotFound();

        Processo = processo;
        Analise = await db.ProcessAnalyses.AsNoTracking().FirstOrDefaultAsync(a => a.ProcessId == id);
        if (Analise?.AnaliseJson is { } json)
        {
            try { Certame = CertameAnalise.Parse(json); }
            catch (CoworkJsonException ex) { CertameErro = ex.Message; }
        }
        ItensOrdenados = ComprasMonitor.Web.Infrastructure.OrdemItens.Ordenar(processo.Items).ToList();
        if (ItemId.HasValue && !processo.Items.Any(i => i.Id == ItemId)) return NotFound();
        ItemExpandido = ItemId;
        ItemSelecionado = ItensOrdenados.FirstOrDefault(i => i.Id == ItemId) ?? ItensOrdenados.FirstOrDefault();
        ItemId = ItemSelecionado?.Id;
        var allProposals = await db.Proposals.AsNoTracking().Where(p => p.ProcessId == id)
            .Include(p => p.Participant).OrderBy(p => p.Classificacao == null).ThenBy(p => p.Classificacao)
            .ThenBy(p => p.Participant!.Nome).ThenBy(p => p.Id).ToListAsync();
        TodasPropostasPorItem = allProposals.GroupBy(p => p.ProcessItemId).ToDictionary(g => g.Key, g => g.ToList());
        PropostasPorItem = TodasPropostasPorItem.ToDictionary(g => g.Key, g => g.Value.Count);
        RankingPorItem = ComprasMonitor.Web.Infrastructure.Relatorio.RankingPropostas.PorItem(allProposals, processo.Items);
        var empresa = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == processo.CompanyId);
        Empresa = new(empresa);
        Favoritos = ComprasMonitor.Web.Infrastructure.ItensFavoritos.De(processo, empresa?.Document, allProposals);
        if (ItemId.HasValue)
        {
            TotalPropostas = PropostasPorItem.GetValueOrDefault(ItemId.Value);
            PropostasPagina = 1;
            Propostas = TodasPropostasPorItem.GetValueOrDefault(ItemId.Value) ?? [];
        }
        var todasMensagens = db.Messages.AsNoTracking().Where(m => m.ProcessId == id);
        TotalMensagensCertame = await todasMensagens.CountAsync();
        if (SoFavoritos) todasMensagens = Favoritos.Filtrar(todasMensagens);
        var quantidadePorItem = await todasMensagens.GroupBy(m => m.IdentificadorItem ?? "")
            .Select(g => new { g.Key, Quantidade = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Quantidade);
        TotalMensagensSelecionaveis = quantidadePorItem.Values.Sum();
        OpcoesFiltroMensagens = ComprasMonitor.Web.Infrastructure.FiltroMensagensItem.Opcoes(quantidadePorItem, ItensOrdenados);
        if (string.IsNullOrWhiteSpace(MensagensItem)) MensagensItem = null;
        var messagesQuery = ComprasMonitor.Web.Infrastructure.FiltroMensagensItem.Aplicar(todasMensagens, MensagensItem);
        var horarios = await messagesQuery.Select(m => m.DataHoraPortal).ToListAsync();
        TotalMensagens = horarios.Count;
        DiasMensagens = ComprasMonitor.Web.Infrastructure.MensagensPorDia.Paginar(horarios, MensagensPagina);
        MensagensPagina = DiasMensagens.Pagina;
        var (inicioUtc, fimUtc) = (DiasMensagens.InicioUtc, DiasMensagens.FimUtc);
        Mensagens = DiasMensagens.Dias.Count == 0 ? [] : await messagesQuery
            .Where(m => m.DataHoraPortal >= inicioUtc && m.DataHoraPortal < fimUtc)
            .OrderByDescending(m => m.DataHoraPortal).ThenByDescending(m => m.Id).ToListAsync();
        SyncRuns = await db.SyncRuns
            .Where(s => s.ProcessId == id)
            .OrderByDescending(s => s.StartedAt)
            .Take(15)
            .ToListAsync();
        UltimaConsultaOficial = await db.SyncRuns.AsNoTracking()
            .Where(s => s.ProcessId == id && s.Origem == SyncRunOrigens.ApiOficial)
            .OrderByDescending(s => s.StartedAt).FirstOrDefaultAsync();
        ItensOficiais = await db.ItensOficiais.AsNoTracking().Where(i => i.ProcessId == id)
            .OrderBy(i => i.NumeroGrupo).ThenBy(i => i.NumeroItemCompra).ToListAsync();
        OficiaisVisiveis = SoFavoritos ? Favoritos.Filtrar(ItensOficiais) : [.. ItensOficiais];
        ParticipantesVisiveis = SoFavoritos ? Favoritos.Filtrar(processo.Participants, allProposals, OficiaisVisiveis) : [.. processo.Participants];
        Informativos = await db.Informativos.AsNoTracking().Where(i => i.ProcessId == id)
            .OrderByDescending(i => i.DataHoraInclusao).ToListAsync();
        Documentos = await db.ProcessDocuments.AsNoTracking().Where(d => d.ProcessId == id)
            .OrderBy(d => d.FirstSeenAt).ThenBy(d => d.Nome).ToListAsync();
        var anexos = (await db.ParticipacaoAnexos.AsNoTracking().Where(a => a.ProcessId == id).ToListAsync())
            .OrderBy(a => a.EnviadoEm).ThenBy(a => a.Nome).ToList();
        AnexosPorItem = anexos.Where(a => a.DiligenciaIdOrigem is null).ToLookup(a => a.ItemNumero);
        AnexosPorDiligencia = anexos.Where(a => a.DiligenciaIdOrigem is not null).ToLookup(a => a.DiligenciaIdOrigem!.Value);
        DiligenciasPorItem = (await db.Diligencias.AsNoTracking().Where(d => d.ProcessId == id).ToListAsync())
            .OrderByDescending(d => d.CriadaEm).ToLookup(d => d.ItemNumero);
        EventosAgenda = await db.AgendaEventos.AsNoTracking().Where(e => e.ProcessId == id)
            .OrderByDescending(e => e.CreatedAt).ToListAsync();

        await CarregarResponsaveisAsync(id);

        if (TempData["Atualizacao"] is string linhas)
        {
            Atualizacao = linhas.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            AtualizacaoFalhou = TempData["AtualizacaoFalhou"] is true;
            UltimaCapturaExtensao = await db.SyncRuns.Where(s => s.ProcessId == id && s.Origem == SyncRunOrigens.Extensao)
                .OrderByDescending(s => s.StartedAt).Select(s => (DateTimeOffset?)s.StartedAt).FirstOrDefaultAsync();
        }
        if (TempData["SyncError"] is string error)
        {
            StatusMessage = error;
            StatusIsError = true;
        }
        if (TempData["OficialStatus"] is string oficialStatus)
        {
            StatusMessage = oficialStatus;
            StatusIsError = TempData["OficialErro"] is true;
        }
        if (TempData["ResponsavelError"] is string respError)
        {
            StatusMessage = respError;
            StatusIsError = true;
        }

        return Page();
    }

    /// <summary>Marca ou desmarca um grupo/item avulso como favorito — mesma lista do "Meus itens" da
    /// extensão (<see cref="Process.MeusItens"/>), compartilhada pela empresa.</summary>
    public async Task<IActionResult> OnPostFavoritoAsync(Guid id, Guid? marcar, Guid? desmarcar)
    {
        var processo = await db.Processes.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id);
        var item = processo?.Items.FirstOrDefault(i => i.Id == (marcar ?? desmarcar));
        if (processo is null || item is null)
            return NotFound();

        if (ComprasMonitor.Web.Infrastructure.ItensFavoritos.TentarAlternar(processo.MeusItens, item, processo.Items, marcar is not null, out var novo))
        {
            processo.MeusItens = novo;
            await db.SaveChangesAsync();
        }
        else
        {
            TempData["OficialStatus"] = "Os itens deste grupo ainda não foram capturados. Abra o grupo no portal com a extensão ativa e tente de novo.";
            TempData["OficialErro"] = true;
        }

        // Filtrando por favoritos, o item desmarcado some da lista: volta ao início da seção.
        var ancora = SoFavoritos && marcar is null ? "propostas" : $"favorito-{item.Id}";
        return RedirectToPage(null, null, new { id, SoFavoritos = RotaFavoritos }, ancora);
    }

    public async Task<IActionResult> OnPostAtribuirAsync(Guid id)
    {
        var processo = await db.Processes.FirstOrDefaultAsync(p => p.Id == id);
        if (processo is null)
            return NotFound();

        var usuario = await db.Users.FirstOrDefaultAsync(u => u.Id == Atribuir.UsuarioId);
        if (usuario is null)
        {
            TempData["ResponsavelError"] = "Usuário não encontrado.";
            return RedirectToPage(new { id });
        }

        // Só é elegível um usuário cadastrado com e-mail e ao menos um telefone
        // (ver ProcessAssignment) — checagem feita aqui, não no banco.
        if (string.IsNullOrWhiteSpace(usuario.Email) || usuario.Telefones.Length == 0)
        {
            TempData["ResponsavelError"] = $"{usuario.Name} precisa ter e-mail e ao menos um telefone cadastrados antes de ser atribuído.";
            return RedirectToPage(new { id });
        }

        var jaAtribuido = await db.ProcessAssignments.AnyAsync(a => a.ProcessId == id && a.UserId == usuario.Id);
        if (jaAtribuido)
        {
            TempData["ResponsavelError"] = $"{usuario.Name} já é responsável por este processo.";
            return RedirectToPage(new { id });
        }

        db.ProcessAssignments.Add(new ProcessAssignment
        {
            Id = Guid.NewGuid(),
            ProcessId = id,
            UserId = usuario.Id,
            Papel = Atribuir.Papel,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRemoverResponsavelAsync(Guid id, Guid assignmentId)
    {
        var assignment = await db.ProcessAssignments.FirstOrDefaultAsync(a => a.Id == assignmentId && a.ProcessId == id);
        if (assignment is null)
            return NotFound();

        db.ProcessAssignments.Remove(assignment);
        await db.SaveChangesAsync();

        return RedirectToPage(new { id });
    }

    private async Task CarregarResponsaveisAsync(Guid processId)
    {
        Responsaveis = await db.ProcessAssignments
            .Include(a => a.User)
            .Where(a => a.ProcessId == processId)
            .OrderBy(a => a.Papel)
            .ToListAsync();

        var idsAtribuidos = Responsaveis.Select(a => a.UserId).ToHashSet();
        UsuariosElegiveis = (await db.Users
            .Where(u => u.Active && !idsAtribuidos.Contains(u.Id))
            .OrderBy(u => u.Name)
            .ToListAsync())
            .Where(u => u.Telefones.Length > 0)
            .ToList();
    }

    public async Task<IActionResult> OnPostSincronizarAsync(Guid id)
    {
        // Confirma que o processo pertence à empresa logada (query filter do DbContext)
        // antes de disparar a sincronização — o serviço em si opera fora do escopo HTTP.
        var pertenceAEmpresa = await db.Processes.AnyAsync(p => p.Id == id);
        if (!pertenceAEmpresa)
            return NotFound();

        try
        {
            await syncService.SyncAsync(id);
        }
        catch (Exception ex)
        {
            TempData["SyncError"] = $"Falha ao sincronizar: {ex.Message}";
        }

        return RedirectToPage(new { id });
    }

    /// <summary>Consulta todas as fontes públicas do processo e volta à mesma visão (item, filtros).
    /// Recarregar também mostra o que a extensão enviou desde que a página foi aberta.</summary>
    public async Task<IActionResult> OnPostAtualizarAsync(Guid id)
    {
        var fontes = await atualizacao.ExecutarAsync(id, HttpContext.RequestAborted);
        if (fontes is null)
            return NotFound();

        TempData["Atualizacao"] = string.Join('\n', fontes.Select(f => $"{f.Fonte}: {f.Mensagem}"));
        TempData["AtualizacaoFalhou"] = fontes.Any(f => f.Falhou);
        return RedirectToPage(new { id, SoFavoritos = RotaFavoritos, ItemId, MensagensItem, MensagensPagina = MensagensPagina > 1 ? MensagensPagina : (int?)null });
    }

    /// <summary>Consulta a API oficial na hora, sem esperar o ciclo de 1h.</summary>
    public async Task<IActionResult> OnPostAtualizarOficialAsync(Guid id)
    {
        var processo = await db.Processes.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
        if (processo is null)
            return NotFound();
        if (processo.ComprasGovId is null)
        {
            TempData["OficialStatus"] = "Processo sem identificador Compras.gov — edite o processo e informe UASG, modalidade, número e ano.";
            TempData["OficialErro"] = true;
            return RedirectToPage(null, null, new { id, SoFavoritos = RotaFavoritos }, "oficial");
        }

        try
        {
            var count = await apiSync.SyncAsync(db, id, HttpContext.RequestAborted);
            TempData["OficialStatus"] = count is { } n
                ? $"Dados oficiais atualizados: {n} item(ns)."
                : ComprasApiSyncService.NaoEncontradaMensagem;
            TempData["OficialErro"] = count is null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or DbUpdateException or System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "Falha ao atualizar dados oficiais do processo {ProcessId}", id);
            TempData["OficialStatus"] = "A API oficial não respondeu agora. Tente de novo em alguns minutos — o ciclo automático também tenta a cada hora.";
            TempData["OficialErro"] = true;
        }
        return RedirectToPage(null, null, new { id, SoFavoritos = RotaFavoritos }, "oficial");
    }

    /// <summary>Lê a página pública do portal de origem (FIEB) na hora, sem esperar o ciclo de 30min.</summary>
    public async Task<IActionResult> OnPostAtualizarPortalAsync(Guid id)
    {
        if (!await db.Processes.AnyAsync(p => p.Id == id))
            return NotFound();

        try
        {
            var resultado = await conectorSync.SyncAsync(db, id, ct: HttpContext.RequestAborted);
            // Mesma regra do ciclo automático, que não veria mais esses documentos como novos.
            if (resultado is { DocumentosNovos: > 0 } && cowork.Ativa)
                await analiseService.DocumentosNovosAsync(id, HttpContext.RequestAborted);
            TempData["OficialStatus"] = resultado is { } r
                ? $"Portal lido agora: {r.Itens} item(ns), {r.EsclarecimentosNovos} esclarecimento(s) novo(s), {r.DocumentosNovos} documento(s) novo(s)."
                : "Este processo não tem vínculo com um portal lido automaticamente.";
            TempData["OficialErro"] = resultado is null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or DbUpdateException)
        {
            logger.LogWarning(ex, "Falha ao ler o portal de origem do processo {ProcessId}", id);
            TempData["OficialStatus"] = $"O portal não respondeu como esperado: {ex.Message} O ciclo automático tenta de novo a cada 30 minutos.";
            TempData["OficialErro"] = true;
        }
        return RedirectToPage(null, null, new { id }, "portal");
    }

    /// <summary>Envia (ou reenvia) o processo para a análise no Cowork — em segundo plano.</summary>
    public async Task<IActionResult> OnPostReenviarAnaliseAsync(Guid id)
    {
        if (!await db.Processes.AnyAsync(p => p.Id == id))
            return NotFound();
        var enfileirado = cowork.Ativa && await analiseService.MarcarParaAnaliseAsync(id, MotivoEnvio.ReenvioManual, HttpContext.RequestAborted);
        TempData["OficialStatus"] = enfileirado
            ? "Processo na fila de envio para análise. A pasta aparece no Drive em até 2 minutos."
            : "Não foi possível enviar: a integração com o Cowork está desligada ou a empresa não tem ficha no Cowork.";
        TempData["OficialErro"] = !enfileirado;
        return RedirectToPage(null, null, new { id }, "analise");
    }

    public sealed class AtribuirInput
    {
        public Guid UsuarioId { get; set; }
        public AssignmentRole Papel { get; set; } = AssignmentRole.Vendedor;
    }
}

public sealed record ItemPropostasModel(DetailsModel Page, ProcessItem Item);

public sealed record AnexosFornecedorModel(string Titulo, IReadOnlyList<ParticipacaoAnexo> Anexos);

public sealed record DiligenciasFornecedorModel(DetailsModel Page, IEnumerable<Diligencia> Diligencias);

/// <param name="Secao">Id da seção em que o filtro aparece — âncora do link.</param>
public sealed record FiltroFavoritosModel(Guid ProcessoId, bool Ativo, int Quantidade, string Secao);
