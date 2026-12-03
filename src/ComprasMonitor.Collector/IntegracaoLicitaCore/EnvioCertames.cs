using System.Net;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

/// <summary>Os dois clientes assinados (um por rota): criação da Oportunidade e novidades.</summary>
public sealed record ClientesLicitaCore(LicitaCoreClient Criacao, LicitaCoreClient Novidades)
{
    public static ClientesLicitaCore Criar(HttpClient http, string url, string token, string segredo) => new(
        new LicitaCoreClient(http, url, token, segredo, LicitaCoreClient.RotaCertames),
        new LicitaCoreClient(http, url, token, segredo, LicitaCoreClient.RotaNovidades));

    public static ClientesLicitaCore? Criar(HttpClient http, ExtracaoOptions o) =>
        o.LicitaCoreConfigurado ? Criar(http, o.LicitaCoreUrl!, o.LicitaCoreToken!, o.LicitaCoreSegredo!) : null;
}

/// <summary>
/// Envio ao LicitaCore da criação da Oportunidade e das novidades, com reserva, retentativa e isolamento de falha.
/// Nada é enviado sem CNPJ (<c>OrgaoCnpj</c>). Falha transitória (rede, 429, 5xx, CREATION_IN_PROGRESS) tenta de novo
/// com espera de min(2^(n-1), 60) minutos, até a janela de dias configurada; passada a janela vira falha
/// definitiva e visível. 409 CNPJ_CONFLICT vira Revisão; 410 encerra o acompanhamento; os outros 4xx são falha
/// definitiva. O log leva só ids, código e status — nunca payload, token ou segredo.
/// </summary>
public sealed class EnvioCertames(AcompanhamentoOptions options, ILogger logger)
{
    public const string TipoDesfeita = "participacao_desfeita";
    public static readonly TimeSpan Reserva = TimeSpan.FromSeconds(60);

    public async Task<int> EnviarCriacoesAsync(ComprasMonitorDbContext db, LicitaCoreClient client, int limite, DateTimeOffset agora, CancellationToken ct)
    {
        var ids = await db.AcompanhamentosLicitaCore.AsNoTracking()
            .Where(a => a.Estado == EstadoAcompanhamento.Ativo && a.OrgaoCnpj != null
                && (a.EnvioCriacao == SituacaoEnvioCriacao.Pendente
                    || (a.EnvioCriacao == SituacaoEnvioCriacao.Falha && a.ProximaTentativaEm != null))
                && (a.ProximaTentativaEm == null || a.ProximaTentativaEm <= agora))
            .OrderBy(a => a.CriadoEm).Take(limite).Select(a => a.Id).ToListAsync(ct);

        var entregues = 0;
        foreach (var id in ids)
        {
            if (ct.IsCancellationRequested)
                break;
            try
            {
                if (await EnviarCriacaoAsync(db, id, client, agora, null, ct))
                    entregues++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Envio da criação do acompanhamento {AcompanhamentoId} falhou fora do tratamento", id);
                db.ChangeTracker.Clear();
            }
        }
        return entregues;
    }

