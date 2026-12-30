using System.Text.Json;
using System.Text.RegularExpressions;
using ComprasMonitor.Collector.Parsing;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Collector;

public readonly record struct ItemIngestResult(Guid ItemId, bool IsNew, bool WasChanged);

public readonly record struct PropostaIngestResult(int NewCount, int UpdatedCount);

/// <summary>
/// Núcleo de parsing+upsert do Compras.gov.br, compartilhado pelos dois caminhos de
/// coleta: o coletor automatizado ao vivo (<see cref="ComprasGovSyncService"/>, pausado —
/// ver COMPRASGOV_API_MAPEADA.md) e o endpoint de ingestão alimentado pela extensão de
/// navegador (captura passiva no navegador comum do usuário). Cada método aqui é puro
/// parse+upsert contra um <see cref="ComprasMonitorDbContext"/> já escopado — nenhuma
/// dependência de <see cref="ComprasGovClient"/>/Playwright.
/// </summary>
public static class ComprasGovIngestion
{
    /// <summary>
    /// Classifica uma URL capturada em um dos tipos de dado conhecidos (ver
    /// COMPRASGOV_API_MAPEADA.md §4). A ordem importa: os padrões mais específicos de
    /// "itens/{numero}/..." precisam ser checados antes do "itens" genérico.
    /// O prefixo <c>(?:^|/)</c> aceita URL absoluta, relativa à raiz ("/comprasnet-...") e
    /// relativa sem barra inicial ("comprasnet-..."), que é como a SPA às vezes chama fetch.
    /// Chat: o portal passou a servir as mensagens em <c>/comprasnet-mensagem/api/v2/chat/{id}</c>
    /// (capturado em produção, HTTP 206, ver docs/ingest-chat-api-v2.md); a rota antiga
    /// <c>/comprasnet-mensagem/v2/chat/{id}</c> continua aceita para reprocessar capturas
    /// anteriores. Sem a variante "api/", toda página do chat voltava "Desconhecido".
    /// Fase externa: na mesma mudança o portal passou a chamar
    /// <c>/comprasnet-fase-externa/api/v1/...</c> (enums e captcha/configuracao vistos em
    /// DiagnosticCaptures em 21/12/2026), e nenhum item/proposta do certame era gravado. O
    /// <c>api/</c> opcional logo após o nome do serviço segue essa convenção; capturas sem
    /// classificador ficam registradas como "nao-classificado:" (ver
    /// ComprasGovIngestEndpoint) para confirmar a rota exata.
    /// </summary>
    public static readonly (Regex Pattern, string Kind)[] Classifiers =
    [
        (new Regex(@"(?:^|/)comprasnet-fase-externa/(?:api/)?(?:public/)?v1/compras/[^/?]+/em-selecao-fornecedores/participacoes/(?<participante>\d+)/itens/(?<numero>-?\d+)/itens-grupo/propostas(?:\?|$)"), "PropostasParticipante"),
        // Área logada do fornecedor (sem "public/"), confirmadas em 22/12/2026 (fixtures
        // fornecedor_*.json): lista de itens/grupos, cada um com a proposta da própria empresa
        // ("propostaItem") ou com as dos licitantes ("propostasItem", paginada).
        (new Regex(@"(?:^|/)comprasnet-fase-externa/(?:api/)?v1/compras/[^/?]+/itens/em-selecao-fornecedores/?(?:\?|$)"), "PropostasFornecedor"),
        (new Regex(@"(?:^|/)comprasnet-fase-externa/(?:api/)?v1/compras/[^/?]+/em-selecao-fornecedores/(?:participacoes/\d+/itens(?:/-?\d+)?|itens/-?\d+)/propostas/?(?:\?|$)"), "PropostasFornecedor"),
        (new Regex(@"(?:^|/)comprasnet-fase-externa/(?:api/)?public/v1/compras/[^/?]+/itens/(?<numero>-?\d+)/detalhamento"), "Detalhamento"),
        (new Regex(@"(?:^|/)comprasnet-fase-externa/(?:api/)?public/v1/compras/[^/?]+/itens/(?<numero>-?\d+)/propostas"), "Propostas"),
        // Quadros "Anexos" e "Diligências" do fornecedor no item. O link de download
        // (".../diligencias/anexos-participante/...") fica de fora: é assinado e expira em 5 minutos.
        (new Regex(@"(?:^|/)comprasnet-fase-externa/(?:api/)?public/v1/compras/[^/?]+/itens/(?<numero>-?\d+)/participacoes/(?<participante>\d+)/anexos/?(?:\?|$)"), "Anexos"),
        (new Regex(@"(?:^|/)comprasnet-fase-externa/(?:api/)?public/v1/compras/[^/?]+/itens/(?<numero>-?\d+)/participacoes/(?<participante>\d+)/diligencias(?:/\d+)?/?(?:\?|$)"), "Diligencias"),
        (new Regex(@"(?:^|/)comprasnet-fase-externa/(?:api/)?public/v1/compras/[^/?]+/informativos"), "Informativos"),
        (new Regex(@"(?:^|/)comprasnet-fase-externa/(?:api/)?public/v1/compras/[^/?]+/quadro-informativo/(?<subtipo>avisos|esclarecimentos|impugnacoes)"), "Informativos"),
        // ".../compras/{id}/itens" é a lista paginada (array de 10 por página, HTTP 206) que a SPA
        // passou a usar, confirmada em 22/12/2026 (fixture itens_lista_api_v1.json); a raiz
        // ".../compras/{id}" hoje só traz os dados da compra.
        (new Regex(@"(?:^|/)comprasnet-fase-externa/(?:api/)?public/v1/compras/[^/?]+(?:/itens/?)?(?:\?|$)"), "Itens"),
        (new Regex(@"(?:^|/)comprasnet-mensagem/(?:api/)?v2/chat/[^/?]+/?(?:\?|$)"), "ChatPage"),
        // Chat filtrado por item (aba do item no portal): mesmo formato do chat geral, mais
        // "chaveCompra" (confirmado em 21/12/2026, fixture chat_item_api_v2.json). A dedup por
        // chaveMensagemNaOrigem evita repetir o que já veio pelo chat geral.
        (new Regex(@"(?:^|/)comprasnet-mensagem/(?:api/)?v2/chat/[^/?]+/itens/(?<item>[^/?]+)/?(?:\?|$)"), "ChatItem"),
        // Mensagens do quadro "Diligências": mesmo array do chat do item (fixture chat_diligencias_api_v1.json).
        (new Regex(@"(?:^|/)comprasnet-mensagem/(?:api/)?v1/chat/[^/?]+/itens/(?<item>[^/?]+)/participantes/\d+/diligencias/?(?:\?|$)"), "ChatItem"),
        (new Regex(@"(?:^|/)comprasnet-fase-externa/(?:api/)?v1/compras/[^/?]+/responsavel-operacao-compra"), "ResponsavelOperacao"),
    ];

