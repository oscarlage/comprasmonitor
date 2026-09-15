using System.Globalization;
using System.Text.Json;
using ComprasMonitor.Collector.Parsing;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector;

/// <summary>
/// Orquestra uma sincronização completa de um processo com o Compras.gov.br:
/// descobre a estrutura (grupos/itens), coleta propostas, chat e informativos,
/// grava o bruto de cada chamada (ApiRequest) e normaliza nas entidades de domínio.
/// Ver COMPRASGOV_API_MAPEADA.md para o mapeamento que sustenta esta implementação.
/// </summary>
public sealed class ComprasGovSyncService(string connectionString)
{
    private const int MaxChatPages = 50;

    public async Task<Guid> SyncAsync(Guid processId, CancellationToken cancellationToken = default)
    {
        Guid companyId;
        string comprasGovId;
        await using (var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty))
        {
            var process = await lookupDb.Processes.IgnoreQueryFilters()
                .FirstOrDefaultAsync(p => p.Id == processId, cancellationToken)
                ?? throw new InvalidOperationException($"Processo {processId} não encontrado.");
            companyId = process.CompanyId;
            comprasGovId = process.ComprasGovId;
        }

        await using var db = ComprasMonitorDbContextFactory.Create(connectionString, companyId);

        var syncRun = new SyncRun
        {
            Id = Guid.NewGuid(),
            ProcessId = processId,
            StartedAt = DateTimeOffset.UtcNow,
            Status = SyncRunStatus.Running,
        };
        db.SyncRuns.Add(syncRun);
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            await using var client = await ComprasGovClient.CreateAsync(comprasGovId);

            var itensResponse = await client.GetItensAsync(comprasGovId);
            await RecordApiRequestAsync(db, processId, "comprasnet-fase-externa", "itens", itensResponse, cancellationToken);
            syncRun.EndpointsCalled++;

            var parsedItems = ItemsParser.Parse(itensResponse.Body);
            var itemIdByIdentificador = new Dictionary<string, Guid>();

            // Grupos (tipo G) primeiro, para existirem quando um item "S" precisar do ParentItemId.
            foreach (var parsedItem in parsedItems.OrderBy(i => i.Tipo == "S" ? 1 : 0))
            {
                ComprasGovResponse? detalhamento = null;
                try
                {
                    detalhamento = await client.GetDetalhamentoAsync(comprasGovId, parsedItem.Numero);
                    await RecordApiRequestAsync(db, processId, "comprasnet-fase-externa", $"itens/{parsedItem.Numero}/detalhamento", detalhamento, cancellationToken);
                    syncRun.EndpointsCalled++;
                }
                catch
                {
                    // Detalhamento é enriquecimento — segue sem ele se a chamada falhar.
                }

                var merged = detalhamento is not null
                    ? ItemsParser.MergeDetalhamento(parsedItem, detalhamento.Body)
                    : parsedItem;

                var itemId = await UpsertItemAsync(db, processId, merged, itemIdByIdentificador, cancellationToken);
                itemIdByIdentificador[merged.Identificador] = itemId;
                syncRun.ItemsFound++;

                var propostasResponse = await client.GetPropostasAsync(comprasGovId, merged.Numero);
                await RecordApiRequestAsync(db, processId, "comprasnet-fase-externa", $"itens/{merged.Numero}/propostas", propostasResponse, cancellationToken);
                syncRun.EndpointsCalled++;

                foreach (var parsedProposal in PropostasParser.Parse(propostasResponse.Body))
                {
                    var participantId = await UpsertParticipantAsync(db, processId, parsedProposal, cancellationToken);
                    await UpsertProposalAsync(db, processId, itemId, participantId, parsedProposal, cancellationToken);
                    syncRun.ProposalsFound++;
                }
            }

            syncRun.MessagesNew = await CollectChatAsync(db, client, companyId, processId, comprasGovId, syncRun, cancellationToken);
            syncRun.InformativosNew = await CollectInformativosAsync(db, client, processId, comprasGovId, syncRun, cancellationToken);

            var process = await db.Processes.FirstAsync(p => p.Id == processId, cancellationToken);
            process.LastSyncAt = DateTimeOffset.UtcNow;
            if (syncRun.MessagesNew > 0)
                process.LastMessageAt = DateTimeOffset.UtcNow;

