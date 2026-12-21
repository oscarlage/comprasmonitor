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
/// falta abrir, em vez do usuário adivinhar (ver popup.js).</summary>
public sealed record CoberturaResponse(
    string ComprasGovId, DateTimeOffset? ChatUltimaCapturaEm, DateTimeOffset? InformativosUltimaCapturaEm, List<ItemPendente> ItensPendentes);

/// <summary>
/// Lógica do POST /api/ingest/comprasgov — alimentado pela extensão de navegador (captura
/// passiva no navegador comum do usuário, ver COMPRASGOV_API_MAPEADA.md ADENDO 3 e
/// browser-extension/). Só grava dado de um certame já cadastrado manualmente pela empresa
/// — um comprasGovId sem Process correspondente retorna 404 para tornar a falha visível.
/// Nunca persiste a URL bruta capturada: o
/// `Endpoint` gravado em ApiRequest é sempre derivado do tipo classificado, nunca o valor
/// literal recebido — blindagem extra contra vazamento do token `captcha`.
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

        var itensPendentes = process.Items
            .Where(i => i.Tipo != "G")
            .Select(i => new
            {
                Item = i,
                FaltaDetalhamento = !endpoints.Any(e => e.Endpoint == $"itens/{i.Numero}/detalhamento"),
                FaltaPropostas = !endpoints.Any(e => e.Endpoint == $"itens/{i.Numero}/propostas"),
            })
            .Where(x => x.FaltaDetalhamento || x.FaltaPropostas)
            .Select(x => new ItemPendente(x.Item.Numero, x.Item.Identificador, x.Item.Descricao, x.FaltaDetalhamento, x.FaltaPropostas))
            .ToList();

        return Results.Ok(new CoberturaResponse(comprasGovId, chatUltimaCapturaEm, informativosUltimaCapturaEm, itensPendentes));
    }

    /// <summary>
    /// Processa o lote de capturas numa transação única, mas com falha isolada por captura:
    /// cada uma roda sob um savepoint próprio. Se o parser de uma captura lançar (JSON fora do
    /// formato, participante divergente da URL...), o savepoint desfaz só as gravações dela — as
    /// funções de ingestão chamam SaveChanges internamente, então sem isso sobrariam itens
    /// parciais — e a captura volta como "ErroProcessamento" enquanto as demais seguem. Antes
    /// do savepoint as alterações pendentes (ex.: Process.LastMessageAt) são gravadas, para que
    /// limpar o change tracker após a falha não descarte o que capturas anteriores fizeram.
    /// </summary>
    public static async Task<IResult> HandleAsync(
        ComprasMonitorDbContext db, Guid companyId, IngestRequest payload, CancellationToken cancellationToken,
        ILogger? logger = null)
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
        var falhas = new List<string>();
        var indice = 0;

        foreach (var captura in capturas.OrderBy(c => ComprasGovIngestion.ClassifyUrl(c.Url)?.Kind == "PropostasParticipante" ? 1 : 0))
        {
            if (captura.HttpStatus < 200 || captura.HttpStatus >= 300 || captura.HttpStatus == 204)
            {
                resultados.Add(new IngestResultado(captura.Url, "SemDados", false, null));
                continue;
            }
            var classified = ComprasGovIngestion.ClassifyUrl(captura.Url);
            if (classified is null)
            {
                resultados.Add(new IngestResultado(captura.Url, "Desconhecido", false, null));
                continue;
            }

            var (kind, match) = classified.Value;
            int? novos = null;

            // Grava o pendente antes do savepoint: após uma falha o change tracker é limpo, e
            // só o que já está no banco (dentro da transação) sobrevive.
            await db.SaveChangesAsync(cancellationToken);
            var savepoint = $"captura_{indice++}";
            await transaction.CreateSavepointAsync(savepoint, cancellationToken);
            try
            {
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

                    case "PropostasParticipante":
                        novos = await ComprasGovIngestion.IngestPropostasParticipanteAsync(db, process.Id,
                            int.Parse(match.Groups["numero"].Value), match.Groups["participante"].Value, captura.Body, cancellationToken);
                        await ComprasGovIngestion.RecordApiRequestAsync(db, process.Id, "comprasnet-fase-externa",
                            "itens-grupo/propostas-participante", ApiRequestSource.Extensao, captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                        break;

                    case "ChatPage":
                    {
                        var page = QueryHelpers.ParseQuery(new Uri(new Uri("https://cnetmobile.estaleiro.serpro.gov.br"), captura.Url).Query).TryGetValue("page", out var pageValues)
                            && int.TryParse(pageValues, out var parsedPage)
                            ? parsedPage
                            : 0;
                        await ComprasGovIngestion.RecordApiRequestAsync(
                            db, process.Id, "comprasnet-mensagem", $"chat?page={page}", ApiRequestSource.Extensao,
                            captura.HttpStatus, captura.Body, null, null, 0, cancellationToken);
                        var (newCount, _, _) = await ComprasGovIngestion.IngestChatPageAsync(db, companyId, process.Id, captura.Body, cancellationToken);
                        novos = newCount;
                        if (newCount > 0) process.LastMessageAt = DateTimeOffset.UtcNow;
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
                await db.SaveChangesAsync(cancellationToken);
                await transaction.ReleaseSavepointAsync(savepoint, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex, "Falha ao processar captura {Tipo} ({Url}) do processo {ProcessId}; demais capturas do lote seguem.",
                    kind, captura.Url, process.Id);
                await transaction.RollbackToSavepointAsync(savepoint, cancellationToken);
                // Entidades parciais da captura (novas ou marcadas como gravadas antes do
                // rollback) não refletem mais o banco: descarta tudo e recarrega o Process.
                db.ChangeTracker.Clear();
                var processId = process.Id;
                process = await db.Processes.FirstAsync(p => p.Id == processId, cancellationToken);
                falhas.Add($"{kind}: {ex.GetType().Name}: {ex.Message}");
                resultados.Add(new IngestResultado(captura.Url, "ErroProcessamento", false, null));
                continue;
            }

            resultados.Add(new IngestResultado(captura.Url, kind, true, novos));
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
                ProposalsFound = Novos("Propostas", "PropostasParticipante"),
                MessagesNew = Novos("ChatPage"),
                InformativosNew = Novos("Informativos"),
                ErrorMessage = falhas.Count > 0 ? Truncar(string.Join(" | ", falhas), 2000) : null,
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

    private static string Truncar(string texto, int max) => texto.Length <= max ? texto : texto[..max];
}
