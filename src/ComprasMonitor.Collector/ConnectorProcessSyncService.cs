using System.Globalization;
using ComprasMonitor.Collector.Opportunities.Fieb;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector;

/// <summary>
/// Mantém um processo de conector (adicionado a partir de uma oportunidade — hoje só FIEB)
/// atualizado com tudo o que a página pública do portal mostra, por HTTP comum, sem login e sem
/// extensão: datas, critério, valor estimado, lotes/itens (como <see cref="ProcessItem"/>),
/// mural de esclarecimentos (como <see cref="Informativo"/>, com alerta de novo informativo) e
/// documentos (<see cref="ProcessDocument"/>). Propostas, lances e resultado da FIEB só existem
/// na área autenticada do fornecedor e não são cobertos aqui.
/// </summary>
public sealed class ConnectorProcessSyncService(HttpClient http)
{
    public const string FiebBaseUrl = "https://sca.fieb.org.br";
    /// <summary>Mesmo código do quadro informativo do Compras.gov ("E" = esclarecimento).</summary>
    public const string TipoEsclarecimento = "E";

    public sealed record Resultado(int Itens, int EsclarecimentosNovos, int DocumentosNovos);

    /// <summary>Só as fontes do SCA (sca.fieb.org.br). O mural Paradigma da FIEB (fieb.mural) usa
    /// o mesmo portal mas outro site e outros ids — não tem página de detalhe lida aqui.</summary>
    public static bool Suporta(string portal, string connector) =>
        portal == PortalIds.Fieb && connector != ConnectorIds.FiebMural;

    /// <summary>Status de cada processo na listagem pública (a página de detalhe não mostra o
    /// status). Uma requisição cobre todos os processos FIEB do ciclo.</summary>
    public async Task<IReadOnlyDictionary<string, string?>> StatusFiebAsync(CancellationToken ct)
    {
        var html = await http.GetStringAsync(FiebBaseUrl + "/processos", ct);
        return FiebListParser.Parse(html)
            .GroupBy(r => r.ExternalId)
            .ToDictionary(g => g.Key, g => g.First().Status);
    }