            syncRun.Status = SyncRunStatus.Succeeded;
        }
        catch (Exception ex)
        {
            syncRun.Status = SyncRunStatus.Failed;
            syncRun.ErrorMessage = ex.Message;
        }
        finally
        {
            syncRun.FinishedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }

        return syncRun.Id;
    }

    private static async Task<Guid> UpsertItemAsync(
        Persistence.ComprasMonitorDbContext db,
        Guid processId,
        ParsedItem parsed,
        IReadOnlyDictionary<string, Guid> itemIdByIdentificador,
        CancellationToken cancellationToken)
    {
        var existing = await db.ProcessItems.FirstOrDefaultAsync(
            x => x.ProcessId == processId && x.Numero == parsed.Numero, cancellationToken);

        var contentHash = JsonHelpers.Sha256Hex(JsonSerializer.Serialize(parsed));
        Guid? parentItemId = parsed.GrupoIdentificadorPai is { } pai && itemIdByIdentificador.TryGetValue(pai, out var id)
            ? id
            : null;

        if (existing is null)
        {
            existing = new ProcessItem
            {
                Id = Guid.NewGuid(),
                ProcessId = processId,
                Numero = parsed.Numero,
                Tipo = parsed.Tipo,
                Identificador = parsed.Identificador,
                ContentHash = contentHash,
                ParserVersion = ParserVersion.Current,
                CollectedAt = DateTimeOffset.UtcNow,
            };
            db.ProcessItems.Add(existing);
        }

        existing.Tipo = parsed.Tipo;
        existing.Identificador = parsed.Identificador;
        existing.ParentItemId = parentItemId;
        existing.Descricao = parsed.Descricao;
        existing.DescricaoDetalhada = parsed.DescricaoDetalhada ?? existing.DescricaoDetalhada;
        existing.TipoItemCatalogo = parsed.TipoItemCatalogo;
        existing.Situacao = parsed.Situacao;
        existing.Fase = parsed.Fase;
        existing.Homologado = parsed.Homologado;
        existing.SituacaoEnvioResultado = parsed.SituacaoEnvioResultado;
        existing.JulgHabEncerrada = parsed.JulgHabEncerrada;
        existing.NumeroSessaoJulgHab = parsed.NumeroSessaoJulgHab;
        existing.PossuiDiligenciaFinalizada = parsed.PossuiDiligenciaFinalizada;
        existing.PossuiOrcamentoSigiloso = parsed.PossuiOrcamentoSigiloso;
        existing.ExigenciaConteudoNacional = parsed.ExigenciaConteudoNacional;
        existing.ParticipacaoExclusivaMeEpp = parsed.ParticipacaoExclusivaMeEpp;
        existing.TipoTratamentoDiferenciadoMeEpp = parsed.TipoTratamentoDiferenciadoMeEpp;
        existing.UtilizaMargemPreferencia = parsed.UtilizaMargemPreferencia;
        existing.PriorizarAbertura = parsed.PriorizarAbertura;
        existing.DisputaPorValorUnitario = parsed.DisputaPorValorUnitario;
        existing.QtdeItensDoGrupo = parsed.QtdeItensDoGrupo;
        existing.QuantidadeSolicitada = parsed.QuantidadeSolicitada;
        existing.UnidadeFornecimento = parsed.UnidadeFornecimento ?? existing.UnidadeFornecimento;
        existing.ValorEstimado = parsed.ValorEstimado;
        existing.ValorEstimadoUnitario = parsed.ValorEstimadoUnitario;
        existing.ValorEstimadoTotal = parsed.ValorEstimadoTotal;
        existing.TipoVariacaoMinimaEntreLances = parsed.TipoVariacaoMinimaEntreLances ?? existing.TipoVariacaoMinimaEntreLances;
        existing.VariacaoMinimaEntreLances = parsed.VariacaoMinimaEntreLances ?? existing.VariacaoMinimaEntreLances;
        existing.ContentHash = contentHash;
        existing.ParserVersion = ParserVersion.Current;
        existing.CollectedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
        return existing.Id;
    }

    private static async Task<Guid> UpsertParticipantAsync(
        Persistence.ComprasMonitorDbContext db, Guid processId, ParsedProposal parsed, CancellationToken cancellationToken)
    {
        var existing = await db.Participants.FirstOrDefaultAsync(
            x => x.ProcessId == processId && x.Identificacao == parsed.ParticipanteIdentificacao, cancellationToken);

        if (existing is null)
        {
            existing = new Participant
            {
                Id = Guid.NewGuid(),
                ProcessId = processId,
                Identificacao = parsed.ParticipanteIdentificacao,
                Nome = parsed.ParticipanteNome,
            };
            db.Participants.Add(existing);
        }

        existing.Nome = parsed.ParticipanteNome;
        existing.Tipo = parsed.ParticipanteTipo;
        existing.Uf = parsed.ParticipanteUf;

        await db.SaveChangesAsync(cancellationToken);
        return existing.Id;
    }

    private static async Task UpsertProposalAsync(
        Persistence.ComprasMonitorDbContext db, Guid processId, Guid processItemId, Guid participantId,
        ParsedProposal parsed, CancellationToken cancellationToken)
    {
        var existing = await db.Proposals.FirstOrDefaultAsync(
            x => x.ProcessItemId == processItemId && x.ParticipantId == participantId, cancellationToken);

        var contentHash = JsonHelpers.Sha256Hex(JsonSerializer.Serialize(parsed));

        if (existing is null)
        {
            existing = new Proposal
            {
                Id = Guid.NewGuid(),
                ProcessId = processId,
                ProcessItemId = processItemId,
                ParticipantId = participantId,
                ContentHash = contentHash,
                ParserVersion = ParserVersion.Current,
                CollectedAt = DateTimeOffset.UtcNow,
            };
            db.Proposals.Add(existing);
        }

        existing.QuantidadeOfertada = parsed.QuantidadeOfertada;
        existing.MarcaFabricante = parsed.MarcaFabricante;
        existing.ModeloVersao = parsed.ModeloVersao;
        existing.ValorInicialInformado = parsed.ValorInicialInformado;
        existing.ValorInicialUnitario = parsed.ValorInicialUnitario;
        existing.ValorInicialTotal = parsed.ValorInicialTotal;
        existing.ValorFinalInformado = parsed.ValorFinalInformado;
        existing.ValorFinalUnitario = parsed.ValorFinalUnitario;
        existing.ValorFinalTotal = parsed.ValorFinalTotal;
        existing.Situacao = parsed.Situacao;
        existing.Classificacao = parsed.Classificacao;
        existing.MotivoDesclassificacao = parsed.MotivoDesclassificacao;
        existing.EmpatadoComoMelhorClassificado = parsed.EmpatadoComoMelhorClassificado;
        existing.SituacaoFaseFechada = parsed.SituacaoFaseFechada;
        existing.SituacaoUltimaSolicitacaoAnexos = parsed.SituacaoUltimaSolicitacaoAnexos;
        existing.SituacaoUltimaDiligencia = parsed.SituacaoUltimaDiligencia;
        existing.DeclaracaoMeEpp = parsed.DeclaracaoMeEpp;
        existing.DeclaracaoProgramasIntegridade = parsed.DeclaracaoProgramasIntegridade;
        existing.DeclaracaoEquidadeGenero = parsed.DeclaracaoEquidadeGenero;
        existing.DeclaracaoConteudoNacional = parsed.DeclaracaoConteudoNacional;
        existing.ContentHash = contentHash;
        existing.ParserVersion = ParserVersion.Current;
        existing.CollectedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task<int> CollectChatAsync(
        Persistence.ComprasMonitorDbContext db, ComprasGovClient client, Guid companyId, Guid processId, string comprasGovId,
        SyncRun syncRun, CancellationToken cancellationToken)
    {
        var newCount = 0;
        var novasMensagens = new List<Message>();

        for (var page = 0; page < MaxChatPages; page++)
        {
            var response = await client.GetChatAsync(comprasGovId, page);
            await RecordApiRequestAsync(db, processId, "comprasnet-mensagem", $"chat?page={page}", response, cancellationToken);
            syncRun.EndpointsCalled++;

            List<ParsedMessage> parsedMessages;
            try
            {
                parsedMessages = ChatParser.Parse(response.Body).ToList();
            }
            catch (JsonException)
            {
                break;
            }

            if (parsedMessages.Count == 0)
                break;

            var reachedKnownMessage = false;
            foreach (var parsed in parsedMessages)
            {
                if (!Guid.TryParse(parsed.ChaveMensagemOrigem, out var chave))
                    continue;

                var alreadyKnown = await db.Messages.AnyAsync(
                    x => x.ProcessId == processId && x.ChaveMensagemOrigem == chave, cancellationToken);
                if (alreadyKnown)
                {
                    reachedKnownMessage = true;
                    continue;
                }

                var message = new Message
                {
                    Id = Guid.NewGuid(),
                    ProcessId = processId,
                    ChaveMensagemOrigem = chave,
                    IdentificadorItem = parsed.IdentificadorItem,
                    Texto = parsed.Texto,
                    Categoria = parsed.Categoria,
                    DataHoraPortal = ParseBrasiliaDateTime(parsed.DataHoraTexto),
                    TipoRemetente = parsed.TipoRemetente,
                    IdentificadorRemetente = parsed.IdentificadorRemetente,
                    IdentificadorDestinatario = parsed.IdentificadorDestinatario,
                    CollectedAt = DateTimeOffset.UtcNow,
                };
                db.Messages.Add(message);
                novasMensagens.Add(message);
                newCount++;
            }

            await db.SaveChangesAsync(cancellationToken);

            if (reachedKnownMessage)
                break;
        }

        // Motor de eventos roda só sobre o delta desta sincronização (ver AlertEngine).
        await Alerting.AlertEngine.EvaluateNovasMensagensAsync(db, companyId, processId, novasMensagens, cancellationToken);

        return newCount;
    }

    private static async Task<int> CollectInformativosAsync(
        Persistence.ComprasMonitorDbContext db, ComprasGovClient client, Guid processId, string comprasGovId,
        SyncRun syncRun, CancellationToken cancellationToken)
    {
        ComprasGovResponse response;
        try
        {
            response = await client.GetInformativosAsync(comprasGovId);
        }
        catch
        {
            return 0;
        }

        await RecordApiRequestAsync(db, processId, "comprasnet-fase-externa", "informativos", response, cancellationToken);
        syncRun.EndpointsCalled++;

        IReadOnlyList<ParsedInformativo> parsedInformativos;
        try
        {
            parsedInformativos = InformativosParser.Parse(response.Body);
        }
        catch (JsonException)
        {
            return 0;
        }

        var newCount = 0;
        foreach (var parsed in parsedInformativos)
        {
            var contentHash = JsonHelpers.Sha256Hex(parsed.Mensagem);
            var alreadyKnown = await db.Informativos.AnyAsync(
                x => x.ProcessId == processId && x.ContentHash == contentHash, cancellationToken);
            if (alreadyKnown)
                continue;

            db.Informativos.Add(new Informativo
            {
                Id = Guid.NewGuid(),
                ProcessId = processId,
                Tipo = parsed.Tipo,
                Mensagem = parsed.Mensagem,
                DataHoraInclusao = ParseIsoDateTime(parsed.DataHoraInclusaoTexto),
                ContentHash = contentHash,
                CollectedAt = DateTimeOffset.UtcNow,
            });
            newCount++;
        }

        await db.SaveChangesAsync(cancellationToken);
        return newCount;
    }

    private static async Task RecordApiRequestAsync(
        Persistence.ComprasMonitorDbContext db, Guid processId, string service, string endpoint,
        ComprasGovResponse response, CancellationToken cancellationToken)
    {
        db.ApiRequests.Add(new ApiRequest
        {
            Id = Guid.NewGuid(),
            ProcessId = processId,
            Service = service,
            Endpoint = endpoint,
            HttpMethod = "GET",
            HttpStatus = response.HttpStatus,
            ResponseHeadersJson = JsonSerializer.Serialize(response.Headers),
            ResponseBody = response.Body,
            ResponseHash = JsonHelpers.Sha256Hex(response.Body),
            XVersionNumber = ComprasGovClient.XVersionNumber,
            RequestedAt = DateTimeOffset.UtcNow,
            ResponseTimeMs = response.ResponseTimeMs,
            ParserVersion = ParserVersion.Current,
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>`dataHora` do chat não declara fuso — assume-se horário de Brasília (ver Message.DataHoraPortal).</summary>
    private static DateTime ParseBrasiliaDateTime(string text)
    {
        if (DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
            return exact;

        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var loose))
            return loose;

        return DateTime.UtcNow;
    }

    private static DateTime ParseIsoDateTime(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)
            ? value.DateTime
            : DateTime.UtcNow;
}
