using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Connectors;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ComprasMonitor.Web.Infrastructure;

public sealed record IngestCaptura(string Url, int HttpStatus, string Body, DateTimeOffset CapturedAt);

public sealed record IngestRequest(string ComprasGovId, List<IngestCaptura> Capturas);

public sealed record IngestResultado(string Url, string ClassificadoComo, bool Processado, int? Novos);

public sealed record IngestResponse(Guid? ProcessId, List<IngestResultado> Resultados);

/// <summary>Item da fila de certames cadastrados, do mais para o menos desatualizado.</summary>
public sealed record FilaItem(string ComprasGovId, string? Title, string? OrgaoNome, DateTimeOffset? LastSyncAt);

/// <summary>Item/grupo cuja captura (detalhamento e/ou propostas) está ausente ou nunca
/// aconteceu — ver HandleCoberturaAsync.</summary>
public sealed record ItemPendente(int Numero, string Identificador, string? Descricao, bool FaltaDetalhamento, bool FaltaPropostas);

/// <summary>Cobertura de captura de um certame: quando cada área foi vista pela última vez
/// e quais itens ainda faltam — usado pelo painel da extensão pra indicar exatamente o que
/// falta abrir, em vez do usuário adivinhar (ver popup.js). <c>ItensOficiais</c> é só a
/// contagem da API de dados abertos: serve para avisar que a lista de itens capturada está
/// incompleta, nunca para casar item com item (numeração sem correspondência confirmada,
/// ver <see cref="ItemOficial"/>).</summary>
public sealed record CoberturaResponse(
    string ComprasGovId, DateTimeOffset? ChatUltimaCapturaEm, DateTimeOffset? InformativosUltimaCapturaEm, List<ItemPendente> ItensPendentes,
    IReadOnlyList<LacunaChat> ChatLacunas, int ItensConhecidos, int ItensOficiais,
    string? MeusItensTexto, List<MeuItem> MeusItens, List<GrupoIncompleto> GruposIncompletos);

/// <summary>Grupo cujos itens não foram todos capturados. A lista do portal traz só a linha do
/// grupo; os itens vêm ao abrir a proposta de um fornecedor na página do grupo.</summary>
public sealed record GrupoIncompleto(int Numero, string Identificador, int Capturados, int Total);

/// <summary>Item da empresa: indicado pelo usuário ou com proposta do CNPJ dela já capturada.</summary>
public sealed record MeuItem(int Numero, DateTimeOffset? PropostasCapturadasEm);

public sealed record MeusItensRequest(string? Itens);

/// <summary>
/// Lógica do POST /api/ingest/comprasgov — alimentado pela extensão de navegador (captura
/// passiva no navegador comum do usuário, ver COMPRASGOV_API_MAPEADA.md ADENDO 3 e
/// browser-extension/). Só grava dado de um certame já cadastrado manualmente pela empresa
/// — um comprasGovId sem Process correspondente retorna 404 para tornar a falha visível.
/// Nunca persiste a URL bruta capturada: o
/// `Endpoint` gravado em ApiRequest é derivado do tipo classificado — blindagem extra contra
/// vazamento do token `captcha`. A exceção são as capturas sem classificador, gravadas como
/// "nao-classificado:" + caminho já normalizado (sem host e sem query, onde fica o token).
/// </summary>
public static class ComprasGovIngestEndpoint
{
    /// <summary>
    /// Resolve a chave de API do header X-Api-Key para uma CompanyId. Usado por todos os
    /// endpoints alimentados pela extensão — nunca aceita CompanyId de outro lugar.
    /// </summary>
    public static async Task<Guid?> ResolveCompanyIdAsync(HttpRequest request, string connectionString, CancellationToken cancellationToken)
    {
        var apiKey = request.Headers["X-Api-Key"].FirstOrDefault();
        if (string.IsNullOrEmpty(apiKey) || !apiKey.StartsWith("cme_", StringComparison.Ordinal))
            return null;

        var keyHash = ComprasGovIngestion.HashApiKey(apiKey);

        await using var lookupDb = ComprasMonitorDbContextFactory.Create(connectionString, Guid.Empty);
        var key = await lookupDb.ApiKeys.IgnoreQueryFilters()
            .FirstOrDefaultAsync(k => k.KeyHash == keyHash && k.RevokedAt == null, cancellationToken);
        if (key is null)
            return null;

        key.LastUsedAt = DateTimeOffset.UtcNow;
        await lookupDb.SaveChangesAsync(cancellationToken);

        return key.CompanyId;
    }