    /// <summary>Classifica uma URL capturada; retorna null quando nada bate.</summary>
    public static (string Kind, Match Match)? ClassifyUrl(string url)
    {
        foreach (var (pattern, kind) in Classifiers)
        {
            var match = pattern.Match(url);
            if (match.Success)
                return (kind, match);
        }
        return null;
    }

    public static string HashApiKey(string rawKey) => JsonHelpers.Sha256Hex(rawKey);

    /// <summary>Wrapper público de <see cref="JsonHelpers"/> (internal ao projeto) — usado por
    /// outros projetos que precisam do mesmo hash de conteúdo (ex.: DiagnosticCaptureEndpoint).</summary>
    public static string Sha256Hex(string content) => JsonHelpers.Sha256Hex(content);

    public static async Task<int> IngestPropostasParticipanteAsync(ComprasMonitorDbContext db, Guid processId,
        int grupoNumero, string participante, string body, CancellationToken ct = default)
    {
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("Lista de itens esperada.");
        var novos = 0;
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            if (entry.GetInt("numero") is not { } numero) throw new JsonException("Número do item ausente.");
            await IngestItensAsync(db, processId, entry.GetRawText(), ct);
            var item = await db.ProcessItems.FirstAsync(i => i.ProcessId == processId && i.Numero == numero, ct);
            var group = await db.ProcessItems.FirstOrDefaultAsync(i => i.ProcessId == processId && i.Numero == grupoNumero && i.Tipo == "G", ct);
            if (group is not null) item.ParentItemId = group.Id;
            if (entry.GetObject("propostaItem") is { } proposta)
            {
                if (proposta.GetObject("participante")?.GetString("identificacao") != participante)
                    throw new JsonException("Participante da proposta diverge da URL.");
                var result = await IngestPropostasAsync(db, processId, numero, "[" + proposta.GetRawText() + "]", ct);
                novos += result.NewCount;
            }
        }
        await db.SaveChangesAsync(ct);
        return novos;
    }

    /// <summary>Área logada do fornecedor: array de itens/grupos com "propostaItem" ou "propostasItem".
    /// Diferente de <see cref="IngestPropostasParticipanteAsync"/>, as entradas são os próprios
    /// grupos e itens avulsos, não os itens de um grupo — nenhum vínculo é alterado.</summary>
    public static async Task<int> IngestPropostasFornecedorAsync(
        ComprasMonitorDbContext db, Guid processId, string body, CancellationToken ct = default)
    {
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("Lista de itens esperada.");
        var novos = 0;
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            if (entry.GetInt("numero") is not { } numero) throw new JsonException("Número do item ausente.");
            await IngestItensAsync(db, processId, entry.GetRawText(), ct);
            var propostas = entry.GetObject("propostaItem") is { } propria ? "[" + propria.GetRawText() + "]" : entry.GetRawText();
            novos += (await IngestPropostasAsync(db, processId, numero, propostas, ct)).NewCount;
        }
        return novos;
    }

    public static async Task<IReadOnlyList<ItemIngestResult>> IngestItensAsync(
        ComprasMonitorDbContext db, Guid processId, string rawBody, CancellationToken cancellationToken = default)
    {
        var parsedItems = ItemsParser.Parse(rawBody);
        var itemIdByIdentificador = new Dictionary<string, Guid>();
        var results = new List<ItemIngestResult>();

        // Grupos (tipo G) primeiro, para existirem quando um item "S" precisar do ParentItemId.
        foreach (var parsedItem in parsedItems.OrderBy(i => i.Tipo == "S" ? 1 : 0))
        {
            var (itemId, isNew, changed) = await UpsertItemAsync(db, processId, parsedItem, itemIdByIdentificador, cancellationToken);
            itemIdByIdentificador[parsedItem.Identificador] = itemId;
            results.Add(new ItemIngestResult(itemId, isNew, changed));
        }

        return results;
    }

    public static async Task<Guid?> IngestDetalhamentoAsync(
        ComprasMonitorDbContext db, Guid processId, int numero, string rawBody, CancellationToken cancellationToken = default)
    {
        var existing = await db.ProcessItems.Include(x => x.ParentItem).FirstOrDefaultAsync(
            x => x.ProcessId == processId && x.Numero == numero, cancellationToken);
        if (existing is null)
        {
            // A listagem (itens/{id}) pode nunca ter sido capturada — o usuário pode ter
            // navegado direto para a página de um item específico. O corpo do detalhamento
            // já traz numero+tipo+identificador no nível raiz, na mesma forma que um item da
            // listagem (ver ItemsParser.Walk) — cria o item a partir dele em vez de descartar
            // a captura silenciosamente. Vínculo com o grupo pai fica pendente até a listagem
            // (ou o detalhamento do próprio grupo) ser capturada.
            var bootstrapped = await IngestItensAsync(db, processId, rawBody, cancellationToken);
            if (bootstrapped.Count == 0)
                return null;
            existing = await db.ProcessItems.Include(x => x.ParentItem).FirstOrDefaultAsync(
                x => x.Id == bootstrapped[0].ItemId, cancellationToken);
            if (existing is null)
                return null;
        }

        var baseline = ToParsedItem(existing);
        var merged = ItemsParser.MergeDetalhamento(baseline, rawBody);

        var itemIdByIdentificador = new Dictionary<string, Guid>();
        if (existing.ParentItemId is { } parentId)
        {
            var parent = await db.ProcessItems.FirstOrDefaultAsync(x => x.Id == parentId, cancellationToken);
            if (parent is not null)
                itemIdByIdentificador[parent.Identificador] = parent.Id;
        }

        var (itemId, _, _) = await UpsertItemAsync(db, processId, merged, itemIdByIdentificador, cancellationToken);
        return itemId;
    }

    public static async Task<PropostaIngestResult> IngestPropostasAsync(
        ComprasMonitorDbContext db, Guid processId, int numero, string rawBody, CancellationToken cancellationToken = default)
    {
        var item = await db.ProcessItems.FirstOrDefaultAsync(
            x => x.ProcessId == processId && x.Numero == numero, cancellationToken);
        if (item is null)
        {
            // Mesmo raciocínio de IngestDetalhamentoAsync: a resposta de propostas também
            // traz numero+tipo+identificador no nível raiz do item/grupo (ver §4.3) — cria o
            // item a partir dela em vez de descartar a captura.
            var bootstrapped = await IngestItensAsync(db, processId, rawBody, cancellationToken);
            if (bootstrapped.Count == 0)
                return new PropostaIngestResult(0, 0);
            item = await db.ProcessItems.FirstOrDefaultAsync(x => x.Id == bootstrapped[0].ItemId, cancellationToken);
            if (item is null)
                return new PropostaIngestResult(0, 0);
        }

        var newCount = 0;
        var updatedCount = 0;
        foreach (var parsedProposal in PropostasParser.Parse(rawBody))
        {
            var participantId = await UpsertParticipantAsync(db, processId, parsedProposal, cancellationToken);
            var isNew = await UpsertProposalAsync(db, processId, item.Id, participantId, parsedProposal, cancellationToken);
            if (isNew) newCount++; else updatedCount++;
        }

        return new PropostaIngestResult(newCount, updatedCount);
    }

    /// <summary>
    /// Ingere uma página do chat. <c>PageEmpty</c> distingue "página sem nenhuma mensagem"
    /// de "página com mensagens, mas nenhuma nova/conhecida" (ex.: chave malformada) — o
    /// caminho ao vivo (<see cref="ComprasGovSyncService"/>) usa essa distinção para decidir
    /// quando parar de paginar, igual ao comportamento original. <c>EstruturaReconhecida</c>
    /// falso (corpo não-JSON ou JSON fora do formato conhecido, ver <see cref="ChatPageParse"/>)
    /// também sinaliza <c>PageEmpty</c>, e o endpoint da extensão o reporta em vez de contar a
    /// página como capturada.
    /// </summary>
    public static async Task<(int NewCount, bool ReachedKnownMessage, bool PageEmpty, bool EstruturaReconhecida)> IngestChatPageAsync(
        ComprasMonitorDbContext db, Guid companyId, Guid processId, string rawBody, CancellationToken cancellationToken = default)
    {
        ChatPageParse pagina;
        try
        {
            pagina = ChatParser.Analisar(rawBody);
        }
        catch (JsonException)
        {
            return (0, false, true, false);
        }

        if (!pagina.EstruturaReconhecida)
            return (0, false, true, false);

        var parsedMessages = pagina.Mensagens;
        if (parsedMessages.Count == 0)
            return (0, false, true, true);

        var newCount = 0;
        var reachedKnownMessage = false;
        var novasMensagens = new List<Message>();
        // A consulta ao banco não enxerga o que foi adicionado nesta página e ainda não salvo:
        // a mesma chave repetida no corpo violaria o índice único (ProcessId, ChaveMensagemOrigem).
        var chavesDestaPagina = new HashSet<Guid>();

        foreach (var parsed in parsedMessages)
        {
            if (!Guid.TryParse(parsed.ChaveMensagemOrigem, out var chave))
                continue;
            if (!chavesDestaPagina.Add(chave))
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
        await Alerting.AlertEngine.EvaluateNovasMensagensAsync(db, companyId, processId, novasMensagens, cancellationToken);
        await Alerting.AgendaEngine.EvaluateNovasMensagensAsync(db, processId, novasMensagens, cancellationToken);

        return (newCount, reachedKnownMessage, false, true);
    }

    public static async Task<int> IngestInformativosAsync(
        ComprasMonitorDbContext db, Guid companyId, Guid processId, string rawBody, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ParsedInformativo> parsedInformativos;
        try
        {
            parsedInformativos = InformativosParser.Parse(rawBody);
        }
        catch (JsonException)
        {
            return 0;
        }

        var newCount = 0;
        var novosInformativos = new List<Informativo>();
        // O portal pode repetir o mesmo texto na mesma resposta (visto em 23/12/2026). O
        // segundo não está no banco ainda, e inseri-lo violava IX_Informativos_ProcessId_ContentHash
        // — o lote inteiro da extensão voltava HTTP 500, levando junto os detalhamentos de itens.
        var destaResposta = new Dictionary<string, Informativo>();
        foreach (var parsed in parsedInformativos)
        {
            var contentHash = JsonHelpers.Sha256Hex(parsed.Mensagem);
            var existing = destaResposta.GetValueOrDefault(contentHash)
                ?? await db.Informativos.FirstOrDefaultAsync(
                    x => x.ProcessId == processId && x.ContentHash == contentHash, cancellationToken);
            if (existing is not null)
            {
                // A resposta de um esclarecimento/impugnação costuma chegar numa captura
                // posterior à pergunta — completa o registro existente em vez de duplicá-lo.
                if (existing.Resposta is null && parsed.Resposta is not null)
                    existing.Resposta = parsed.Resposta;
                continue;
            }

            var informativo = new Informativo
            {
                Id = Guid.NewGuid(),
                ProcessId = processId,
                Tipo = parsed.Tipo,
                Mensagem = parsed.Mensagem,
                Resposta = parsed.Resposta,
                DataHoraInclusao = ParseIsoDateTime(parsed.DataHoraInclusaoTexto),
                ContentHash = contentHash,
                CollectedAt = DateTimeOffset.UtcNow,
            };
            db.Informativos.Add(informativo);
            destaResposta[contentHash] = informativo;
            novosInformativos.Add(informativo);
            newCount++;
        }

        await db.SaveChangesAsync(cancellationToken);
        await Alerting.AlertEngine.EvaluateNovosInformativosAsync(db, companyId, processId, novosInformativos, cancellationToken);
        return newCount;
    }

    /// <summary>Grava os anexos ainda não conhecidos do fornecedor no item. Nulo = estrutura
    /// desconhecida, nada gravado.</summary>
    public static async Task<int?> IngestAnexosAsync(
        ComprasMonitorDbContext db, Guid processId, int itemNumero, string participante, string rawBody, CancellationToken cancellationToken = default)
    {
        if (AnexosParser.Parse(rawBody) is not { } anexos)
            return null;
        return await GravarAnexosAsync(db, processId, itemNumero, participante, null, false, anexos, cancellationToken);
    }

    /// <summary>Lista ou detalhe das diligências do fornecedor no item; só o detalhe traz anexos.
    /// Devolve quantas são novas. Nulo = estrutura desconhecida, nada gravado.</summary>
    public static async Task<int?> IngestDiligenciasAsync(
        ComprasMonitorDbContext db, Guid processId, int itemNumero, string participante, string rawBody, CancellationToken cancellationToken = default)
    {
        if (DiligenciasParser.Parse(rawBody) is not { } diligencias)
            return null;

        var novas = 0;
        foreach (var d in diligencias)
        {
            var existente = await db.Diligencias.FirstOrDefaultAsync(x => x.ProcessId == processId && x.IdOrigem == d.Id, cancellationToken);
            if (existente is null)
            {
                existente = new Diligencia
                {
                    Id = Guid.NewGuid(),
                    ProcessId = processId,
                    IdOrigem = d.Id,
                    ItemNumero = itemNumero,
                    ParticipanteIdentificacao = participante,
                };
                db.Diligencias.Add(existente);
                novas++;
            }
            existente.Motivo = d.Motivo ?? existente.Motivo;
            existente.Situacao = d.Situacao ?? existente.Situacao;
            existente.SituacaoUltimaSolicitacaoAnexos = d.SituacaoUltimaSolicitacaoAnexos ?? existente.SituacaoUltimaSolicitacaoAnexos;
            existente.CriadaEm = d.CriadaEm ?? existente.CriadaEm;
            existente.CollectedAt = DateTimeOffset.UtcNow;
            // Salva antes da próxima: um id repetido no corpo violaria o índice único.
            await db.SaveChangesAsync(cancellationToken);
            await GravarAnexosAsync(db, processId, itemNumero, participante, d.Id, true, d.AnexosGoverno, cancellationToken);
            await GravarAnexosAsync(db, processId, itemNumero, participante, d.Id, false, d.AnexosParticipante, cancellationToken);
        }
        return novas;
    }

    private static async Task<int> GravarAnexosAsync(
        ComprasMonitorDbContext db, Guid processId, int itemNumero, string participante, long? diligencia, bool doOrgao,
        IReadOnlyList<ParsedAnexo> anexos, CancellationToken cancellationToken)
    {
        if (anexos.Count == 0)
            return 0;
        var conhecidos = (await db.ParticipacaoAnexos
            .Where(a => a.ProcessId == processId && a.ItemNumero == itemNumero && a.ParticipanteIdentificacao == participante)
            .Select(a => a.ContentHash).ToListAsync(cancellationToken)).ToHashSet();
        var novos = 0;
        foreach (var anexo in anexos)
        {
            var hash = JsonHelpers.Sha256Hex($"{diligencia}\n{doOrgao}\n{anexo.Nome}\n{anexo.DataHoraTexto}");
            if (!conhecidos.Add(hash))
                continue;
            db.ParticipacaoAnexos.Add(new ParticipacaoAnexo
            {
                Id = Guid.NewGuid(),
                ProcessId = processId,
                ItemNumero = itemNumero,
                ParticipanteIdentificacao = participante,
                DiligenciaIdOrigem = diligencia,
                DoOrgao = doOrgao,
                Nome = anexo.Nome,
                EnviadoEm = anexo.EnviadoEm,
                ContentHash = hash,
                CollectedAt = DateTimeOffset.UtcNow,
            });
            novos++;
        }
        await db.SaveChangesAsync(cancellationToken);
        return novos;
    }

    /// <summary>
    /// "Informações adicionais da compra" — atualiza campos do Process, nunca cria/apaga
    /// nada. `NumeroControlePncp` só é gravado em Process.PncpId se ainda estiver vazio e não
    /// colidir com outro processo da empresa (evita sobrescrever um vínculo já confirmado
    /// manualmente via /Oportunidades e evita violar o índice único).
    /// </summary>
    public static async Task<bool> IngestResponsavelOperacaoAsync(
        ComprasMonitorDbContext db, Guid processId, string rawBody, CancellationToken cancellationToken = default)
    {
        ParsedResponsavelOperacao parsed;
        try
        {
            parsed = ResponsavelOperacaoParser.Parse(rawBody);
        }
        catch (JsonException)
        {
            return false;
        }

        var process = await db.Processes.FirstOrDefaultAsync(x => x.Id == processId, cancellationToken);
        if (process is null)
            return false;

        process.TipoObjeto = parsed.TipoObjeto ?? process.TipoObjeto;
        process.PeriodoPropostaInicioTexto = parsed.PeriodoPropostaInicioTexto ?? process.PeriodoPropostaInicioTexto;
        process.PeriodoPropostaFimTexto = parsed.PeriodoPropostaFimTexto ?? process.PeriodoPropostaFimTexto;
        process.DataPrevistaAberturaSessaoTexto = parsed.DataPrevistaAberturaSessaoTexto ?? process.DataPrevistaAberturaSessaoTexto;
        process.ResponsavelOperacaoNome = parsed.ResponsavelNome ?? process.ResponsavelOperacaoNome;

        if (process.PncpId is null && parsed.NumeroControlePncp is not null)
        {
            var colide = await db.Processes.AnyAsync(
                x => x.PncpId == parsed.NumeroControlePncp && x.Id != processId, cancellationToken);
            if (!colide)
            {
                process.PncpId = parsed.NumeroControlePncp;
                await Connectors.ProcessSourceUpsert.EnsureAsync(
                    db, process.Id, process.CompanyId, Domain.Connectors.PortalIds.Pncp, Domain.Connectors.ConnectorIds.PncpApi,
                    parsed.NumeroControlePncp, null, null, cancellationToken);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public static async Task RecordApiRequestAsync(
        ComprasMonitorDbContext db, Guid processId, string service, string endpoint, ApiRequestSource source,
        int httpStatus, string responseBody, IReadOnlyDictionary<string, string>? responseHeaders,
        string? xVersionNumber, int responseTimeMs, CancellationToken cancellationToken = default)
    {
        db.ApiRequests.Add(new ApiRequest
        {
            Id = Guid.NewGuid(),
            ProcessId = processId,
            Source = source,
            Service = service,
            Endpoint = endpoint,
            HttpMethod = "GET",
            HttpStatus = httpStatus,
            ResponseHeadersJson = responseHeaders is null ? null : JsonSerializer.Serialize(responseHeaders),
            ResponseBody = responseBody,
            ResponseHash = JsonHelpers.Sha256Hex(responseBody),
            XVersionNumber = xVersionNumber,
            RequestedAt = DateTimeOffset.UtcNow,
            ResponseTimeMs = responseTimeMs,
            ParserVersion = ParserVersion.Current,
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static async Task<(Guid ItemId, bool IsNew, bool WasChanged)> UpsertItemAsync(
        ComprasMonitorDbContext db,
        Guid processId,
        ParsedItem parsed,
        IReadOnlyDictionary<string, Guid> itemIdByIdentificador,
        CancellationToken cancellationToken)
    {
        var existing = await db.ProcessItems.FirstOrDefaultAsync(
            x => x.ProcessId == processId && x.Numero == parsed.Numero, cancellationToken);
        var isNew = existing is null;
        // Lista de itens e página de propostas descrevem o mesmo item com conjuntos de campos
        // diferentes, então o hash muda só por trocar de fonte. Alteração de verdade é mudança nos
        // campos que as duas trazem, ou de valor estimado quando os dois lados o informam — sem
        // isso, reabrir a lista alertaria "mudança" em cada item já aberto.
        var wasChanged = existing is not null && (
            existing.Situacao != parsed.Situacao || existing.Fase != parsed.Fase
            || existing.Homologado != parsed.Homologado || existing.JulgHabEncerrada != parsed.JulgHabEncerrada
            || existing.QuantidadeSolicitada != parsed.QuantidadeSolicitada
            || Difere(existing.ValorEstimadoUnitario, parsed.ValorEstimadoUnitario)
            || Difere(existing.ValorEstimadoTotal, parsed.ValorEstimadoTotal));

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
        // A página do item (propostas/detalhamento) não diz a que grupo ele pertence: sem esta
        // ressalva, reabri-la soltava o item do grupo já conhecido.
        existing.ParentItemId = parentItemId ?? (parsed.Tipo == "S" ? existing.ParentItemId : null);
        existing.Descricao = parsed.Descricao;
        existing.DescricaoDetalhada = parsed.DescricaoDetalhada ?? existing.DescricaoDetalhada;
        existing.TipoItemCatalogo = parsed.TipoItemCatalogo;
        existing.Situacao = parsed.Situacao;
        existing.Fase = parsed.Fase;
        existing.Homologado = parsed.Homologado;
        existing.SituacaoEnvioResultado = parsed.SituacaoEnvioResultado ?? existing.SituacaoEnvioResultado;
        existing.JulgHabEncerrada = parsed.JulgHabEncerrada;
        existing.NumeroSessaoJulgHab = parsed.NumeroSessaoJulgHab;
        existing.PossuiDiligenciaFinalizada = parsed.PossuiDiligenciaFinalizada;
        existing.PossuiOrcamentoSigiloso = parsed.PossuiOrcamentoSigiloso;
        existing.ExigenciaConteudoNacional = parsed.ExigenciaConteudoNacional;
        existing.ParticipacaoExclusivaMeEpp = parsed.ParticipacaoExclusivaMeEpp;
        existing.TipoTratamentoDiferenciadoMeEpp = parsed.TipoTratamentoDiferenciadoMeEpp;
        existing.UtilizaMargemPreferencia = parsed.UtilizaMargemPreferencia;
        existing.ResolucaoMargemPreferencia = parsed.ResolucaoMargemPreferencia ?? existing.ResolucaoMargemPreferencia;
        existing.QtdeAceita = parsed.QtdeAceita ?? existing.QtdeAceita;
        existing.QtdeAdjudicada = parsed.QtdeAdjudicada ?? existing.QtdeAdjudicada;
        existing.PriorizarAbertura = parsed.PriorizarAbertura;
        existing.DisputaPorValorUnitario = parsed.DisputaPorValorUnitario;
        existing.QtdeItensDoGrupo = parsed.QtdeItensDoGrupo ?? existing.QtdeItensDoGrupo;
        existing.QuantidadeSolicitada = parsed.QuantidadeSolicitada;
        existing.UnidadeFornecimento = parsed.UnidadeFornecimento ?? existing.UnidadeFornecimento;
        // A página de propostas não traz o valor estimado: não apagar o que veio da lista.
        existing.ValorEstimado = parsed.ValorEstimado ?? existing.ValorEstimado;
        existing.ValorEstimadoUnitario = parsed.ValorEstimadoUnitario ?? existing.ValorEstimadoUnitario;
        existing.ValorEstimadoTotal = parsed.ValorEstimadoTotal ?? existing.ValorEstimadoTotal;
        existing.TipoVariacaoMinimaEntreLances = parsed.TipoVariacaoMinimaEntreLances ?? existing.TipoVariacaoMinimaEntreLances;
        existing.VariacaoMinimaEntreLances = parsed.VariacaoMinimaEntreLances ?? existing.VariacaoMinimaEntreLances;
        existing.ContentHash = contentHash;
        existing.ParserVersion = ParserVersion.Current;
        existing.CollectedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
        return (existing.Id, isNew, wasChanged);
    }

    private static bool Difere(decimal? antes, decimal? agora) => antes is not null && agora is not null && antes != agora;

    internal static async Task<Guid> UpsertParticipantAsync(
        ComprasMonitorDbContext db, Guid processId, ParsedProposal parsed, CancellationToken cancellationToken)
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

    internal static async Task<bool> UpsertProposalAsync(
        ComprasMonitorDbContext db, Guid processId, Guid processItemId, Guid participantId,
        ParsedProposal parsed, CancellationToken cancellationToken)
    {
        var existing = await db.Proposals.FirstOrDefaultAsync(
            x => x.ProcessItemId == processItemId && x.ParticipantId == participantId, cancellationToken);
        var isNew = existing is null;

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
        // Ausência não apaga: não está confirmado que a página pública do item traga o negociado, e
        // reabri-la perderia o que veio da área do fornecedor.
        if ((parsed.ValorNegociadoTotal ?? parsed.ValorNegociadoUnitario ?? parsed.ValorNegociadoInformado) is not null)
        {
            existing.ValorNegociadoInformado = parsed.ValorNegociadoInformado;
            existing.ValorNegociadoUnitario = parsed.ValorNegociadoUnitario;
            existing.ValorNegociadoTotal = parsed.ValorNegociadoTotal;
        }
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
        return isNew;
    }

    private static ParsedItem ToParsedItem(ProcessItem item) => new(
        item.Numero, item.Tipo, item.Identificador,
        item.ParentItem?.Identificador,
        item.Descricao, item.DescricaoDetalhada, item.QtdeItensDoGrupo, item.TipoItemCatalogo,
        item.Situacao, item.Fase, item.Homologado, item.SituacaoEnvioResultado, item.JulgHabEncerrada,
        item.NumeroSessaoJulgHab, item.PossuiDiligenciaFinalizada, item.PossuiOrcamentoSigiloso,
        item.ExigenciaConteudoNacional, item.ParticipacaoExclusivaMeEpp, item.TipoTratamentoDiferenciadoMeEpp,
        item.UtilizaMargemPreferencia, item.PriorizarAbertura, item.DisputaPorValorUnitario,
        item.QuantidadeSolicitada, item.UnidadeFornecimento, item.ValorEstimado, item.ValorEstimadoUnitario,
        item.ValorEstimadoTotal, item.TipoVariacaoMinimaEntreLances, item.VariacaoMinimaEntreLances,
        item.ResolucaoMargemPreferencia, item.QtdeAceita, item.QtdeAdjudicada);

    /// <summary>`dataHora` do chat não declara fuso — assume-se horário de Brasília (ver Message.DataHoraPortal).</summary>
    internal static DateTime ParseBrasiliaDateTime(string text)
    {
        if (DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var exact))
            return TimeZoneInfo.ConvertTimeToUtc(exact, TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));

        if (DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var loose))
            return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(loose, DateTimeKind.Unspecified), TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));

        return DateTime.UtcNow;
    }

    private static DateTime ParseIsoDateTime(string text) =>
        DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var value)
            ? value.UtcDateTime
            : DateTime.UtcNow;
}