    /// <summary>
    /// Tenta criar a Oportunidade de um acompanhamento. <c>false</c> = não enviou agora (outro envio em andamento,
    /// sem CNPJ, já entregue ou encerrado); <c>true</c> = tentou (o resultado fica gravado no acompanhamento).
    /// <paramref name="limiteTempo"/> é o orçamento da tentativa síncrona do Participar; estourou, vira falha
    /// transitória e o serviço de fundo continua depois (a idempotência do LicitaCore evita duplicar).
    /// </summary>
    public async Task<bool> EnviarCriacaoAsync(
        ComprasMonitorDbContext db, Guid acompanhamentoId, LicitaCoreClient client, DateTimeOffset agora, TimeSpan? limiteTempo, CancellationToken ct)
    {
        // Reserva atômica: zero linhas = outro envio já está com este acompanhamento.
        var reservado = await db.AcompanhamentosLicitaCore
            .Where(a => a.Id == acompanhamentoId && a.Estado == EstadoAcompanhamento.Ativo && a.OrgaoCnpj != null
                && (a.EnvioCriacao == SituacaoEnvioCriacao.Pendente || a.EnvioCriacao == SituacaoEnvioCriacao.Falha)
                && (a.EnviandoAte == null || a.EnviandoAte < agora))
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.EnviandoAte, (DateTimeOffset?)agora.Add(Reserva)), ct);
        if (reservado == 0)
            return false;

        var acomp = await db.AcompanhamentosLicitaCore.FirstAsync(a => a.Id == acompanhamentoId, ct);
        await db.Entry(acomp).ReloadAsync(ct);
        acomp.Tentativas++;
        try
        {
            var dados = await MontagemCertame.CarregarAsync(db, acomp, ct)
                ?? throw new LicitaCoreException("Processo do acompanhamento não encontrado.", transitoria: false);
            var corpo = PayloadCertame.Montar(dados, simulacao: false);
            var chave = PayloadCertame.ChaveIdempotencia(acomp.ProcessId, corpo);

            using var limitado = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (limiteTempo is { } limite)
                limitado.CancelAfter(limite);
            RespostaLicitaCore resposta;
            try
            {
                resposta = await client.EnviarAsync(corpo, chave, DateTimeOffset.UtcNow, limitado.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new LicitaCoreException("LicitaCore não respondeu no tempo limite.", transitoria: true);
            }

            acomp.EnvioCriacao = SituacaoEnvioCriacao.Entregue;
            acomp.RemotoOpportunityId = Longo(resposta.Json?["oportunidade"]?["id"]);
            acomp.RemotoPublicId = Texto(resposta.Json?["oportunidade"]?["public_id"], 26);
            acomp.RemotoUrl = PayloadCertame.UrlHttp(Texto(resposta.Json?["oportunidade"]?["url"], 1000), 1000);
            acomp.Avisos = resposta.Json?["avisos"] is JsonArray avisos
                ? PayloadCertame.Cortar(string.Join(',', avisos.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).Where(s => !string.IsNullOrEmpty(s))), 1000)
                : null;
            acomp.CriadaRemotamenteEm = agora;
            acomp.Erro = null;
            acomp.ProximaTentativaEm = null;
            acomp.PrimeiraFalhaTransitoriaEm = null;
            acomp.DatasEnviadasJson = PayloadCertame.DatasEnviadasJson(dados.Datas);
        }
        catch (LicitaCoreException ex)
        {
            await FalhaCriacaoAsync(db, acomp, ex, agora, ct);
        }
        acomp.EnviandoAte = null;
        acomp.AtualizadoEm = agora;
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task FalhaCriacaoAsync(ComprasMonitorDbContext db, AcompanhamentoLicitaCore a, LicitaCoreException ex, DateTimeOffset agora, CancellationToken ct)
    {
        a.Erro = Limitar(ex.Message, 2000);
        logger.LogWarning("Criação no LicitaCore do acompanhamento {AcompanhamentoId} falhou: {Codigo} (HTTP {Status})",
            a.Id, ex.Codigo ?? "-", (int?)ex.Status);

        if (ex.Status == HttpStatusCode.Gone)
        {
            // A Oportunidade existe lá, mas foi encerrada ou excluída pelo usuário: o acompanhamento para.
            a.EnvioCriacao = SituacaoEnvioCriacao.Entregue;
            await EncerrarAsync(db, a, MotivoDe410(ex.Codigo), agora, ct);
        }
        else if (ex.Codigo == "CNPJ_CONFLICT")
        {
            a.EnvioCriacao = SituacaoEnvioCriacao.Revisao;
            a.ProximaTentativaEm = null;
        }
        else if (ex.Transitoria || ex.Codigo == "CREATION_IN_PROGRESS")
        {
            var (primeira, proxima) = Backoff(a.Tentativas, a.PrimeiraFalhaTransitoriaEm, agora, options.JanelaRetentativaDias);
            a.EnvioCriacao = SituacaoEnvioCriacao.Falha;
            a.PrimeiraFalhaTransitoriaEm = primeira;
            a.ProximaTentativaEm = proxima;
        }
        else
        {
            a.EnvioCriacao = SituacaoEnvioCriacao.Falha;
            a.ProximaTentativaEm = null;
        }
    }

    public async Task<int> EnviarNovidadesAsync(ComprasMonitorDbContext db, LicitaCoreClient client, int limite, DateTimeOffset agora, CancellationToken ct)
    {
        // Só com a criação entregue e o acompanhamento ativo; "participacao_desfeita" é a exceção (o acompanhamento já foi encerrado).
        var fila = await db.NovidadesLicitaCore.Include(n => n.Acompanhamento)
            .Where(n => (n.Situacao == SituacaoNovidade.Pendente
                    || (n.Situacao == SituacaoNovidade.Falha && n.ProximaTentativaEm != null && n.ProximaTentativaEm <= agora))
                && ((n.Acompanhamento!.Estado == EstadoAcompanhamento.Ativo && n.Acompanhamento.EnvioCriacao == SituacaoEnvioCriacao.Entregue)
                    || n.Tipo == TipoDesfeita))
            .OrderBy(n => n.OcorridaEm).ThenBy(n => n.CriadaEm)
            .Take(limite).ToListAsync(ct);

        var enviadas = 0;
        foreach (var n in fila)
        {
            if (ct.IsCancellationRequested)
                break;
            // Um 410 anterior pode ter descartado esta novidade durante o laço.
            if (n.Situacao is SituacaoNovidade.Descartada or SituacaoNovidade.Entregue)
                continue;
            var a = n.Acompanhamento!;
            // O acompanhamento foi encerrado (410, prazo) por uma novidade anterior deste mesmo laço: o resto não é enviado.
            if (a.Estado == EstadoAcompanhamento.Encerrado && n.Tipo != TipoDesfeita)
            {
                n.Situacao = SituacaoNovidade.Descartada;
                continue;
            }
            n.Tentativas++;
            try
            {
                var resposta = await client.EnviarAsync(n.PayloadJson, PayloadNovidade.ChaveIdempotencia(n.EventoId, n.Revisao, n.PayloadJson), DateTimeOffset.UtcNow, ct);
                n.Situacao = SituacaoNovidade.Entregue;
                n.EntregueEm = agora;
                n.Erro = null;
                n.ProximaTentativaEm = null;
                n.PrimeiraFalhaTransitoriaEm = null;
                n.RemotoEventoId = Longo(resposta.Json?["evento"]?["id"]);
                await AplicarEfeitoAsync(db, n, a, agora, ct);
                enviadas++;
            }
            catch (LicitaCoreException ex)
            {
                await FalhaNovidadeAsync(db, n, a, ex, agora, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Erro inesperado numa novidade não pode parar as demais: fica como falha visível, sem texto no log.
                logger.LogError(ex, "Novidade {NovidadeId} do acompanhamento {AcompanhamentoId} falhou fora do tratamento", n.Id, a.Id);
                n.Situacao = SituacaoNovidade.Falha;
                n.Erro = "Erro inesperado ao enviar.";
                n.ProximaTentativaEm = null;
            }
            await db.SaveChangesAsync(ct);
        }
        await db.SaveChangesAsync(ct);
        return enviadas;
    }

    private async Task AplicarEfeitoAsync(ComprasMonitorDbContext db, NovidadeLicitaCore n, AcompanhamentoLicitaCore a, DateTimeOffset agora, CancellationToken ct)
    {
        switch (n.Tipo)
        {
            // O encerramento do certame só registra a data-base do teto: o acompanhamento continua (O9).
            case "certame_encerrado":
                a.CertameEncerradoEm ??= n.OcorridaEm ?? agora;
                break;
            case "estado":
                a.UltimoEstadoEnviadoEm = agora;
                break;
            case "acompanhamento_encerrado":
                await EncerrarAsync(db, a, "prazo", agora, ct);
                break;
        }
        a.AtualizadoEm = agora;
    }

    private async Task FalhaNovidadeAsync(ComprasMonitorDbContext db, NovidadeLicitaCore n, AcompanhamentoLicitaCore a, LicitaCoreException ex, DateTimeOffset agora, CancellationToken ct)
    {
        n.Erro = Limitar(ex.Message, 2000);
        logger.LogWarning("Novidade {NovidadeId} ({Tipo}) do acompanhamento {AcompanhamentoId} falhou: {Codigo} (HTTP {Status})",
            n.Id, n.Tipo, a.Id, ex.Codigo ?? "-", (int?)ex.Status);

        if (ex.Status == HttpStatusCode.Gone)
        {
            n.Situacao = SituacaoNovidade.Descartada;
            n.ProximaTentativaEm = null;
            if (n.Tipo != TipoDesfeita)
                await EncerrarAsync(db, a, MotivoDe410(ex.Codigo), agora, ct);
        }
        else if (ex.Status == HttpStatusCode.NotFound && ex.Codigo == "LINK_NOT_FOUND")
        {
            // Desfeita antes de o LicitaCore criar a Oportunidade: nada a avisar. Qualquer outra novidade sem vínculo é falha.
            n.Situacao = n.Tipo == TipoDesfeita ? SituacaoNovidade.Descartada : SituacaoNovidade.Falha;
            n.ProximaTentativaEm = null;
        }
        else if (ex.Transitoria)
        {
            var (primeira, proxima) = Backoff(n.Tentativas, n.PrimeiraFalhaTransitoriaEm, agora, options.JanelaRetentativaDias);
            n.Situacao = SituacaoNovidade.Falha;
            n.PrimeiraFalhaTransitoriaEm = primeira;
            n.ProximaTentativaEm = proxima;
        }
        else
        {
            n.Situacao = SituacaoNovidade.Falha;
            n.ProximaTentativaEm = null;
        }
    }

    /// <summary>
    /// Encerra o acompanhamento (410 do LicitaCore, teto de dias ou Desfazer): as leituras automáticas do processo param
    /// e as novidades ainda pendentes são descartadas. A Oportunidade no LicitaCore não é tocada.
    /// </summary>
    public static async Task EncerrarAsync(ComprasMonitorDbContext db, AcompanhamentoLicitaCore a, string motivo, DateTimeOffset agora, CancellationToken ct)
    {
        a.Estado = EstadoAcompanhamento.Encerrado;
        a.MotivoEncerramento = motivo;
        a.EncerradoEm = agora;
        a.AtualizadoEm = agora;
        var processo = await db.Processes.FirstOrDefaultAsync(p => p.Id == a.ProcessId, ct);
        if (processo is not null)
        {
            processo.MonitoringEnabled = false;
            processo.MonitoringStatus = MonitoringStatus.Encerrado;
        }
        var acompanhamentoId = a.Id;
        await db.NovidadesLicitaCore
            .Where(n => n.AcompanhamentoId == acompanhamentoId && n.Tipo != TipoDesfeita
                && (n.Situacao == SituacaoNovidade.Pendente || n.Situacao == SituacaoNovidade.Falha))
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.Situacao, SituacaoNovidade.Descartada), ct);
    }

    private static string MotivoDe410(string? codigo) =>
        codigo == "OPPORTUNITY_DELETED" ? "oportunidade_excluida" : "oportunidade_encerrada";

    /// <summary>Espera de min(2^(n-1), 60) minutos; passada a janela de dias a falha vira definitiva (sem próxima tentativa).</summary>
    public static (DateTimeOffset? Primeira, DateTimeOffset? Proxima) Backoff(int tentativas, DateTimeOffset? primeira, DateTimeOffset agora, int janelaDias)
    {
        primeira ??= agora;
        if (agora - primeira.Value > TimeSpan.FromDays(janelaDias))
            return (primeira, null);
        var minutos = Math.Min(Math.Pow(2, Math.Max(0, tentativas - 1)), 60);
        return (primeira, agora.AddMinutes(minutos));
    }

    private static long? Longo(JsonNode? no) => no is JsonValue v && v.TryGetValue<long>(out var l) ? l : null;

    private static string? Texto(JsonNode? no, int max) =>
        no is JsonValue v && v.TryGetValue<string>(out var s) ? PayloadCertame.Cortar(s, max) : null;

    private static string Limitar(string s, int max) => s.Length <= max ? s : s[..max];
}