    /// <summary>
    /// Certames cadastrados e monitorados, do mais para o menos desatualizado (nunca
    /// sincronizado primeiro). Usado pelo painel da extensão para o usuário escolher, com um
    /// clique real, qual certame abrir em seguida — nunca para navegação automática (ver
    /// ADENDO 3: automação dispara o hCaptcha mesmo sem CDP, por sinais comportamentais).
    /// </summary>
    public static async Task<IResult> HandleFilaAsync(ComprasMonitorDbContext db, CancellationToken cancellationToken)
    {
        var fila = await db.Processes
            .Where(p => p.ComprasGovId != null && p.MonitoringEnabled)
            .OrderBy(p => p.LastSyncAt == null ? 0 : 1).ThenBy(p => p.LastSyncAt)
            .Select(p => new FilaItem(p.ComprasGovId!, p.Title, p.OrgaoNome, p.LastSyncAt))
            .ToListAsync(cancellationToken);

        return Results.Ok(fila);
    }

    /// <summary>
    /// Cobertura de captura de um certame — quando chat/informativos foram vistos pela
    /// última vez e quais itens/grupos ainda não tiveram detalhamento e/ou propostas
    /// capturados. Usado pelo painel da extensão pra listar exatamente o que falta abrir no
    /// portal em vez do usuário ter que adivinhar (ver popup.js) — a extensão continua sem
    /// disparar nenhuma navegação sozinha.
    /// </summary>
    public static async Task<IResult> HandleCoberturaAsync(
        ComprasMonitorDbContext db, string comprasGovId, CancellationToken cancellationToken)
    {
        var process = await db.Processes.Include(p => p.Items)
            .FirstOrDefaultAsync(p => p.ComprasGovId == comprasGovId, cancellationToken);
        if (process is null)
            return Results.NotFound();

        var endpoints = await db.ApiRequests
            .Where(r => r.ProcessId == process.Id)
            .Select(r => new { r.Endpoint, r.RequestedAt })
            .ToListAsync(cancellationToken);

        DateTimeOffset? UltimaCapturaQueBate(Func<string, bool> combina) =>
            endpoints.Where(e => combina(e.Endpoint)).Select(e => (DateTimeOffset?)e.RequestedAt).OrderByDescending(x => x).FirstOrDefault();

        var chatUltimaCapturaEm = UltimaCapturaQueBate(e => e.StartsWith("chat?page=", StringComparison.Ordinal));
        var informativosUltimaCapturaEm = UltimaCapturaQueBate(
            e => e == "informativos" || e.StartsWith("quadro-informativo/", StringComparison.Ordinal));

        // A disputa é no grupo: as propostas vêm da página dele (número negativo), e as de cada item
        // vêm junto, ao abrir um fornecedor. Por isso o item de grupo conhecido não conta como
        // página a abrir. O detalhamento é só dos itens.
        var itensPendentes = process.Items
            .Select(i => new
            {
                Item = i,
                FaltaDetalhamento = i.Tipo != "G" && !endpoints.Any(e => e.Endpoint == $"itens/{i.Numero}/detalhamento"),
                FaltaPropostas = i.ParentItemId is null && !endpoints.Any(e => e.Endpoint == $"itens/{i.Numero}/propostas"),
            })
            .Where(x => x.FaltaDetalhamento || x.FaltaPropostas)
            // Ordem estável: o "Próximo pendente" da extensão percorre a lista em sequência.
            .OrderBy(x => x.Item.Numero)
            .Select(x => new ItemPendente(x.Item.Numero, x.Item.Identificador, x.Item.Descricao, x.FaltaDetalhamento, x.FaltaPropostas))
            .ToList();

        const string prefixoChat = "chat?page=";
        var paginasChat = await db.ApiRequests
            .Where(r => r.ProcessId == process.Id && r.Endpoint.StartsWith(prefixoChat))
            .Select(r => new { r.Endpoint, r.RequestedAt, r.ResponseBody })
            .ToListAsync(cancellationToken);
        var chatLacunas = CoberturaChat.Lacunas(paginasChat
            .Where(p => int.TryParse(p.Endpoint.AsSpan(prefixoChat.Length), out _))
            .Select(p => new PaginaChatCapturada(int.Parse(p.Endpoint.AsSpan(prefixoChat.Length)), p.RequestedAt, p.ResponseBody)));

        var itensOficiais = await db.ItensOficiais.CountAsync(i => i.ProcessId == process.Id, cancellationToken);

        // Mesma comparação do relatório (ProcessoRelatorio.EhSuaEmpresa). Só enxerga o que já foi
        // capturado: a lista de itens do portal não diz quem participou, daí a indicação manual.
        var documento = new string((await db.Companies.Where(c => c.Id == process.CompanyId)
            .Select(c => c.Document).FirstOrDefaultAsync(cancellationToken) ?? "").Where(char.IsAsciiDigit).ToArray());
        var comProposta = documento.Length == 0 ? [] : await db.Proposals
            .Where(p => p.ProcessId == process.Id && p.Participant!.Identificacao == documento)
            .Select(p => p.ProcessItemId).ToListAsync(cancellationToken);
        var numerosMeus = process.Items.Where(i => comProposta.Contains(i.Id)).Select(i => i.Numero)
            .Union(SelecaoItens.Ler(process.MeusItens) ?? []).ToHashSet();
        // A indicação é por número de item, mas a página a abrir é a do grupo dele.
        var gruposMeus = process.Items.Where(i => i.ParentItemId is not null && numerosMeus.Contains(i.Numero))
            .Select(i => i.ParentItemId!.Value).ToHashSet();
        numerosMeus.ExceptWith(process.Items.Where(i => i.ParentItemId is not null).Select(i => i.Numero));
        numerosMeus.UnionWith(process.Items.Where(i => gruposMeus.Contains(i.Id)).Select(i => i.Numero));
        var meusItens = numerosMeus
            .Order()
            .Select(n => new MeuItem(n, UltimaCapturaQueBate(e => e == $"itens/{n}/propostas")))
            .ToList();

        var grupos = process.Items.Where(i => i.Tipo == "G").OrderBy(i => i.Numero)
            .Select(g => new GrupoIncompleto(g.Numero, g.Identificador, process.Items.Count(i => i.ParentItemId == g.Id), g.QtdeItensDoGrupo ?? 0))
            .ToList();
        // O portal declara quantos itens cada grupo tem: a lista está completa mesmo sem eles.
        var itensConhecidos = process.Items.Count(i => i.Tipo != "G") + grupos.Sum(g => Math.Max(0, g.Total - g.Capturados));

        return Results.Ok(new CoberturaResponse(
            comprasGovId, chatUltimaCapturaEm, informativosUltimaCapturaEm, itensPendentes,
            chatLacunas, itensConhecidos, itensOficiais,
            process.MeusItens, meusItens, grupos.Where(g => g.Capturados < g.Total).ToList()));
    }

