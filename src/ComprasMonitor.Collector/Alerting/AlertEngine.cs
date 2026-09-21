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
/// (palavras-chave/concorrentes cadastrados por processo — ver KeywordDetector). Os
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

    private static async Task CriarAlertaSeNovoAsync(
        ComprasMonitorDbContext db, AlertRule rule, Guid companyId, Guid processId, string origemTipo, Guid origemId, string corpo,
        string titulo, DateTimeOffset? prazoEm, string? trechoOriginal, CancellationToken cancellationToken, string? dedupSuffix = null)
    {
        var dedupKey = dedupSuffix is null ? $"{rule.Evento}:{processId}:{origemId}" : $"{rule.Evento}:{processId}:{origemId}:{dedupSuffix}";
        var jaExiste = await db.Alerts.AnyAsync(a => a.CompanyId == companyId && a.DedupKey == dedupKey, cancellationToken);
        if (jaExiste)
            return;

        var alert = new Alert
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            ProcessId = processId,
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

        foreach (var usuario in destinatarios)
        {
            var canais = await db.NotificationChannels
                .Where(c => c.UserId == usuario.Id && c.Ativo && c.Verificado && rule.Canais.Contains(c.Tipo.ToString().ToLower()))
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
                    EnderecoMascarado = MascarEndereco(canal.Endereco),
                    Status = AlertDeliveryStatus.Pendente,
                    TokenReconhecimento = Guid.NewGuid().ToString("N"),
                });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Resolução de destinatários (ver módulo de alertas §6): vendedores atribuídos
    /// e/ou gerentes comerciais conforme a regra; processo sem vendedor atribuído
    /// força o envio ao(s) gerente(s), mesmo que a regra não marque NotificarGerente.
    /// </summary>
    private static async Task<IReadOnlyList<User>> ResolveDestinatariosAsync(
        ComprasMonitorDbContext db, Guid companyId, Guid processId, AlertRule rule, CancellationToken cancellationToken)
    {
        var vendedores = await db.ProcessAssignments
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
