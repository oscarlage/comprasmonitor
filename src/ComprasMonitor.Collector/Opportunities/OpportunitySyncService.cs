using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector.Opportunities;

/// <summary>
/// Orquestra um ciclo de sincronização de um conector: descobre, decide quem é candidato o
/// bastante para justificar o detalhe, classifica, deduplica/atualiza e registra o que mudou.
/// O conector só coleta/normaliza (ver IOpportunityConnector) — dedup, hash, score e persistência
/// são sempre daqui, nunca do conector, para não espalhar essa lógica por portal (ver spec §38
/// "não implementar de forma monolítica").
/// </summary>
public sealed class OpportunitySyncService(ComprasMonitorDbContext db, KeywordService keywordService)
{
    /// <summary>Score mínimo (ou palavra genérica) para justificar buscar o detalhe — evita
    /// baixar detalhe de todo o universo coletado (ver spec §18 "termos genéricos acionam
    /// segundo nível").</summary>
    private const int DetailFetchThreshold = 40;

    /// <summary>Score a partir do qual (inclusive) a oportunidade gera o alerta `oportunidade_relevante`
    /// (ver AlertEngine.EvaluateOportunidadesRelevantesAsync).</summary>
    public const int AlertThreshold = 50;

    private readonly List<Opportunity> _relevantes = [];

    /// <summary>Oportunidades da última execução de <see cref="RunAsync"/> que passaram a atingir
    /// <see cref="AlertThreshold"/> — novas já com esse score, ou existentes cujo score subiu
    /// e cruzou o limiar. Quem gera os alertas por empresa é o chamador: este serviço roda num
    /// contexto global (sem empresa), e alertas são por empresa (RLS).</summary>
    public IReadOnlyList<Opportunity> RelevantesNaUltimaExecucao => _relevantes;

    public async Task<ConnectorRunLog> RunAsync(IOpportunityConnector connector, CancellationToken cancellationToken)
    {
        _relevantes.Clear();
        var log = new ConnectorRunLog
        {
            Id = Guid.NewGuid(),
            ConnectorId = connector.Info.ConnectorId,
            StartedAt = DateTimeOffset.UtcNow,
            Status = ConnectorRunStatus.Success
        };

        try
        {
            var keywords = await keywordService.GetEffectiveKeywordsAsync(connector.Info.ConnectorId, cancellationToken);
            var discovered = await connector.DiscoverAsync(keywords, cancellationToken);
            log.HttpRequests++;
            log.RecordsScanned = discovered.Count;

            // Fora da abrangência configurada nem chega a ter detalhe/score/gravação. O que já foi
            // gravado antes de a abrangência mudar fica como está.
            var scope = await AbrangenciaColeta.CarregarAsync(db, cancellationToken);
            var noEscopo = discovered.Where(scope.Permite).ToList();
            log.RecordsOutOfScope = discovered.Count - noEscopo.Count;

            foreach (var normalized in noEscopo)
            {
                try
                {
                    await ProcessOneAsync(connector, normalized, keywords, log, cancellationToken);
                }
                catch (Exception ex)
                {
                    log.RecordsFailed++;
                    log.ErrorMessage ??= ex.Message;
                }
            }

            // Coleta vazia não é sucesso automático — pode ser quebra de parser/layout (ver
            // spec §25). Quem decide se é normal (portal realmente sem nada novo) é o
            // HealthCheck, comparando com o histórico; aqui só sinalizamos.
            if (discovered.Count == 0)
                log.Status = ConnectorRunStatus.Degraded;
            else if (log.RecordsFailed > 0)
                log.Status = ConnectorRunStatus.Partial;
        }
        catch (Exception ex)
        {
            log.Status = ConnectorRunStatus.Failed;
            log.ErrorMessage = ComOrigem(ex);
        }
        finally
        {
            log.FinishedAt = DateTimeOffset.UtcNow;
        }

        db.ConnectorRunLogs.Add(log);
        await db.SaveChangesAsync(cancellationToken);
        return log;
    }

