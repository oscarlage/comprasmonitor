using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector.Alerting;

/// <summary>
/// Avalia o delta de uma sincronização contra o catálogo de eventos e cria
/// Alert/AlertDelivery. Roda só sobre registros novos/alterados daquela execução —
/// nunca varre a base inteira (ver módulo de alertas §6).
///
/// Esta primeira versão cobre apenas `convocacao_dirigida` (checkpoint 4 da ordem de
/// construção). Os demais eventos do catálogo (DefaultAlertRules) entram depois,
/// reusando ResolveDestinatariosAsync/CriarAlertaAsync.
/// </summary>
public static class AlertEngine
{
    public static async Task EvaluateNovasMensagensAsync(
        ComprasMonitorDbContext db, Guid companyId, Guid processId, IReadOnlyList<Message> novasMensagens, CancellationToken cancellationToken = default)
    {
        if (novasMensagens.Count == 0)
            return;

        var rule = await db.AlertRules.FirstOrDefaultAsync(
            r => r.CompanyId == companyId && r.Evento == "convocacao_dirigida" && r.Ativo, cancellationToken);
        if (rule is null)
            return;

        var company = await db.Companies.FirstAsync(c => c.Id == companyId, cancellationToken);

        foreach (var mensagem in novasMensagens)
        {
            // "8" = convocação (ver COMPRASGOV_API_MAPEADA.md §6.7). Só dirigida à
            // nossa empresa quando o CNPJ destinatário bate com o da empresa.
            if (mensagem.Categoria != "8")
                continue;
            if (mensagem.IdentificadorDestinatario != company.Document)
                continue;

            var dedupKey = $"convocacao_dirigida:{processId}:{mensagem.Id}";
            var jaExiste = await db.Alerts.AnyAsync(a => a.CompanyId == companyId && a.DedupKey == dedupKey, cancellationToken);
            if (jaExiste)
                continue;

            var prazo = DeadlineExtractor.Extract(mensagem.Texto);

            var alert = new Alert
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                ProcessId = processId,
                Evento = rule.Evento,
                Severidade = rule.Severidade,
                Titulo = "Convocação dirigida à empresa",
                Corpo = mensagem.Texto,
                PrazoEm = prazo?.PrazoEm,
                TrechoOriginal = prazo?.TrechoOriginal,
                OrigemTipo = "message",
                OrigemId = mensagem.Id,
                DedupKey = dedupKey,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Alerts.Add(alert);
            await db.SaveChangesAsync(cancellationToken);

            await CriarEntregasAsync(db, alert, rule, cancellationToken);
        }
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
