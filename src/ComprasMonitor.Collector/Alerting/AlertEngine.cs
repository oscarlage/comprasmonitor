using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector.Alerting;

/// <summary>
/// Avalia o delta de uma sincronização contra o catálogo de eventos e cria
/// Alert/AlertDelivery. Roda só sobre registros novos/alterados daquela execução —
/// nunca varre a base inteira (ver módulo de alertas §6).
///
/// Cobre `convocacao_dirigida` (destinatário exato), `mencao_empresa` (CNPJ/razão
/// social/alias em qualquer mensagem — ver MencaoDetector) e `palavra_chave_processo`
/// (palavras-chave/concorrentes cadastrados por processo — ver KeywordDetector), além de
/// `oportunidade_relevante` (conectores de oportunidades, sem processo). Os
/// demais eventos do catálogo (DefaultAlertRules) entram depois, reusando
/// ResolveDestinatariosAsync/CriarEntregasAsync.
/// </summary>
public static class AlertEngine
{
    public static async Task EvaluateNovasMensagensAsync(
        ComprasMonitorDbContext db, Guid companyId, Guid processId, IReadOnlyList<Message> novasMensagens, CancellationToken cancellationToken = default)
    {
        if (novasMensagens.Count == 0)
            return;

        var company = await db.Companies.FirstAsync(c => c.Id == companyId, cancellationToken);
        var convocacaoRule = await db.AlertRules.FirstOrDefaultAsync(
            r => r.CompanyId == companyId && r.Evento == "convocacao_dirigida" && r.Ativo, cancellationToken);
        var mencaoRule = await db.AlertRules.FirstOrDefaultAsync(
            r => r.CompanyId == companyId && r.Evento == "mencao_empresa" && r.Ativo, cancellationToken);
        var keywordRule = await db.AlertRules.FirstOrDefaultAsync(
            r => r.CompanyId == companyId && r.Evento == "palavra_chave_processo" && r.Ativo, cancellationToken);

        if (convocacaoRule is null && mencaoRule is null && keywordRule is null)
            return;

        string[] keywords = [];
        if (keywordRule is not null)
            keywords = await db.Processes.Where(p => p.Id == processId).Select(p => p.MonitoredKeywords).FirstAsync(cancellationToken);

        foreach (var mensagem in novasMensagens)
        {
            // "8" = convocação (ver COMPRASGOV_API_MAPEADA.md §6.7). Só dirigida à
            // nossa empresa quando o CNPJ destinatário bate com o da empresa.
            if (convocacaoRule is not null && mensagem.Categoria == "8" && mensagem.IdentificadorDestinatario == company.Document)
            {
                var prazo = DeadlineExtractor.Extract(mensagem.Texto);
                await CriarAlertaSeNovoAsync(db, convocacaoRule, companyId, processId, "message", mensagem.Id, mensagem.Texto,
                    "Convocação dirigida à empresa", prazo?.PrazoEm, prazo?.TrechoOriginal, cancellationToken);
            }

            if (mencaoRule is not null && MencaoDetector.Detecta(mensagem.Texto, company))
            {
                await CriarAlertaSeNovoAsync(db, mencaoRule, companyId, processId, "message", mensagem.Id, mensagem.Texto,
                    "Empresa mencionada no chat do certame", prazoEm: null, trechoOriginal: null, cancellationToken);
            }

            if (keywordRule is not null)
            {
                foreach (var keyword in KeywordDetector.Detecta(mensagem.Texto, keywords))
                {
                    await CriarAlertaSeNovoAsync(db, keywordRule, companyId, processId, "message", mensagem.Id, mensagem.Texto,
                        $"Palavra-chave \"{keyword}\" mencionada no chat do certame", prazoEm: null, trechoOriginal: null,
                        cancellationToken, dedupSuffix: keyword);
                }
            }
        }
    }

