using System.Globalization;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
using ComprasMonitor.Collector.Opportunities;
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
/// Os demais portais não têm página de detalhe lida aqui: <see cref="AtualizarPelaColetaAsync"/>
/// refaz a coleta do próprio conector, sob demanda.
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

    /// <param name="ColetadoEm">Preenchido quando o portal não listou o processo e valeram os dados da
    /// última coleta automática, feita nesse instante.</param>
    public sealed record ResultadoColeta(string? Status, int DocumentosNovos, DateTimeOffset? ColetadoEm);

    /// <summary>Fontes sem leitura própria (ver <see cref="Suporta"/>), mas de um conector de oportunidades
    /// registrado: o que foi coletado pode ser coletado de novo. O PNCP tem caminho próprio (PncpImportService).</summary>
    public static bool AtualizaPelaColeta(string portal, string connector) =>
        portal != PortalIds.Pncp && !Suporta(portal, connector)
        && OpportunityConnectorRegistry.Infos.Any(i => i.Portal == portal && i.ConnectorId == connector);

    /// <summary>
    /// Refaz a coleta do conector de origem e grava no processo datas, status e documentos. Nulo quando não há
    /// fonte assim. Processo que saiu da listagem do portal fica com os dados da última coleta gravada; sem
    /// nenhum dos dois, falha. Só grava na empresa do processo: a oportunidade global é do ciclo de coleta.
    /// </summary>
    public async Task<ResultadoColeta?> AtualizarPelaColetaAsync(ComprasMonitorDbContext db, Guid processId, CancellationToken ct = default)
    {
        var process = await db.Processes.Include(p => p.Sources).FirstOrDefaultAsync(p => p.Id == processId, ct);
        var source = process?.Sources.FirstOrDefault(s => AtualizaPelaColeta(s.Portal, s.Connector));
        if (process is null || source is null)
            return null;

        var run = new SyncRun
        {
            Id = Guid.NewGuid(), ProcessId = processId, StartedAt = DateTimeOffset.UtcNow, Origem = SyncRunOrigens.Conector,
        };
        try
        {
            var conector = OpportunityConnectorRegistry.Create(http).First(c => c.Info.ConnectorId == source.Connector);
            var gravada = await db.Opportunities.AsNoTracking().Include(o => o.Documents)
                .Where(o => o.Portal == source.Portal && o.Connector == source.Connector && o.ExternalId == source.ExternalProcessId)
                .OrderByDescending(o => o.LastSeenAt).FirstOrDefaultAsync(ct);

            // A listagem da CELIC faz uma requisição por edital, com pausa entre elas: não cabe num clique.
            // Lá as datas vêm da última coleta e só a página do edital é lida agora.
            var listagemLenta = source.Connector == ConnectorIds.CelicRsEditais;
            NormalizedOpportunity? atual = null;
            if (!listagemLenta)
            {
                atual = (await conector.DiscoverAsync([], ct)).FirstOrDefault(o => o.ExternalId == source.ExternalProcessId);
                run.EndpointsCalled++;
            }
            var listado = atual is not null;
            atual ??= gravada is null ? null : DaColeta(gravada);
            if (atual is null)
                throw new InvalidOperationException("O portal não lista mais este processo e não há coleta anterior gravada.");
            if (listado || listagemLenta)
            {
                atual = await conector.EnrichDetailAsync(atual, ct);
                run.EndpointsCalled++;
            }

            var agora = DateTimeOffset.UtcNow;
            process.Object ??= atual.Object ?? atual.Description;
            process.OrgaoNome ??= atual.BuyerEntity;
            AplicarDatasEStatus(process, source, atual);
            process.LastSyncAt = agora;
            source.LastSyncAt = agora;
            var novos = await SincronizarDocumentosAsync(
                db, processId, atual.Documents.Select(d => (d.Name, d.Url, d.DocumentType)), agora, ct);

            run.Status = SyncRunStatus.Succeeded;
            run.FinishedAt = DateTimeOffset.UtcNow;
            db.SyncRuns.Add(run);
            await db.SaveChangesAsync(ct);
            return new ResultadoColeta(source.StatusPortal, novos, listado || listagemLenta ? null : gravada!.LastSeenAt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await RegistrarFalhaAsync(db, run, ex);
            throw;
        }
    }

    /// <summary>
    /// Repassa ao processo as datas e o status que a coleta automática já gravou na oportunidade, sem consultar o
    /// portal. Sem isto uma prorrogação só aparecia na oportunidade: um processo da FIEB seguiu com o prazo antigo
    /// depois de prorrogado (dez/2026). Documentos ficam para o "Atualizar dados". Devolve se algo mudou.
    /// </summary>
    public static async Task<bool> RepassarColetaAsync(ComprasMonitorDbContext db, Guid processId, CancellationToken ct = default)
    {
        var process = await db.Processes.Include(p => p.Sources).FirstOrDefaultAsync(p => p.Id == processId, ct);
        var source = process?.Sources.FirstOrDefault(s => AtualizaPelaColeta(s.Portal, s.Connector));
        if (process is null || source is null)
            return false;
        var gravada = await db.Opportunities.AsNoTracking()
            .Where(o => o.Portal == source.Portal && o.Connector == source.Connector && o.ExternalId == source.ExternalProcessId)
            .OrderByDescending(o => o.LastSeenAt).FirstOrDefaultAsync(ct);
        // Um "Atualizar dados" mais recente que a coleta vale mais do que ela.
        if (gravada is null || source.LastSyncAt >= gravada.LastSeenAt)
            return false;

        var mudou = AplicarDatasEStatus(process, source, DaColeta(gravada));
        process.LastSyncAt = gravada.LastSeenAt;
        source.LastSyncAt = gravada.LastSeenAt;
        await db.SaveChangesAsync(ct);
        return mudou;
    }

    /// <summary>Datas pertencem ao portal e podem mudar (prorrogação); as que ele não informa ficam como estão.</summary>
    private static bool AplicarDatasEStatus(Process process, ProcessSource source, NormalizedOpportunity atual)
    {
        static string? Texto(DateTimeOffset? d) => d is { } v ? DatasCertame.Brasil(v) : null;
        var antes = (process.PeriodoPropostaInicioTexto, process.PeriodoPropostaFimTexto, process.DataPrevistaAberturaSessaoTexto, source.StatusPortal);

        process.PeriodoPropostaInicioTexto = Texto(atual.ProposalStartAt) ?? process.PeriodoPropostaInicioTexto;
        process.PeriodoPropostaFimTexto = Texto(atual.ProposalEndAt) ?? process.PeriodoPropostaFimTexto;
        var sessao = Texto(atual.SessionAt) ?? process.DataPrevistaAberturaSessaoTexto;
        // Sessão antes do fim das propostas é data que ficou para trás numa prorrogação: como ela tem
        // precedência na data do certame, esconderia o prazo novo.
        if (atual.ProposalEndAt is { } fim && DatasCertame.Ler(sessao) < DatasCertame.Ler(Texto(fim)))
            sessao = null;
        process.DataPrevistaAberturaSessaoTexto = sessao;
        source.StatusPortal = atual.Status ?? source.StatusPortal;

        return antes != (process.PeriodoPropostaInicioTexto, process.PeriodoPropostaFimTexto, process.DataPrevistaAberturaSessaoTexto, source.StatusPortal);
    }

    private static NormalizedOpportunity DaColeta(Opportunity o) => new()
    {
        Portal = o.Portal, Connector = o.Connector, SourceType = o.SourceType, ExternalId = o.ExternalId,
        Object = o.Object, Description = o.Description, BuyerEntity = o.BuyerEntity, BuyerUnit = o.BuyerUnit, Status = o.Status,
        ProposalStartAt = o.ProposalStartAt, ProposalEndAt = o.ProposalEndAt, SessionAt = o.SessionAt,
        SourceUrl = o.SourceUrl, DetailUrl = o.DetailUrl,
        Documents = o.Documents.Select(d => new NormalizedDocument(d.Name, d.DocumentType, d.Url, d.PublishedAt)).ToList(),
    };

    private static async Task RegistrarFalhaAsync(ComprasMonitorDbContext db, SyncRun run, Exception ex)
    {
        db.ChangeTracker.Clear();
        run.Status = SyncRunStatus.Failed;
        run.FinishedAt = DateTimeOffset.UtcNow;
        run.ErrorMessage = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
        db.SyncRuns.Add(run);
        await db.SaveChangesAsync(CancellationToken.None);
    }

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
            var documentosNovos = await SincronizarDocumentosAsync(
                db, processId, detalhe.Documentos.Select(d => (d.Nome, d.Url, d.Info)), agora, ct);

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
            await RegistrarFalhaAsync(db, run, ex);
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
        ComprasMonitorDbContext db, Guid processId, IEnumerable<(string Nome, string Url, string? Info)> documentos,
        DateTimeOffset agora, CancellationToken ct)
    {
        var existentes = await db.ProcessDocuments.Where(d => d.ProcessId == processId).ToListAsync(ct);
        var porUrl = existentes.ToDictionary(d => d.Url, StringComparer.OrdinalIgnoreCase);
        var novos = 0;
        foreach (var documento in documentos.DistinctBy(d => d.Url, StringComparer.OrdinalIgnoreCase))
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
