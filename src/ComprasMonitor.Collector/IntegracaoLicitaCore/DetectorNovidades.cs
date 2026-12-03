using System.Globalization;
using System.Text.Json.Nodes;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

/// <summary>
/// Detecta, por diferença, o que mudou no processo desde o último ciclo e enfileira como
/// <see cref="NovidadeLicitaCore"/>: um só lugar lê informativos, documentos, alertas, agenda, análise técnica,
/// itens oficiais e as datas do processo (os leitores dos portais não mudam). Cada fonte entra com uma
/// <c>ChaveOrigem</c> determinística, e a unicidade (acompanhamento, tipo, chave) impede duplicata; conteúdo que
/// muda na mesma fonte (resposta de esclarecimento, resultado de item) vira revisão nova do mesmo evento.
/// O texto das novidades vai só para o banco e o corpo HTTP, nunca para log.
/// </summary>
public sealed class DetectorNovidades(AcompanhamentoOptions options, ILogger logger)
{
    private static readonly string[] EventosAlerta = ["convocacao_dirigida", "mencao_empresa", "palavra_chave_processo"];

    private static readonly Dictionary<string, string> RotuloCampo = new()
    {
        ["publicacao"] = "publicação",
        ["inicio_propostas"] = "início das propostas",
        ["fim_propostas"] = "fim das propostas",
        ["sessao"] = "sessão",
    };