    /// <summary>Mesma checagem de `palavra_chave_processo`, para informativos (avisos/
    /// esclarecimentos/impugnações) — chat e informativos são as duas fontes de texto
    /// livre onde uma menção a concorrente pode aparecer.</summary>
    public static async Task EvaluateNovosInformativosAsync(
        ComprasMonitorDbContext db, Guid companyId, Guid processId, IReadOnlyList<Informativo> novosInformativos, CancellationToken cancellationToken = default)
    {
        if (novosInformativos.Count == 0)
            return;

        var keywordRule = await db.AlertRules.FirstOrDefaultAsync(
            r => r.CompanyId == companyId && r.Evento == "palavra_chave_processo" && r.Ativo, cancellationToken);
        if (keywordRule is null)
            return;

        var keywords = await db.Processes.Where(p => p.Id == processId).Select(p => p.MonitoredKeywords).FirstAsync(cancellationToken);
        if (keywords.Length == 0)
            return;

        foreach (var informativo in novosInformativos)
        {
            var texto = informativo.Resposta is null ? informativo.Mensagem : $"{informativo.Mensagem}\n{informativo.Resposta}";
            foreach (var keyword in KeywordDetector.Detecta(texto, keywords))
            {
                await CriarAlertaSeNovoAsync(db, keywordRule, companyId, processId, "informativo", informativo.Id, texto,
                    $"Palavra-chave \"{keyword}\" mencionada em informativo do certame", prazoEm: null, trechoOriginal: null,
                    cancellationToken, dedupSuffix: keyword);
            }
        }
    }

    /// <summary>
    /// Detecção de alteração em item/grupo já conhecido (situação, fase, valores etc. —
    /// ver ComprasGovIngestion.UpsertItemAsync, que já compara o ContentHash anterior contra
    /// o novo). Reaproveita o evento `mudanca_fase` do catálogo em vez de criar um novo —
    /// dedup inclui o ContentHash para permitir um alerta por alteração real, não só a primeira.
    /// </summary>
    public static async Task EvaluateItensAlteradosAsync(
        ComprasMonitorDbContext db, Guid companyId, Guid processId, IReadOnlyList<ProcessItem> itensAlterados, CancellationToken cancellationToken = default)
    {
        if (itensAlterados.Count == 0)
            return;

        var rule = await db.AlertRules.FirstOrDefaultAsync(
            r => r.CompanyId == companyId && r.Evento == "mudanca_fase" && r.Ativo, cancellationToken);
        if (rule is null)
            return;

        foreach (var item in itensAlterados)
        {
            var corpo = $"Situação: {item.Situacao ?? "—"} · Fase: {item.Fase ?? "—"}";
            await CriarAlertaSeNovoAsync(db, rule, companyId, processId, "item", item.Id, corpo,
                $"Alteração detectada no item {item.Identificador}", prazoEm: null, trechoOriginal: null,
                cancellationToken, dedupSuffix: item.ContentHash);
        }
    }