    /// <summary>Grava a indicação de itens da empresa no certame; texto vazio limpa.</summary>
    public static async Task<IResult> HandleMeusItensAsync(
        ComprasMonitorDbContext db, string comprasGovId, MeusItensRequest payload, CancellationToken cancellationToken)
    {
        if (SelecaoItens.Ler(payload.Itens) is not { } numeros)
            return Results.BadRequest(new { error = "Informe os itens como no exemplo: 1-10, 15, 22." });

        var process = await db.Processes.FirstOrDefaultAsync(p => p.ComprasGovId == comprasGovId, cancellationToken);
        if (process is null)
            return Results.NotFound();

        process.MeusItens = SelecaoItens.Escrever(numeros);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { meusItensTexto = process.MeusItens });
    }

    /// <summary>Prefixo do Endpoint em ApiRequests das capturas sem classificador.</summary>
    public const string NaoClassificadoPrefixo = "nao-classificado:";

    private static string CaminhoSemQuery(string url) => url.Split('?', 2)[0];

    private static string ServicoDaRota(string url) =>
        CaminhoSemQuery(url).TrimStart('/').Split('/', 2)[0] is { Length: > 0 } servico ? servico : "desconhecido";

    /// <summary>Resultado da captura cujo processamento lançou exceção (desfeita sozinha).</summary>
    public const string ErroAoProcessar = "ErroAoProcessar";

    private const string SavepointCaptura = "captura";

    public static async Task<IResult> HandleAsync(
        ComprasMonitorDbContext db, Guid companyId, IngestRequest payload, CancellationToken cancellationToken, ILogger? logger = null)
    {
        // Processos exclusivos do PNCP possuem ComprasGovId nulo; nunca vinculá-los a uma captura sem ID.
        if (string.IsNullOrWhiteSpace(payload.ComprasGovId) || !Regex.IsMatch(payload.ComprasGovId, @"\A[0-9]{10,17}\z")
            || payload.Capturas is null || payload.Capturas.Count == 0)
            return Results.BadRequest(new { error = "Informe o identificador Compras.gov da captura." });

        var process = await db.Processes.FirstOrDefaultAsync(p => p.ComprasGovId == payload.ComprasGovId, cancellationToken);
        if (process is null)
            return Results.NotFound(new { error = "Processo não cadastrado nesta empresa. Cadastre o identificador Compras.gov antes de enviar capturas." });

        // Capturas com corpo inválido (ex.: resposta 206 parcial de um endpoint fora do
        // escopo hoje mapeado) são reportadas individualmente, não derrubam o lote inteiro —
        // um único endpoint desconhecido/parcial capturado junto não pode bloquear as demais
        // capturas boas do mesmo lote (ver histórico: isso já impediu responsavel-operacao-
        // -compra de ser processada por causa de outra captura no mesmo envio).
        var capturas = new List<IngestCaptura>();
        var resultadosInvalidos = new List<IngestResultado>();
        foreach (var captura in payload.Capturas)
        {
            if (captura is null || string.IsNullOrWhiteSpace(captura.Url)
                || !Uri.TryCreate(new Uri("https://cnetmobile.estaleiro.serpro.gov.br"), captura.Url, out var uri)
                || uri.Scheme != "https" || uri.Host != "cnetmobile.estaleiro.serpro.gov.br")
                return Results.BadRequest(new { error = "Origem da captura inválida." });
            var idMatch = Regex.Match(uri.AbsolutePath, @"/(?:compras|chat)/(?<id>[0-9]+)(?:/|$)");
            if (!idMatch.Success || idMatch.Groups["id"].Value != payload.ComprasGovId)
                return Results.BadRequest(new { error = "A captura pertence a outro processo." });

            // Mantém apenas a paginação do chat; nunca devolve ou registra tokens captcha.
            var query = QueryHelpers.ParseQuery(uri.Query);
            var pageNumber = query.TryGetValue("page", out var pageValue) && int.TryParse(pageValue, out var parsed) ? Math.Max(0, parsed) : 0;
            var normalizedUrl = uri.AbsolutePath + (uri.AbsolutePath.Contains("/chat/") ? $"?page={pageNumber}" : "");

            if (captura.HttpStatus is >= 200 and < 300 && captura.HttpStatus != 204)
            {
                try { using var json = JsonDocument.Parse(captura.Body); }
                catch (Exception ex) when (ex is JsonException or ArgumentNullException)
                {
                    resultadosInvalidos.Add(new IngestResultado(normalizedUrl, "CorpoInvalido", false, null));
                    continue;
                }
            }
            capturas.Add(captura with { Url = normalizedUrl });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({process.Id.ToString()}, 0))", cancellationToken);

        var resultados = new List<IngestResultado>();

        foreach (var captura in capturas.OrderBy(c => ComprasGovIngestion.ClassifyUrl(c.Url)?.Kind == "PropostasParticipante" ? 1 : 0))
        {
            // Falha isolada por captura: tudo o que veio antes já está gravado na transação
            // (SaveChanges), e o savepoint desfaz só esta captura se ela falhar. Sem isso, um
            // erro numa captura (ex.: informativo repetido, 23/12/2026) desfazia o lote inteiro
            // com HTTP 500 e a extensão reenviava para sempre o mesmo lote.
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CreateSavepointAsync(SavepointCaptura, cancellationToken);
            try
            {
                if (captura.HttpStatus < 200 || captura.HttpStatus >= 300 || captura.HttpStatus == 204)
                {
                    resultados.Add(new IngestResultado(captura.Url, "SemDados", false, null));
                    continue;
                }
                var classified = ComprasGovIngestion.ClassifyUrl(captura.Url);
                if (classified is null)
                {
                    // Registra só o caminho (a query, onde fica o token captcha, é descartada) e o
                    // corpo: quando o portal muda uma rota, a captura deixa de sumir sem rastro e
                    // a rota nova aparece em ApiRequests (incidente de dez/2026, ver
                    // docs/ingest-chat-api-v2.md). O prefixo não casa com nenhum filtro da cobertura.
                    await ComprasGovIngestion.RecordApiRequestAsync(
                        db, process.Id, ServicoDaRota(captura.Url), $"{NaoClassificadoPrefixo}{CaminhoSemQuery(captura.Url)}",
                        ApiRequestSource.Extensao, captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                    resultados.Add(new IngestResultado(captura.Url, "Desconhecido", false, null));
                    continue;
                }

                var (kind, match) = classified.Value;
                int? novos = null;

                switch (kind)
                {
                    case "Itens":
                        using (var compraDoc = JsonDocument.Parse(captura.Body))
                        {
                            var root = compraDoc.RootElement;
                            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("numeroUasg", out _))
                            {
                                if (root.TryGetProperty("nomeUasg", out var nome)) process.OrgaoNome = nome.GetString();
                                if (root.TryGetProperty("objeto", out var objeto)) process.Object = objeto.GetString();
                                if (root.TryGetProperty("modoDisputa", out var modo)) process.ModoDisputa = modo.GetString();
                                if (root.TryGetProperty("criterioJulgamento", out var criterio)) process.CriterioJulgamento = criterio.GetString();
                                kind = "Compra";
                                await ComprasGovIngestion.RecordApiRequestAsync(
                                    db, process.Id, "comprasnet-fase-externa", "compra", ApiRequestSource.Extensao,
                                    captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                                break;
                            }
                        }
                        await ComprasGovIngestion.RecordApiRequestAsync(
                            db, process.Id, "comprasnet-fase-externa", "itens", ApiRequestSource.Extensao,
                            captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                        var itens = await ComprasGovIngestion.IngestItensAsync(db, process.Id, captura.Body, cancellationToken);
                        novos = itens.Count(r => r.IsNew);
                        var idsAlterados = itens.Where(r => r.WasChanged).Select(r => r.ItemId).ToList();
                        if (idsAlterados.Count > 0)
                        {
                            var itensAlterados = await db.ProcessItems.Where(i => idsAlterados.Contains(i.Id)).ToListAsync(cancellationToken);
                            await ComprasMonitor.Collector.Alerting.AlertEngine.EvaluateItensAlteradosAsync(db, companyId, process.Id, itensAlterados, cancellationToken);
                        }
                        break;

                    case "Detalhamento":
                    {
                        var numero = int.Parse(match.Groups["numero"].Value);
                        await ComprasGovIngestion.RecordApiRequestAsync(
                            db, process.Id, "comprasnet-fase-externa", $"itens/{numero}/detalhamento", ApiRequestSource.Extensao,
                            captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                        await ComprasGovIngestion.IngestDetalhamentoAsync(db, process.Id, numero, captura.Body, cancellationToken);
                        break;
                    }

                    case "Propostas":
                    {
                        var numero = int.Parse(match.Groups["numero"].Value);
                        await ComprasGovIngestion.RecordApiRequestAsync(
                            db, process.Id, "comprasnet-fase-externa", $"itens/{numero}/propostas", ApiRequestSource.Extensao,
                            captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                        await ComprasGovIngestion.IngestItensAsync(db, process.Id, captura.Body, cancellationToken);
                        var propostas = await ComprasGovIngestion.IngestPropostasAsync(db, process.Id, numero, captura.Body, cancellationToken);
                        novos = propostas.NewCount;
                        break;
                    }

                    case "PropostasFornecedor":
                        // Nome próprio: não conta como a página pública do item capturada, que traz todos os licitantes.
                        await ComprasGovIngestion.RecordApiRequestAsync(db, process.Id, "comprasnet-fase-externa",
                            "fornecedor/propostas", ApiRequestSource.Extensao, captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                        novos = await ComprasGovIngestion.IngestPropostasFornecedorAsync(db, process.Id, captura.Body, cancellationToken);
                        break;

                    case "PropostasParticipante":
                        novos = await ComprasGovIngestion.IngestPropostasParticipanteAsync(db, process.Id,
                            int.Parse(match.Groups["numero"].Value), match.Groups["participante"].Value, captura.Body, cancellationToken);
                        await ComprasGovIngestion.RecordApiRequestAsync(db, process.Id, "comprasnet-fase-externa",
                            "itens-grupo/propostas-participante", ApiRequestSource.Extensao, captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                        break;

                    case "ChatPage":
                    case "ChatItem":
                    {
                        var page = QueryHelpers.ParseQuery(new Uri(new Uri("https://cnetmobile.estaleiro.serpro.gov.br"), captura.Url).Query).TryGetValue("page", out var pageValues)
                            && int.TryParse(pageValues, out var parsedPage)
                            ? parsedPage
                            : 0;
                        var (newCount, _, _, estruturaReconhecida) = await ComprasGovIngestion.IngestChatPageAsync(db, companyId, process.Id, captura.Body, cancellationToken);
                        // O corpo bruto é guardado mesmo fora do formato conhecido, para reprocessar
                        // depois de ajustar o parser — mas com outro nome de endpoint, para a
                        // cobertura (prefixo "chat?page=") não dar o chat como capturado. O chat de
                        // um item também não conta como o chat do certame capturado.
                        var endpoint = !estruturaReconhecida ? $"chat-estrutura-desconhecida?page={page}"
                            : kind == "ChatItem" ? $"chat-item/{match.Groups["item"].Value}?page={page}"
                            : $"chat?page={page}";
                        await ComprasGovIngestion.RecordApiRequestAsync(
                            db, process.Id, "comprasnet-mensagem", endpoint, ApiRequestSource.Extensao,
                            captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                        if (!estruturaReconhecida)
                        {
                            resultados.Add(new IngestResultado(captura.Url, "ChatEstruturaDesconhecida", false, null));
                            continue;
                        }
                        novos = newCount;
                        if (newCount > 0) process.LastMessageAt = DateTimeOffset.UtcNow;
                        break;
                    }

                    case "Anexos":
                    case "Diligencias":
                    {
                        var numero = int.Parse(match.Groups["numero"].Value);
                        var fornecedor = match.Groups["participante"].Value;
                        novos = kind == "Anexos"
                            ? await ComprasGovIngestion.IngestAnexosAsync(db, process.Id, numero, fornecedor, captura.Body, cancellationToken)
                            : await ComprasGovIngestion.IngestDiligenciasAsync(db, process.Id, numero, fornecedor, captura.Body, cancellationToken);
                        // Formato novo do portal: guarda o bruto como rota sem classificador, para reprocessar.
                        await ComprasGovIngestion.RecordApiRequestAsync(
                            db, process.Id, "comprasnet-fase-externa",
                            novos is null ? $"{NaoClassificadoPrefixo}{CaminhoSemQuery(captura.Url)}" : $"itens/{numero}/{kind.ToLowerInvariant()}",
                            ApiRequestSource.Extensao, captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                        if (novos is null)
                        {
                            resultados.Add(new IngestResultado(captura.Url, "Desconhecido", false, null));
                            continue;
                        }
                        break;
                    }

                    case "Informativos":
                        await ComprasGovIngestion.RecordApiRequestAsync(
                            db, process.Id, "comprasnet-fase-externa",
                            match.Groups["subtipo"] is { Success: true } subtipo ? $"quadro-informativo/{subtipo.Value}" : "informativos",
                            ApiRequestSource.Extensao, captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                        novos = await ComprasGovIngestion.IngestInformativosAsync(db, companyId, process.Id, captura.Body, cancellationToken);
                        break;

                    case "ResponsavelOperacao":
                        await ComprasGovIngestion.RecordApiRequestAsync(
                            db, process.Id, "comprasnet-fase-externa", "responsavel-operacao-compra", ApiRequestSource.Extensao,
                            captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                        await ComprasGovIngestion.IngestResponsavelOperacaoAsync(db, process.Id, captura.Body, cancellationToken);
                        break;
                }

                resultados.Add(new IngestResultado(captura.Url, kind, true, novos));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await transaction.RollbackToSavepointAsync(SavepointCaptura, cancellationToken);
                // O rastreador pode guardar entidades que a captura gravou e o savepoint desfez;
                // o que é anterior a ela já foi gravado, então limpar não perde nada.
                var processId = process.Id;
                db.ChangeTracker.Clear();
                process = await db.Processes.FirstAsync(p => p.Id == processId, cancellationToken);
                logger?.LogError(ex, "Falha ao processar a captura {Url} do processo {ProcessId}; o resto do lote segue.",
                    captura.Url, processId);
                resultados.Add(new IngestResultado(captura.Url, ErroAoProcessar, false, null));
            }
        }

        resultados.AddRange(resultadosInvalidos);

        if (resultados.Any(r => r.Processado))
        {
            int Novos(params string[] tipos) => resultados.Where(r => r.Processado && tipos.Contains(r.ClassificadoComo)).Sum(r => r.Novos ?? 0);
            db.SyncRuns.Add(new SyncRun
            {
                Id = Guid.NewGuid(),
                ProcessId = process.Id,
                StartedAt = DateTimeOffset.UtcNow,
                FinishedAt = DateTimeOffset.UtcNow,
                Status = SyncRunStatus.Succeeded,
                Origem = SyncRunOrigens.Extensao,
                EndpointsCalled = resultados.Count(r => r.Processado),
                ItemsFound = Novos("Itens"),
                ProposalsFound = Novos("Propostas", "PropostasParticipante", "PropostasFornecedor"),
                MessagesNew = Novos("ChatPage", "ChatItem"),
                InformativosNew = Novos("Informativos"),
            });
            process.LastSyncAt = DateTimeOffset.UtcNow;
            await ProcessSourceUpsert.EnsureAsync(
                db, process.Id, companyId, PortalIds.ComprasGov, ConnectorIds.ComprasGovBrowser,
                payload.ComprasGovId, ConnectorCatalog.GetForPortal(PortalIds.ComprasGov).GetProcessUrl(payload.ComprasGovId),
                process.LastSyncAt, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Results.Ok(new IngestResponse(process.Id, resultados));
    }
}