    /// <summary>
    /// Retorna null quando o processo não tem fonte de um portal suportado. Toda chamada com
    /// fonte suportada vira uma linha de <see cref="SyncRun"/> (origem conector), inclusive falha.
    /// </summary>
    public async Task<Resultado?> SyncAsync(
        ComprasMonitorDbContext db, Guid processId, IReadOnlyDictionary<string, string?>? statusPorId = null, CancellationToken ct = default)
    {
        var process = await db.Processes.Include(p => p.Sources).FirstOrDefaultAsync(p => p.Id == processId, ct);
        var source = process?.Sources.FirstOrDefault(s => Suporta(s.Portal, s.Connector));
        if (process is null || source is null)
            return null;

        var run = new SyncRun
        {
            Id = Guid.NewGuid(), ProcessId = processId, StartedAt = DateTimeOffset.UtcNow, Origem = SyncRunOrigens.Conector,
        };
        try
        {
            var url = source.ExternalUrl ?? $"{FiebBaseUrl}/processos/{source.ExternalProcessId}";
            var html = await http.GetStringAsync(url, ct);
            run.EndpointsCalled = 1;
            var detalhe = FiebDetailParser.Parse(html, url);
            if (detalhe.Lotes.Count == 0 && detalhe.ItensAvulsos.Count == 0 && detalhe.ProposalEndTexto is null)
                throw new InvalidOperationException("Página do portal sem itens nem datas reconhecíveis — possível mudança de layout.");

            var agora = DateTimeOffset.UtcNow;
            var orgao = string.Join(" · ", new[] { detalhe.BuyerEntity, detalhe.BuyerUnit }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
            process.Object ??= detalhe.Objeto;
            process.OrgaoNome ??= orgao.Length == 0 ? null : orgao;
            // Datas, critério e valor pertencem ao portal e podem mudar (prorrogação) — sempre
            // valem os da última leitura.
            process.PeriodoPropostaInicioTexto = detalhe.ProposalStartTexto ?? process.PeriodoPropostaInicioTexto;
            process.PeriodoPropostaFimTexto = detalhe.ProposalEndTexto ?? process.PeriodoPropostaFimTexto;
            process.CriterioJulgamento = detalhe.Criterio ?? process.CriterioJulgamento;
            process.ValorEstimadoTotal = detalhe.ValorEstimado ?? process.ValorEstimadoTotal;
            process.LastSyncAt = agora;
            if (statusPorId is not null && statusPorId.TryGetValue(source.ExternalProcessId, out var status) && status is not null)
                source.StatusPortal = status;
            source.LastSyncAt = agora;

            run.ItemsFound = await SincronizarItensAsync(db, processId, detalhe, agora, ct);
            var novos = await SincronizarEsclarecimentosAsync(db, processId, detalhe, agora, ct);
            var documentosNovos = await SincronizarDocumentosAsync(db, processId, detalhe, agora, ct);

            run.InformativosNew = novos.Count;
            run.Status = SyncRunStatus.Succeeded;
            run.FinishedAt = DateTimeOffset.UtcNow;
            db.SyncRuns.Add(run);
            await db.SaveChangesAsync(ct);
            await Alerting.AlertEngine.EvaluateNovosInformativosAsync(db, process.CompanyId, processId, novos, ct);
            return new Resultado(run.ItemsFound, novos.Count, documentosNovos);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            run.Status = SyncRunStatus.Failed;
            run.FinishedAt = DateTimeOffset.UtcNow;
            run.ErrorMessage = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
            db.SyncRuns.Add(run);
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Lote vira grupo ("G", Numero negativo, Identificador = código do lote) e seus itens viram
    /// "S"; no critério por item, itens avulsos "I". Casamento pelo código do portal, então o
    /// Numero de um item já gravado nunca muda (o índice único ProcessId+Numero não é violado).
    /// </summary>
    private static async Task<int> SincronizarItensAsync(
        ComprasMonitorDbContext db, Guid processId, FiebDetail detalhe, DateTimeOffset agora, CancellationToken ct)
    {
        var existentes = await db.ProcessItems.Where(i => i.ProcessId == processId).ToListAsync(ct);
        var porId = existentes.ToDictionary(i => i.Id);
        string Chave(ProcessItem i) => i.Tipo switch
        {
            "G" => "G:" + i.Identificador,
            "S" => "S:" + (i.ParentItemId is { } pai && porId.TryGetValue(pai, out var g) ? g.Identificador : "") + "/" + i.Identificador,
            _ => "I:" + i.Identificador,
        };
        var porChave = existentes.GroupBy(Chave).ToDictionary(g => g.Key, g => g.First());
        var proximoGrupo = Math.Min(0, existentes.Where(i => i.Tipo == "G").Select(i => i.Numero).DefaultIfEmpty(0).Min()) - 1;
        var proximoItem = Math.Max(0, existentes.Where(i => i.Tipo != "G").Select(i => i.Numero).DefaultIfEmpty(0).Max()) + 1;
        var mantidos = new HashSet<Guid>();

        ProcessItem Upsert(string chave, string tipo, string identificador, Guid? pai, string? descricao, FiebItem? item, int? qtdeItens)
        {
            if (!porChave.TryGetValue(chave, out var registro))
            {
                registro = new ProcessItem
                {
                    Id = Guid.NewGuid(), ProcessId = processId, Tipo = tipo, Identificador = identificador,
                    Numero = tipo == "G" ? proximoGrupo-- : proximoItem++, ContentHash = "", ParserVersion = ParserVersion.Current,
                };
                db.ProcessItems.Add(registro);
            }
            registro.ParentItemId = pai;
            registro.Descricao = descricao;
            registro.QtdeItensDoGrupo = qtdeItens;
            if (item is not null)
            {
                // QuantidadeSolicitada é inteira; quantidade fracionada fica fora em vez de arredondada.
                registro.QuantidadeSolicitada = item.Quantidade is { } q && q == decimal.Truncate(q) && q <= int.MaxValue ? (int)q : null;
                registro.UnidadeFornecimento = item.Unidade;
            }
            registro.ContentHash = JsonHelpers.Sha256Hex(string.Join("|", chave, descricao,
                item?.Quantidade?.ToString(CultureInfo.InvariantCulture), item?.Unidade, qtdeItens));
            registro.ParserVersion = ParserVersion.Current;
            registro.CollectedAt = agora;
            mantidos.Add(registro.Id);
            return registro;
        }

        foreach (var lote in detalhe.Lotes)
        {
            var grupo = Upsert("G:" + lote.Codigo, "G", lote.Codigo, null, lote.Descricao ?? lote.Codigo, null, lote.Itens.Count);
            foreach (var item in lote.Itens)
                Upsert($"S:{lote.Codigo}/{item.Codigo}", "S", item.Codigo, grupo.Id, item.Descricao, item, null);
        }
        foreach (var item in detalhe.ItensAvulsos)
            Upsert("I:" + item.Codigo, "I", item.Codigo, null, item.Descricao, item, null);

        // Itens que sumiram do portal: filhos antes dos grupos (FK restrita ParentItemId).
        var removidos = existentes.Where(i => !mantidos.Contains(i.Id)).OrderBy(i => i.Tipo == "G").ToList();
        db.ProcessItems.RemoveRange(removidos);
        return detalhe.Lotes.Sum(l => l.Itens.Count) + detalhe.ItensAvulsos.Count;
    }

    /// <summary>Pergunta do mural vira Informativo (dedup pelo texto da pergunta, como no
    /// quadro informativo do Compras.gov); resposta que chega ou muda depois atualiza o registro.</summary>
    private static async Task<List<Informativo>> SincronizarEsclarecimentosAsync(
        ComprasMonitorDbContext db, Guid processId, FiebDetail detalhe, DateTimeOffset agora, CancellationToken ct)
    {
        var novos = new List<Informativo>();
        foreach (var esclarecimento in detalhe.Esclarecimentos)
        {
            var hash = JsonHelpers.Sha256Hex(esclarecimento.Pergunta);
            var existente = await db.Informativos.FirstOrDefaultAsync(i => i.ProcessId == processId && i.ContentHash == hash, ct)
                ?? novos.FirstOrDefault(i => i.ContentHash == hash);
            if (existente is not null)
            {
                if (esclarecimento.Resposta is not null && existente.Resposta != esclarecimento.Resposta)
                    existente.Resposta = esclarecimento.Resposta;
                continue;
            }

            var informativo = new Informativo
            {
                Id = Guid.NewGuid(),
                ProcessId = processId,
                Tipo = TipoEsclarecimento,
                // Horário de parede do portal marcado como UTC, sem conversão — mesma convenção do
                // quadro informativo do Compras.gov (ComprasGovIngestion), exibido como veio.
                DataHoraInclusao = DateTime.SpecifyKind(esclarecimento.DataHora ?? agora.UtcDateTime.AddHours(-3), DateTimeKind.Utc),
                Mensagem = esclarecimento.Pergunta,
                Resposta = esclarecimento.Resposta,
                ContentHash = hash,
                CollectedAt = agora,
            };
            db.Informativos.Add(informativo);
            novos.Add(informativo);
        }
        return novos;
    }

    private static async Task<int> SincronizarDocumentosAsync(
        ComprasMonitorDbContext db, Guid processId, FiebDetail detalhe, DateTimeOffset agora, CancellationToken ct)
    {
        var existentes = await db.ProcessDocuments.Where(d => d.ProcessId == processId).ToListAsync(ct);
        var porUrl = existentes.ToDictionary(d => d.Url, StringComparer.OrdinalIgnoreCase);
        var novos = 0;
        foreach (var documento in detalhe.Documentos.DistinctBy(d => d.Url, StringComparer.OrdinalIgnoreCase))
        {
            if (porUrl.TryGetValue(documento.Url, out var existente))
            {
                existente.Nome = documento.Nome;
                existente.Info = documento.Info;
                existente.LastSeenAt = agora;
                continue;
            }
            db.ProcessDocuments.Add(new ProcessDocument
            {
                Id = Guid.NewGuid(), ProcessId = processId, Nome = documento.Nome, Url = documento.Url, Info = documento.Info,
                FirstSeenAt = agora, LastSeenAt = agora,
            });
            novos++;
        }
        return novos;
    }
}