    /// <summary>Mensagem, com as causas internas, + o primeiro frame do nosso código: a falha do ciclo inteiro só ficava
    /// com ex.Message ("String contains invalid Unicode code points"), sem dizer onde.</summary>
    private static string ComOrigem(Exception ex)
    {
        var frame = ex.StackTrace?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains("ComprasMonitor."));
        // "An error occurred while sending the request." não diz nada: a causa (TLS, conexão recusada,
        // queda no meio) só existe nas exceções internas.
        var mensagens = new List<string>();
        for (Exception? atual = ex; atual is not null; atual = atual.InnerException)
            if (!mensagens.Contains(atual.Message))
                mensagens.Add(atual.Message);
        var mensagem = string.Join(" ← ", mensagens);
        var texto = frame is null ? mensagem : $"{mensagem} — {frame}";
        return texto.Length > 1000 ? texto[..1000] : texto;
    }

    private async Task ProcessOneAsync(
        IOpportunityConnector connector, NormalizedOpportunity normalized, IReadOnlyList<EffectiveKeyword> keywords,
        ConnectorRunLog log, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;

        var existing = await db.Opportunities
            .Include(o => o.Items)
            .Include(o => o.Documents)
            .Include(o => o.KeywordHits)
            .Include(o => o.ChangeEvents)
            .FirstOrDefaultAsync(o =>
                o.Portal == normalized.Portal && o.SourceType == normalized.SourceType && o.ExternalId == normalized.ExternalId,
                cancellationToken);

        var preliminary = RelevanceEngine.Score(normalized, keywords);
        var isCandidate = preliminary.Score >= DetailFetchThreshold || preliminary.HasOnlyGenericHits;

        if (isCandidate)
        {
            normalized = await connector.EnrichDetailAsync(normalized, cancellationToken);
            log.HttpRequests++;
            log.DocumentsFound += normalized.Documents.Count;
        }

        var finalResult = RelevanceEngine.Score(normalized, keywords);
        var rawHash = ChangeDetector.ComputeRawHash(normalized);
        var contentHash = ChangeDetector.ComputeContentHash(normalized);
        var topKeyword = finalResult.Hits.OrderByDescending(h => h.Keyword.Weight).FirstOrDefault()?.Keyword.Keyword;
        Opportunity? atingiuLimiar = null;

        if (existing is null)
        {
            var opportunity = new Opportunity
            {
                Id = Guid.NewGuid(),
                Portal = normalized.Portal,
                Connector = normalized.Connector,
                SourceType = normalized.SourceType,
                ExternalId = normalized.ExternalId,
                ProcessNumber = normalized.ProcessNumber,
                Title = normalized.Title,
                Object = normalized.Object,
                Description = normalized.Description,
                BuyerEntity = normalized.BuyerEntity,
                BuyerUnit = normalized.BuyerUnit,
                Sphere = normalized.Sphere,
                Uf = UfDe(normalized),
                City = normalized.City,
                Modality = normalized.Modality,
                ProcessType = normalized.ProcessType,
                Status = normalized.Status,
                PublishedAt = normalized.PublishedAt,
                ProposalStartAt = normalized.ProposalStartAt,
                ProposalEndAt = normalized.ProposalEndAt,
                SessionAt = normalized.SessionAt,
                SourceUrl = normalized.SourceUrl,
                DetailUrl = normalized.DetailUrl,
                CapturedAt = now,
                FirstSeenAt = now,
                LastSeenAt = now,
                UpdatedAt = now,
                RawHash = rawHash,
                ContentHash = contentHash,
                RelevanceScore = finalResult.Score,
                RelevanceLevel = finalResult.Level,
                DiscoveryKeyword = topKeyword,
                DiscoveryMethod = normalized.DiscoveryMethod,
                DetailFetched = isCandidate
            };

            db.Opportunities.Add(opportunity);

            foreach (var item in normalized.Items)
                db.OpportunityItems.Add(new OpportunityItem
                {
                    Id = Guid.NewGuid(), OpportunityId = opportunity.Id, Number = item.Number, Description = item.Description, Quantity = item.Quantity, Unit = item.Unit
                });

            foreach (var document in normalized.Documents)
                db.OpportunityDocuments.Add(new OpportunityDocument
                {
                    Id = Guid.NewGuid(), OpportunityId = opportunity.Id, Name = document.Name, DocumentType = document.DocumentType, Url = document.Url,
                    PublishedAt = document.PublishedAt, FirstSeenAt = now, LastSeenAt = now
                });

            AddHits(opportunity.Id, finalResult, now);
            if (opportunity.RelevanceScore >= AlertThreshold)
                atingiuLimiar = opportunity;
            db.OpportunityChangeEvents.Add(new OpportunityChangeEvent
            {
                Id = Guid.NewGuid(), OpportunityId = opportunity.Id, EventType = OpportunityChangeEventType.NewOpportunity, DetectedAt = now
            });
            log.RecordsNew++;
        }
        else if (existing.RawHash == rawHash)
        {
            existing.LastSeenAt = now;
            log.RecordsUnchanged++;
        }
        else
        {
            foreach (var changeEvent in ChangeDetector.Detect(existing, normalized, now))
            {
                changeEvent.OpportunityId = existing.Id;
                db.OpportunityChangeEvents.Add(changeEvent);
            }

            existing.Title = normalized.Title;
            existing.Object = normalized.Object;
            existing.Description = normalized.Description;
            existing.BuyerEntity = normalized.BuyerEntity;
            existing.BuyerUnit = normalized.BuyerUnit;
            existing.Sphere = normalized.Sphere;
            existing.Uf = UfDe(normalized);
            existing.City = normalized.City;
            existing.Modality = normalized.Modality;
            existing.ProcessType = normalized.ProcessType;
            existing.Status = normalized.Status;
            existing.PublishedAt = normalized.PublishedAt;
            existing.ProposalStartAt = normalized.ProposalStartAt;
            existing.ProposalEndAt = normalized.ProposalEndAt;
            existing.SessionAt = normalized.SessionAt;
            existing.RawHash = rawHash;
            existing.LastSeenAt = now;
            existing.UpdatedAt = now;
            if (isCandidate)
                existing.DetailFetched = true;

            if (existing.ContentHash != contentHash)
            {
                existing.ContentHash = contentHash;
                if (existing.RelevanceScore < AlertThreshold && finalResult.Score >= AlertThreshold)
                    atingiuLimiar = existing;
                existing.RelevanceScore = finalResult.Score;
                existing.RelevanceLevel = finalResult.Level;
                existing.DiscoveryKeyword = topKeyword ?? existing.DiscoveryKeyword;

                db.OpportunityKeywordHits.RemoveRange(existing.KeywordHits);
                existing.KeywordHits.Clear();
                AddHits(existing.Id, finalResult, now);

                MergeItems(existing, normalized, now);
            }

            MergeDocuments(existing, normalized, now);

            log.RecordsUpdated++;
        }

        await db.SaveChangesAsync(cancellationToken);
        if (atingiuLimiar is not null)
            _relevantes.Add(atingiuLimiar);
    }

    private static string? UfDe(NormalizedOpportunity o) =>
        o.Uf ?? PortalIds.UfDoPortal.GetValueOrDefault(o.Portal);

    // Sempre via db.Set().Add() explícito com a FK já setada, nunca opportunity.Colecao.Add(...):
    // quando "opportunity" é uma entidade já rastreada (Unchanged, veio de uma query anterior),
    // o EF pode marcar o item novo adicionado só pela navegação como Modified em vez de Added
    // (a chave já vem preenchida no client), gerando um UPDATE para uma linha que não existe e
    // um DbUpdateConcurrencyException — bug real encontrado e reproduzido nos testes de
    // integração deste serviço (ver OpportunitySyncServiceTests).
    private void AddHits(Guid opportunityId, RelevanceResult result, DateTimeOffset now)
    {
        foreach (var hit in result.Hits)
            db.OpportunityKeywordHits.Add(new OpportunityKeywordHit
            {
                Id = Guid.NewGuid(),
                OpportunityId = opportunityId,
                ConnectorKeywordId = hit.Keyword.Id,
                Keyword = hit.Keyword.Keyword,
                NormalizedKeyword = hit.MatchedTerm,
                SourceSection = hit.Section,
                SourceReference = hit.SourceReference,
                Weight = hit.Keyword.Weight,
                CreatedAt = now
            });
    }

    private void MergeItems(Opportunity existing, NormalizedOpportunity normalized, DateTimeOffset now)
    {
        var currentDescriptions = existing.Items.Select(i => i.Description).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var incomingDescriptions = normalized.Items.Select(i => i.Description).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (currentDescriptions.SetEquals(incomingDescriptions))
            return;

        if (normalized.Items.Count > 0)
            db.OpportunityChangeEvents.Add(new OpportunityChangeEvent
            {
                Id = Guid.NewGuid(), OpportunityId = existing.Id, EventType = OpportunityChangeEventType.ItemChanged, DetectedAt = now
            });

        db.OpportunityItems.RemoveRange(existing.Items);
        existing.Items.Clear();
        foreach (var item in normalized.Items)
            db.OpportunityItems.Add(new OpportunityItem
            {
                Id = Guid.NewGuid(), OpportunityId = existing.Id, Number = item.Number, Description = item.Description, Quantity = item.Quantity, Unit = item.Unit
            });
    }

    private void MergeDocuments(Opportunity existing, NormalizedOpportunity normalized, DateTimeOffset now)
    {
        var knownUrls = existing.Documents.Select(d => d.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var document in normalized.Documents)
        {
            if (knownUrls.Contains(document.Url))
                continue;

            db.OpportunityDocuments.Add(new OpportunityDocument
            {
                Id = Guid.NewGuid(), OpportunityId = existing.Id, Name = document.Name, DocumentType = document.DocumentType, Url = document.Url,
                PublishedAt = document.PublishedAt, FirstSeenAt = now, LastSeenAt = now
            });
            db.OpportunityChangeEvents.Add(new OpportunityChangeEvent
            {
                Id = Guid.NewGuid(), OpportunityId = existing.Id, EventType = OpportunityChangeEventType.NewDocument, Field = "Document", NewValue = document.Name, DetectedAt = now
            });
        }
    }
}