    /// <summary>
    /// `oportunidade_relevante`: oportunidades de conector que atingiram o score de alerta (ver
    /// OpportunitySyncService.AlertThreshold) numa coleta viram UM alerta só ("N oportunidades
    /// fortes encontradas"), que leva à tela /Oportunidades/Fortes — lá cada uma é decidida
    /// (participar / não participar), em vez de reconhecer um alerta por oportunidade. Não há
    /// processo — os destinatários caem no fallback "processo sem vendedor" (gerentes comerciais).
    /// Fica de fora o que a empresa já adicionou aos processos ou já decidiu, e o que não é atual
    /// ou futuro (mesma regra do filtro "Futuros", OpportunityFilters.ByPeriod; sem data não alerta).
    /// O mesmo conjunto avaliado de novo não gera outro alerta (dedup pelo conjunto de ids).
    /// </summary>
    public static async Task EvaluateOportunidadesRelevantesAsync(
        ComprasMonitorDbContext db, Guid companyId, IReadOnlyList<Opportunity> oportunidades, CancellationToken cancellationToken = default,
        DateTimeOffset? agora = null)
    {
        oportunidades = oportunidades.AsQueryable().ByPeriod(OpportunityPeriod.Futuros, agora ?? DateTimeOffset.UtcNow).ToList();
        if (oportunidades.Count == 0)
            return;

        var rule = await db.AlertRules.FirstOrDefaultAsync(
            r => r.CompanyId == companyId && r.Evento == "oportunidade_relevante" && r.Ativo, cancellationToken);
        if (rule is null)
            return;

        var externalIds = oportunidades.Select(o => o.ExternalId).Distinct().ToList();
        var jaAdicionadas = (await db.ProcessSources
                .Where(ps => ps.CompanyId == companyId && externalIds.Contains(ps.ExternalProcessId))
                .Select(ps => new { ps.Portal, ps.ExternalProcessId })
                .ToListAsync(cancellationToken))
            .Select(x => (x.Portal, x.ExternalProcessId))
            .ToHashSet();
        var ids = oportunidades.Select(o => o.Id).ToList();
        var jaDecididas = (await db.OpportunityDecisions
                .Where(d => d.CompanyId == companyId && ids.Contains(d.OpportunityId))
                .Select(d => d.OpportunityId)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        var fortes = oportunidades
            .Where(o => !jaAdicionadas.Contains((o.Portal, o.ExternalId)) && !jaDecididas.Contains(o.Id))
            .DistinctBy(o => o.Id)
            .OrderByDescending(o => o.RelevanceScore)
            .ToList();
        if (fortes.Count == 0)
            return;

        var loteId = LoteId(fortes.Select(o => o.Id));
        var linhas = fortes.Take(5).Select(o =>
            $"• {o.RelevanceScore}% — {o.Portal.ToUpperInvariant()} {o.ProcessNumber ?? o.ExternalId}: {Resumo(o.Object ?? o.Title)}");
        var corpo = string.Join("\n", linhas) + (fortes.Count > 5 ? $"\n… e mais {fortes.Count - 5}." : "");
        await CriarAlertaAsync(db, rule, companyId, processId: null, opportunityId: null, "opportunity_batch", loteId,
            corpo: corpo,
            titulo: fortes.Count == 1 ? "1 oportunidade forte encontrada" : $"{fortes.Count} oportunidades fortes encontradas",
            prazoEm: fortes.Select(o => o.ProposalEndAt ?? o.SessionAt).Where(d => d is not null).Min(),
            trechoOriginal: null, dedupKey: $"{rule.Evento}:lote:{loteId}", cancellationToken);
    }

    /// <summary>Id determinístico do conjunto — o mesmo lote reavaliado cai no mesmo DedupKey.</summary>
    private static Guid LoteId(IEnumerable<Guid> ids)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.ASCII.GetBytes(string.Join(",", ids.Order())));
        return new Guid(bytes.AsSpan(0, 16));
    }

    private static string Resumo(string? texto)
    {
        texto = (texto ?? "").Trim();
        return texto.Length <= 90 ? texto : texto[..90].TrimEnd() + "…";
    }

    private static Task CriarAlertaSeNovoAsync(
        ComprasMonitorDbContext db, AlertRule rule, Guid companyId, Guid processId, string origemTipo, Guid origemId, string corpo,
        string titulo, DateTimeOffset? prazoEm, string? trechoOriginal, CancellationToken cancellationToken, string? dedupSuffix = null)
    {
        var dedupKey = dedupSuffix is null ? $"{rule.Evento}:{processId}:{origemId}" : $"{rule.Evento}:{processId}:{origemId}:{dedupSuffix}";
        return CriarAlertaAsync(db, rule, companyId, processId, opportunityId: null, origemTipo, origemId, corpo, titulo, prazoEm, trechoOriginal,
            dedupKey, cancellationToken);
    }

    private static async Task CriarAlertaAsync(
        ComprasMonitorDbContext db, AlertRule rule, Guid companyId, Guid? processId, Guid? opportunityId, string origemTipo, Guid origemId,
        string corpo, string titulo, DateTimeOffset? prazoEm, string? trechoOriginal, string dedupKey, CancellationToken cancellationToken)
    {
        var jaExiste = await db.Alerts.AnyAsync(a => a.CompanyId == companyId && a.DedupKey == dedupKey, cancellationToken);
        if (jaExiste)
            return;

        var alert = new Alert
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            ProcessId = processId,
            OpportunityId = opportunityId,
            Evento = rule.Evento,
            Severidade = rule.Severidade,
            Titulo = titulo,
            Corpo = corpo,
            PrazoEm = prazoEm,
            TrechoOriginal = trechoOriginal,
            OrigemTipo = origemTipo,
            OrigemId = origemId,
            DedupKey = dedupKey,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Alerts.Add(alert);
        await db.SaveChangesAsync(cancellationToken);

        await CriarEntregasAsync(db, alert, rule, cancellationToken);
    }

    private static async Task CriarEntregasAsync(ComprasMonitorDbContext db, Alert alert, AlertRule rule, CancellationToken cancellationToken)
    {
        // Severidade baixa nunca gera push — só conta como novidade no dashboard
        // (tela ainda não construída).
        if (alert.Severidade == AlertSeverity.Baixo)
            return;

        var destinatarios = await ResolveDestinatariosAsync(db, alert.CompanyId, alert.ProcessId, rule, cancellationToken);

        // Push no celular acompanha o e-mail: as regras já gravadas por empresa não conhecem
        // "push", e a escolha foi o aparelho receber exatamente o que iria por e-mail.
        var incluiPush = rule.Canais.Contains("push") || rule.Canais.Contains("email");

        foreach (var usuario in destinatarios)
        {
            var canais = await db.NotificationChannels
                .Where(c => c.UserId == usuario.Id && c.Ativo && c.Verificado
                    && (rule.Canais.Contains(c.Tipo.ToString().ToLower()) || (incluiPush && c.Tipo == NotificationChannelType.Push)))
                .ToListAsync(cancellationToken);

            foreach (var canal in canais)
            {
                db.AlertDeliveries.Add(new AlertDelivery
                {
                    Id = Guid.NewGuid(),
                    AlertId = alert.Id,
                    UserId = usuario.Id,
                    ChannelId = canal.Id,
                    TipoCanal = canal.Tipo,
                    // A inscrição push é um JSON longo com chaves — não vale mascarar, só identificar.
                    EnderecoMascarado = canal.Tipo == NotificationChannelType.Push ? "aparelho" : MascarEndereco(canal.Endereco),
                    Status = AlertDeliveryStatus.Pendente,
                    TokenReconhecimento = Guid.NewGuid().ToString("N"),
                });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Resolução de destinatários (ver módulo de alertas §6): vendedores atribuídos
    /// e/ou gerentes comerciais conforme a regra; processo sem vendedor atribuído (ou alerta
    /// sem processo) força o envio ao(s) gerente(s), mesmo que a regra não marque NotificarGerente.
    /// </summary>
    private static async Task<IReadOnlyList<User>> ResolveDestinatariosAsync(
        ComprasMonitorDbContext db, Guid companyId, Guid? processId, AlertRule rule, CancellationToken cancellationToken)
    {
        var vendedores = processId is null ? [] : await db.ProcessAssignments
            .Where(a => a.ProcessId == processId && a.Papel == AssignmentRole.Vendedor)
            .Select(a => a.User!)
            .Where(u => u.Active)
            .ToListAsync(cancellationToken);

        var gerentes = await db.Users
            .Where(u => u.CompanyId == companyId && u.GerenteComercial && u.Active)
            .ToListAsync(cancellationToken);

        var destinatarios = new List<User>();

        if (rule.NotificarVendedor && vendedores.Count > 0)
            destinatarios.AddRange(vendedores);

        if (rule.NotificarGerente || vendedores.Count == 0)
            destinatarios.AddRange(gerentes);

        return destinatarios.DistinctBy(u => u.Id).ToList();
    }

    private static string MascarEndereco(string endereco)
    {
        if (endereco.Length <= 4)
            return new string('*', endereco.Length);

        return $"{endereco[..2]}{new string('*', endereco.Length - 4)}{endereco[^2..]}";
    }
}