    /// <summary>Quantas novidades foram criadas ou revisadas.</summary>
    public async Task<int> DetectarAsync(ComprasMonitorDbContext db, AcompanhamentoLicitaCore a, DateTimeOffset agora, CancellationToken ct)
    {
        var contexto = await MontagemCertame.CarregarContextoAsync(db, a.ProcessId, a.OpportunityId, ct);
        if (contexto is null)
            return 0;
        var p = contexto.Processo;
        var oficiais = await db.ItensOficiais.AsNoTracking().Where(i => i.ProcessId == p.Id).ToListAsync(ct);
        var analise = await db.ProcessAnalyses.AsNoTracking().FirstOrDefaultAsync(x => x.ProcessId == p.Id, ct);
        var capacidades = CapacidadesAcompanhamento.Para(p, contexto.Fontes, oficiais.Count > 0, analise is { Status: AnaliseStatus.Analisado });
        var envelope = new EnvelopeNovidade(a.CompanyId, p.Id, a.LocalTenantId, capacidades, p.LastSyncAt ?? agora, "ativo");

        var existentes = await db.NovidadesLicitaCore.Where(x => x.AcompanhamentoId == a.Id).ToListAsync(ct);
        var primeiraExecucao = existentes.Count == 0;
        var datasAntes = a.DatasEnviadasJson;
        var criadas = 0;

        // Já existia antes de o acompanhamento começar (ou é a carga inicial da migração): entra lida, sem notificar.
        bool Importada(DateTimeOffset coletadoEm) =>
            coletadoEm <= a.CriadoEm || (a.Origem == OrigemAcompanhamento.Migracao && primeiraExecucao);

        void Registrar(string tipo, string chave, string hash, bool importada, DateTimeOffset? ocorrida,
            string titulo, string? resumo, string? texto, string? url, JsonObject dados)
        {
            var eventoId = PayloadNovidade.EventoId(a.ProcessId, tipo, chave);
            var existente = existentes.FirstOrDefault(x => x.Tipo == tipo && x.ChaveOrigem == chave);
            if (existente is not null && existente.HashConteudo == hash)
                return;
            var revisao = existente is null ? 1 : existente.Revisao + 1;
            var corpo = PayloadNovidade.Montar(envelope, eventoId, revisao, tipo, existente is null && importada, ocorrida, titulo, resumo, texto, url, dados);
            if (existente is null)
            {
                var nova = new NovidadeLicitaCore
                {
                    Id = Guid.NewGuid(), CompanyId = a.CompanyId, AcompanhamentoId = a.Id, Tipo = tipo, ChaveOrigem = chave,
                    EventoId = eventoId, Revisao = 1, HashConteudo = hash, PayloadJson = corpo, Importada = importada,
                    OcorridaEm = ocorrida, Situacao = SituacaoNovidade.Pendente, CriadaEm = agora,
                };
                db.NovidadesLicitaCore.Add(nova);
                existentes.Add(nova);
            }
            else
            {
                existente.Revisao = revisao;
                existente.HashConteudo = hash;
                existente.PayloadJson = corpo;
                existente.Importada = false;
                existente.OcorridaEm = ocorrida ?? existente.OcorridaEm;
                existente.Situacao = SituacaoNovidade.Pendente;
                existente.Tentativas = 0;
                existente.ProximaTentativaEm = null;
                existente.PrimeiraFalhaTransitoriaEm = null;
                existente.Erro = null;
            }
            criadas++;
        }

        // Quadro informativo: "E" é esclarecimento (a resposta pode chegar depois: revisão nova); o resto é aviso.
        // Impugnação NÃO é mapeada: o código do portal não foi confirmado (regra "sem capacidade fake").
        var informativos = await db.Informativos.AsNoTracking().Where(i => i.ProcessId == p.Id).OrderBy(i => i.DataHoraInclusao).ToListAsync(ct);
        foreach (var i in informativos)
        {
            var esclarecimento = i.Tipo == ConnectorProcessSyncService.TipoEsclarecimento;
            var dados = esclarecimento
                ? new JsonObject { ["respondido"] = !string.IsNullOrWhiteSpace(i.Resposta) }
                : new JsonObject { ["codigo_portal"] = PayloadCertame.Cortar(i.Tipo, 20) };
            var texto = esclarecimento
                ? $"Pergunta: {i.Mensagem}\nResposta: {(string.IsNullOrWhiteSpace(i.Resposta) ? "(ainda sem resposta)" : i.Resposta)}"
                : i.Mensagem;
            Registrar(esclarecimento ? "esclarecimento" : "aviso", $"informativo:{i.Id}",
                PayloadCertame.Sha256Hex(i.Mensagem + "\n" + i.Resposta), Importada(i.CollectedAt),
                // Horário de parede de Brasília gravado como UTC (convenção do quadro informativo): converte de volta.
                DatasCertame.DeBrasilia(i.DataHoraInclusao),
                esclarecimento ? "Esclarecimento publicado" : "Aviso publicado", Resumir(i.Mensagem, 300), texto, null, dados);
        }

        var documentos = await db.ProcessDocuments.AsNoTracking().Where(d => d.ProcessId == p.Id).OrderBy(d => d.FirstSeenAt).ToListAsync(ct);
        foreach (var d in documentos)
        {
            var url = PayloadCertame.UrlHttp(d.Url, 2000);
            if (url is null)
                continue;
            Registrar("documento", $"documento:{d.Id}", PayloadCertame.Sha256Hex(d.Nome + "|" + d.Url), Importada(d.FirstSeenAt), d.FirstSeenAt,
                "Documento publicado: " + d.Nome, d.Info, null, url,
                new JsonObject { ["nome"] = PayloadCertame.Cortar(d.Nome, 255) ?? "Documento", ["url"] = url, ["publicado_em"] = null });
        }

        // Convocação, menção e palavra-chave vêm das linhas de Alert (o AlertEngine já classifica e deduplica);
        // mensagem comum do chat não gera novidade. Regra desligada na empresa = sem novidade (decisão K7).
        var alertas = await db.Alerts.AsNoTracking().Where(x => x.ProcessId == p.Id && EventosAlerta.Contains(x.Evento)).OrderBy(x => x.CreatedAt).ToListAsync(ct);
        var idsItem = alertas.Where(x => x.ProcessItemId != null).Select(x => x.ProcessItemId!.Value).Distinct().ToList();
        var identificadores = idsItem.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.ProcessItems.AsNoTracking().Where(x => idsItem.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Identificador, ct);
        foreach (var alerta in alertas)
        {
            var tipo = alerta.Evento switch { "convocacao_dirigida" => "convocacao", "mencao_empresa" => "mencao_empresa", _ => "palavra_chave" };
            string? item = alerta.ProcessItemId is { } itemId && identificadores.TryGetValue(itemId, out var ident) ? PayloadCertame.Cortar(ident, 30) : null;
            Registrar(tipo, $"alerta:{alerta.Id}", PayloadCertame.Sha256Hex(alerta.Corpo), Importada(alerta.CreatedAt), alerta.CreatedAt,
                alerta.Titulo, Resumir(alerta.Corpo, 300), alerta.Corpo, null,
                new JsonObject { ["item"] = item, ["palavra"] = null });
        }

        // Datas: compara com a última data enviada por campo. Texto que não interpreta fica de fora (nada inventado).
        var enviadas = LerDatasEnviadas(a.DatasEnviadasJson);
        var atuais = DatasCertame.Atuais(p, contexto.Oportunidade);
        foreach (var campo in RotuloCampo.Keys)
        {
            var atual = atuais[campo];
            if (atual is null)
                continue;
            var novo = atual.Value;
            var novoIso = DatasCertame.Iso(novo)!;
            enviadas.TryGetValue(campo, out var anterior);
            if (anterior == novoIso)
                continue;
            // Um evento por campo, com revisão a cada mudança: A→B→A reenvia (o hash é o último valor enviado) e a
            // linha do tempo do LicitaCore não perde a volta ao valor antigo.
            Registrar("mudanca_data", $"data:{campo}", novoIso, false, agora,
                $"Data alterada: {RotuloCampo[campo]}",
                anterior is null ? $"{RotuloCampo[campo]}: {DatasCertame.Brasil(novo)}" : $"{RotuloCampo[campo]}: {Brasil(anterior)} → {DatasCertame.Brasil(novo)}",
                null, null,
                new JsonObject { ["campo"] = campo, ["anterior"] = anterior, ["novo"] = novoIso, ["fonte"] = "portal" });
            enviadas[campo] = novoIso;
        }

        // Reabertura de sessão anunciada no chat (agenda criada depois do início do acompanhamento).
        var reaberturas = await db.AgendaEventos.AsNoTracking()
            .Where(x => x.ProcessId == p.Id && x.Tipo == AgendaEventoTipos.SessionReopening && x.Status == AgendaEventoStatus.Agendado && x.CreatedAt > a.CriadoEm)
            .OrderBy(x => x.CreatedAt).ToListAsync(ct);
        foreach (var r in reaberturas)
        {
            var novoIso = DatasCertame.Iso(r.DataHoraEvento)!;
            enviadas.TryGetValue("sessao", out var anterior);
            Registrar("mudanca_data", $"agenda:{r.Id}", novoIso, false, r.CreatedAt,
                "Data alterada: sessão (reabertura anunciada no chat)", $"sessão: {DatasCertame.Brasil(r.DataHoraEvento)}", null, null,
                new JsonObject { ["campo"] = "sessao", ["anterior"] = anterior, ["novo"] = novoIso, ["fonte"] = "chat_reabertura" });
            enviadas["sessao"] = novoIso;
        }
        a.DatasEnviadasJson = SerializarDatas(enviadas);

        if (analise is { Status: AnaliseStatus.Analisado, VersaoAnalise: { } versao })
        {
            var pasta = string.IsNullOrWhiteSpace(analise.DriveAnaliseFolderId)
                ? null
                : "https://drive.google.com/drive/folders/" + Uri.EscapeDataString(analise.DriveAnaliseFolderId);
            Registrar("analise_tecnica", $"cowork:{versao}", PayloadCertame.Sha256Hex($"cowork:{versao}"),
                (analise.AnaliseAtualizadaEm ?? agora) <= a.CriadoEm, analise.AnaliseAtualizadaEm ?? agora,
                "Análise técnica concluída", $"Versão {versao} da análise técnica.", null, pasta,
                new JsonObject { ["versao"] = versao, ["pasta_url"] = pasta });
        }

        // Encerramento do certame no portal: só novidade; não encerra o acompanhamento nem a Oportunidade (O9).
        if (EncerramentoCertame.Avaliar(oficiais) is { } encerramento)
        {
            var itens = new JsonArray();
            foreach (var item in encerramento.Itens)
                itens.Add(new JsonObject
                {
                    ["numero"] = PayloadCertame.Cortar(item.Numero, 30),
                    ["fornecedor"] = PayloadCertame.Cortar(item.Fornecedor, 500),
                    ["valor_unitario"] = PayloadCertame.Dinheiro(item.ValorUnitario),
                    ["valor_total"] = PayloadCertame.Dinheiro(item.ValorTotal),
                    ["situacao"] = PayloadCertame.Cortar(item.Situacao, 100),
                });
            Registrar("certame_encerrado", "certame_encerrado", encerramento.Hash,
                encerramento.EncerradoEm is { } fim && fim <= a.CriadoEm, encerramento.EncerradoEm ?? agora,
                "Certame encerrado", $"{encerramento.Itens.Count} item(ns) com resultado publicado no portal.", null, null,
                new JsonObject { ["situacao"] = encerramento.Situacao, ["encerrado_em"] = DatasCertame.Iso(encerramento.EncerradoEm), ["itens"] = itens });
        }

        // Teto (O4): dias depois do encerramento do certame (ou da sessão, ou do fim das propostas).
        var baseTeto = a.CertameEncerradoEm ?? atuais["sessao"] ?? atuais["fim_propostas"] ?? a.CriadoEm;
        if (agora > baseTeto.AddDays(options.DiasAposEncerramento))
            Registrar("acompanhamento_encerrado", "encerrado:prazo", "prazo", false, agora,
                "Acompanhamento do portal encerrado por prazo",
                $"Passaram {options.DiasAposEncerramento} dias do encerramento do certame; o acompanhamento automático parou. A oportunidade não foi alterada.",
                null, null, new JsonObject { ["motivo"] = "prazo", ["dias"] = options.DiasAposEncerramento });

        // Uma por dia: não aparece na linha do tempo, mas faz o LicitaCore responder 410 quando a Oportunidade foi
        // encerrada ou excluída mesmo sem nenhuma novidade (E13).
        Registrar("estado", $"estado:{DatasCertame.DiaBrasilia(agora)}", DatasCertame.DiaBrasilia(agora), false, agora,
            "Estado do acompanhamento", null, null, null, new JsonObject());

        if (criadas == 0 && a.DatasEnviadasJson == datasAntes)
            return 0;

        a.AtualizadoEm = agora;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Corrida com outro ciclo (unicidade acompanhamento/tipo/chave): solta o que era novo e deixa para o
            // próximo ciclo, que relê o que já foi gravado. As datas voltam ao valor anterior para não "perder" a mudança.
            foreach (var entrada in db.ChangeTracker.Entries<NovidadeLicitaCore>().Where(e => e.State == EntityState.Added).ToList())
                entrada.State = EntityState.Detached;
            a.DatasEnviadasJson = datasAntes;
            logger.LogWarning("Detecção de novidades do acompanhamento {AcompanhamentoId} adiada: {Erro}", a.Id, ex.GetType().Name);
            return 0;
        }
        return criadas;
    }

    private static string? Brasil(string iso) =>
        DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var data) ? DatasCertame.Brasil(data) : iso;

    private static string Resumir(string? texto, int max)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return "";
        var limpo = string.Join(' ', texto.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return limpo.Length <= max ? limpo : limpo[..max];
    }

    private static Dictionary<string, string?> LerDatasEnviadas(string json)
    {
        var resultado = new Dictionary<string, string?>();
        try
        {
            if (JsonNode.Parse(json) is JsonObject obj)
                foreach (var (campo, valor) in obj)
                    resultado[campo] = valor is JsonValue v && v.TryGetValue<string>(out var texto) ? texto : null;
        }
        catch (System.Text.Json.JsonException)
        {
            // JSON ilegível: recomeça sem referência (a primeira diferença gera uma novidade de data, nunca perde).
        }
        return resultado;
    }

    private static string SerializarDatas(Dictionary<string, string?> datas)
    {
        var obj = new JsonObject();
        foreach (var campo in DatasCertame.Campos)
            obj[campo] = datas.TryGetValue(campo, out var valor) ? valor : null;
        return obj.ToJsonString();
    }
}
