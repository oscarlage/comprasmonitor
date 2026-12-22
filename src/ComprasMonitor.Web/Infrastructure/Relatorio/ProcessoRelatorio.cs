using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure.Relatorio;

/// <summary>
/// Relatório consolidado de um processo — alimenta a página /Processos/Relatorio e a planilha
/// Excel (<see cref="ProcessoRelatorioExcel"/>). Mantém as duas fontes de resultado SEPARADAS,
/// como no resto do sistema: o que a extensão capturou no portal (itens/propostas de todos os
/// licitantes) e o resultado oficial da API de dados abertos (<see cref="ItemOficial"/>) — a
/// numeração das duas não tem correspondência confirmada (ver nota de ItemOficial).
///
/// Recursos/contrarrazões e termos de julgamento/homologação ainda não são mapeados como dado
/// estruturado (COMPRASGOV_API_MAPEADA.md, seção 4.7): a seção de recursos lista só mensagens
/// e avisos que MENCIONAM recurso, sinalizada como tal na apresentação.
/// </summary>
public sealed record ProcessoRelatorio(
    Process Processo,
    string? ModalidadeNome,
    DateTimeOffset GeradoEm,
    ResumoValores Valores,
    IReadOnlyList<ItemRelatorio> Itens,
    IReadOnlyList<LicitanteRelatorio> Licitantes,
    IReadOnlyList<ItemOficial> ResultadoOficial,
    IReadOnlyList<DesclassificacaoRelatorio> Desclassificacoes,
    IReadOnlyList<HabilitacaoRelatorio> Habilitacao,
    IReadOnlyList<EventoRelatorio> MencoesRecurso,
    IReadOnlyList<Informativo> Informativos,
    IReadOnlyList<EventoRelatorio> LinhaDoTempo,
    OrigemDados Origem)
{
    /// <summary>Preenchido quando o relatório foi restrito aos itens favoritos.</summary>
    public ItensFavoritos? Favoritos { get; init; }

    /// <summary>Favoritos sem par na lista oficial (<see cref="ItensFavoritos.SemCorrespondenciaOficial"/>).</summary>
    public int FavoritosSemOficial { get; init; }
}

/// <summary>Estimado/final pela extensão e estimado/homologado pela API oficial, lado a lado.</summary>
public sealed record ResumoValores(
    decimal? EstimadoPortal, decimal? FinalVencedoresPortal,
    decimal? EstimadoOficial, decimal? HomologadoOficial,
    int ItensPortal, int ItensHomologadosPortal, int ItensOficiais, int ItensComResultadoOficial,
    int Licitantes, int Propostas, int Desclassificacoes)
{
    public static decimal? Economia(decimal? estimado, decimal? final) =>
        estimado is > 0 && final is not null ? (estimado - final) / estimado : null;
}

public sealed record ItemRelatorio(ProcessItem Item, IReadOnlyList<PosicaoRelatorio> Ranking)
{
    /// <summary>A proposta homologada/adjudicada; sem ela, o 1º do ranking calculado
    /// (<see cref="RankingPropostas"/>).</summary>
    public PosicaoRelatorio? Vencedor => Ranking.FirstOrDefault(p => p.Vencedora) ?? Ranking.FirstOrDefault(p => p.Posicao == 1);
    public PosicaoRelatorio? SuaEmpresa => Ranking.FirstOrDefault(p => p.SuaEmpresa);

    /// <summary>Referência da comparação: a proposta homologada/adjudicada; sem ela, o melhor colocado não desclassificado.</summary>
    public bool ReferenciaHomologada => Vencedor?.Vencedora == true;

    /// <summary>Quanto o valor final de <paramref name="pos"/> ficou acima (+) ou abaixo (−) do
    /// valor final da referência (<see cref="Vencedor"/>) — a própria referência é 0%.</summary>
    public decimal? DiferencaParaReferencia(PosicaoRelatorio pos)
    {
        var referencia = Vencedor?.ValorFinal;
        return referencia is > 0 && pos.ValorFinal is { } valor ? (valor - referencia) / referencia : null;
    }
}

/// <param name="DesclassificadaNoGrupo">O licitante foi desclassificado no grupo a que o item
/// pertence — vale para todos os itens do grupo, mesmo que a proposta do item não diga.</param>
/// <param name="Posicao">Posição no ranking calculado (<see cref="RankingPropostas"/>); nula quando desclassificada.</param>
public sealed record PosicaoRelatorio(Proposal Proposta, Participant Licitante, bool SuaEmpresa, bool DesclassificadaNoGrupo = false, int? Posicao = null)
{
    public bool Desclassificada => DesclassificadaNoGrupo || SituacaoProposta.Desclassificada(Proposta);
    public bool Vencedora => !DesclassificadaNoGrupo && SituacaoProposta.Vencedora(Proposta, Proposta.ProcessItem);
    public string Situacao => SituacaoProposta.Rotulo(Proposta, Proposta.ProcessItem, DesclassificadaNoGrupo);
    /// <summary>Valor final da proposta: total negociado ou após lances; sem eles, o informado no portal.</summary>
    public decimal? ValorFinal => Proposta.TotalVigente ?? Proposta.ValorFinalInformado;

    /// <summary>Redução do valor final em relação ao inicial ofertado (lances e negociação).</summary>
    public decimal? Reducao => ResumoValores.Economia(Proposta.ValorInicialTotal, Proposta.TotalVigente);
}

public sealed record LicitanteRelatorio(
    Participant Licitante, bool SuaEmpresa, int ItensDisputados, int PrimeiroLugar, int Vencidos,
    int Desclassificacoes, int? MelhorPosicao, decimal ValorVencidoPortal,
    int ItensVencidosOficial, decimal ValorHomologadoOficial);

public sealed record DesclassificacaoRelatorio(ProcessItem Item, Participant Licitante, bool SuaEmpresa, string? Motivo, string Situacao);

public sealed record HabilitacaoRelatorio(ProcessItem Item, Participant Licitante, bool SuaEmpresa, string? SituacaoAnexos, string? SituacaoDiligencia);

/// <summary>Uma linha de linha do tempo. <see cref="Quando"/> em UTC, exceto informativos,
/// cujo horário vem do portal sem fuso e é mostrado como veio (mesmo padrão de Details).</summary>
public sealed record EventoRelatorio(DateTime Quando, bool QuandoEmUtc, string Fonte, string? Item, string? Autor, string Texto);

public sealed record OrigemDados(
    DateTimeOffset? ItensColetadosEm, DateTimeOffset? PropostasColetadasEm, DateTimeOffset? OficialConsultadoEm,
    int Mensagens, int Informativos, DateTimeOffset? UltimaMensagemColetadaEm);

/// <summary>Leitura dos códigos brutos de situação de proposta — mesma regra de
/// _ItemPropostas (COMPRASGOV_API_MAPEADA.md, seção 6.3). Desclassificação no grupo (tipo G)
/// se estende a todos os itens do grupo para o mesmo licitante.</summary>
public static class SituacaoProposta
{
    public static bool Desclassificada(Proposal p) => p.Situacao is "1" or "2";
    public static bool Vencedora(Proposal p, ProcessItem? item) => p.Situacao == "6" && item?.Homologado == true;

    /// <summary>Pares (grupo, licitante) em que o licitante foi desclassificado no grupo.</summary>
    public static HashSet<(Guid GrupoId, Guid ParticipanteId)> DesclassificacoesDeGrupo(IEnumerable<Proposal> propostas, IEnumerable<ProcessItem> itens)
    {
        var grupos = itens.Where(i => i.Tipo == "G").Select(i => i.Id).ToHashSet();
        return propostas.Where(p => grupos.Contains(p.ProcessItemId) && Desclassificada(p))
            .Select(p => (p.ProcessItemId, p.ParticipantId)).ToHashSet();
    }

    public static bool DesclassificadaNoGrupo(Proposal p, ProcessItem? item, HashSet<(Guid GrupoId, Guid ParticipanteId)> desclassificacoesDeGrupo) =>
        item?.ParentItemId is { } grupo && desclassificacoesDeGrupo.Contains((grupo, p.ParticipantId));

    public static string Rotulo(Proposal p, ProcessItem? item, bool desclassificadaNoGrupo = false) =>
        Desclassificada(p) ? "Desclassificada"
        : desclassificadaNoGrupo ? "Desclassificada no grupo"
        : Vencedora(p, item) ? "Vencedora / adjudicada"
        : p.Situacao is null ? "Ativa"
        : p.Situacao == "3" ? "Aceita"
        : $"Situação {p.Situacao}";
}

/// <summary>Proposta no ranking calculado de um item/grupo. <see cref="Posicao"/> nula = desclassificada.</summary>
public sealed record PropostaRanqueada(Proposal Proposta, bool DesclassificadaNoGrupo, int? Posicao)
{
    public bool Desclassificada => DesclassificadaNoGrupo || SituacaoProposta.Desclassificada(Proposta);
}

/// <summary>
/// Ranking calculado pelo sistema, independente da classificação informada pelo portal:
/// <list type="bullet">
/// <item>Ativas por valor após lances crescente, numeradas 1..n — a cada desclassificação as demais sobem.</item>
/// <item>Itens de grupo seguem a ordem do grupo (total após lances do grupo do licitante), não o
/// próprio preço do item — o licitante ocupa no item a mesma posição que tem no grupo.</item>
/// <item>Desclassificadas (no item ou no grupo) vão para o fim, por valor decrescente: como a
/// desclassificação corre de cima para baixo no ranking, a última desclassificada fica em primeiro
/// entre as desclassificadas.</item>
/// <item>O valor negociado não entra: a negociação é posterior à classificação e não muda a ordem.</item>
/// </list>
/// </summary>
public static class RankingPropostas
{
    /// <summary>Total após lances; sem ele, o informado no portal.</summary>
    public static decimal? ValorAposLances(Proposal p) => p.ValorFinalTotal ?? p.ValorFinalInformado;

    public static Dictionary<Guid, List<PropostaRanqueada>> PorItem(IEnumerable<Proposal> propostas, IEnumerable<ProcessItem> itens)
    {
        var lista = propostas.ToList();
        var itensPorId = itens.ToDictionary(i => i.Id);
        var desclassificacoesDeGrupo = SituacaoProposta.DesclassificacoesDeGrupo(lista, itensPorId.Values);
        var valorNoGrupo = lista
            .Where(p => itensPorId.GetValueOrDefault(p.ProcessItemId)?.Tipo == "G")
            .GroupBy(p => (p.ProcessItemId, p.ParticipantId))
            .ToDictionary(g => g.Key, g => ValorAposLances(g.First()));

        return lista.GroupBy(p => p.ProcessItemId).ToDictionary(g => g.Key, g =>
        {
            var item = itensPorId.GetValueOrDefault(g.Key);
            // Chave principal nos itens de grupo; nula em item avulso (todos empatam e decide o próprio valor).
            decimal? ValorGrupo(Proposal p) =>
                item?.ParentItemId is { } grupo && valorNoGrupo.TryGetValue((grupo, p.ParticipantId), out var v) ? v : null;
            var candidatas = g.Select(p => new PropostaRanqueada(p, SituacaoProposta.DesclassificadaNoGrupo(p, item, desclassificacoesDeGrupo), null)).ToList();

            var ativas = candidatas.Where(r => !r.Desclassificada)
                .OrderBy(r => ValorGrupo(r.Proposta) is null).ThenBy(r => ValorGrupo(r.Proposta))
                .ThenBy(r => ValorAposLances(r.Proposta) is null).ThenBy(r => ValorAposLances(r.Proposta))
                .ThenBy(r => r.Proposta.Classificacao ?? int.MaxValue).ThenBy(r => r.Proposta.Participant?.Nome).ThenBy(r => r.Proposta.Id)
                .Select((r, i) => r with { Posicao = i + 1 });
            var desclassificadas = candidatas.Where(r => r.Desclassificada)
                .OrderBy(r => ValorGrupo(r.Proposta) is null).ThenByDescending(r => ValorGrupo(r.Proposta))
                .ThenBy(r => ValorAposLances(r.Proposta) is null).ThenByDescending(r => ValorAposLances(r.Proposta))
                .ThenBy(r => r.Proposta.Participant?.Nome).ThenBy(r => r.Proposta.Id);
            return ativas.Concat(desclassificadas).ToList();
        });
    }
}

public static partial class ProcessoRelatorioBuilder
{
    /// <param name="soFavoritos">Restringe itens, propostas, licitantes, resultado oficial e mensagens
    /// aos favoritos (<see cref="ItensFavoritos"/>) antes de calcular, para os totais acompanharem.</param>
    public static async Task<ProcessoRelatorio?> BuildAsync(
        ComprasMonitorDbContext db, Guid processId, Guid companyId, bool soFavoritos = false, CancellationToken ct = default)
    {
        var processo = await db.Processes.AsNoTracking().AsSplitQuery()
            .Include(p => p.Items).Include(p => p.Participants)
            .FirstOrDefaultAsync(p => p.Id == processId, ct);
        if (processo is null) return null;

        var empresa = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == companyId, ct);
        var documentoEmpresa = Digitos(empresa?.Document);
        bool EhSuaEmpresa(string? documento) => documentoEmpresa.Length > 0 && Digitos(documento) == documentoEmpresa;

        var propostas = await db.Proposals.AsNoTracking().Where(p => p.ProcessId == processId).ToListAsync(ct);
        var oficiais = await db.ItensOficiais.AsNoTracking().Where(i => i.ProcessId == processId)
            .OrderBy(i => i.NumeroGrupo).ThenBy(i => i.NumeroItemCompra).ToListAsync(ct);
        // As mensagens citam qualquer licitante, inclusive os que o filtro de favoritos tira do quadro.
        var todosParticipantes = processo.Participants;
        var consultaMensagens = db.Messages.AsNoTracking().Where(m => m.ProcessId == processId);
        ItensFavoritos? favoritos = null;
        var favoritosSemOficial = 0;
        if (soFavoritos)
        {
            favoritos = ItensFavoritos.De(processo, empresa?.Document, propostas);
            favoritosSemOficial = favoritos.SemCorrespondenciaOficial(oficiais);
            oficiais = [.. favoritos.Filtrar(oficiais)];
            processo.Participants = [.. favoritos.Filtrar(processo.Participants, propostas, oficiais)];
            processo.Items = processo.Items.Where(favoritos.Contem).ToList();
            var idsFavoritos = processo.Items.Select(i => i.Id).ToHashSet();
            propostas = propostas.Where(p => idsFavoritos.Contains(p.ProcessItemId)).ToList();
            consultaMensagens = favoritos.Filtrar(consultaMensagens);
        }
        var mensagens = await consultaMensagens
            .OrderBy(m => m.DataHoraPortal).ThenBy(m => m.Id).ToListAsync(ct);
        var informativos = await db.Informativos.AsNoTracking().Where(i => i.ProcessId == processId)
            .OrderBy(i => i.DataHoraInclusao).ToListAsync(ct);
        var agenda = (await db.AgendaEventos.AsNoTracking().Where(e => e.ProcessId == processId).ToListAsync(ct))
            .OrderBy(e => e.DataHoraEvento).ToList();

        var itensPorId = processo.Items.ToDictionary(i => i.Id);
        foreach (var item in processo.Items.Where(i => i.ParentItemId is not null))
            item.ParentItem = itensPorId.GetValueOrDefault(item.ParentItemId!.Value);
        var licitantesPorId = processo.Participants.ToDictionary(p => p.Id);
        foreach (var p in propostas)
        {
            p.ProcessItem = itensPorId.GetValueOrDefault(p.ProcessItemId);
            p.Participant = licitantesPorId.GetValueOrDefault(p.ParticipantId);
        }
        var validas = propostas.Where(p => p.ProcessItem is not null && p.Participant is not null).ToList();

        var ordenados = OrdemItens.Ordenar(processo.Items);
        var ranking = RankingPropostas.PorItem(validas, processo.Items);

        var itens = ordenados.Select(item => new ItemRelatorio(item, (ranking.GetValueOrDefault(item.Id) ?? [])
                .Select(r => new PosicaoRelatorio(r.Proposta, r.Proposta.Participant!, EhSuaEmpresa(r.Proposta.Participant!.Identificacao),
                    r.DesclassificadaNoGrupo, r.Posicao))
                .ToList()))
            .ToList();
        var posicoes = itens.SelectMany(i => i.Ranking).ToList();

        var licitantes = processo.Participants
            .Select(l =>
            {
                var dele = posicoes.Where(p => p.Licitante.Id == l.Id).ToList();
                var oficiaisDele = oficiais.Where(o => o.TemResultado && Digitos(o.FornecedorCodigo) == Digitos(l.Identificacao) && Digitos(l.Identificacao).Length > 0).ToList();
                return new LicitanteRelatorio(
                    l, EhSuaEmpresa(l.Identificacao),
                    ItensDisputados: dele.Count,
                    PrimeiroLugar: dele.Count(p => p.Posicao == 1),
                    Vencidos: dele.Count(p => p.Vencedora),
                    // Conta o evento (a proposta do grupo), não cada item que herdou a desclassificação.
                    Desclassificacoes: dele.Count(p => SituacaoProposta.Desclassificada(p.Proposta)),
                    MelhorPosicao: dele.Min(p => p.Posicao),
                    ValorVencidoPortal: dele.Where(p => p.Vencedora).Sum(p => p.Proposta.TotalVigente ?? 0),
                    ItensVencidosOficial: oficiaisDele.Count,
                    ValorHomologadoOficial: oficiaisDele.Sum(o => o.ValorTotalResultado ?? 0));
            })
            .OrderByDescending(l => l.SuaEmpresa).ThenByDescending(l => l.Vencidos + l.ItensVencidosOficial)
            .ThenByDescending(l => l.PrimeiroLugar).ThenBy(l => l.MelhorPosicao ?? int.MaxValue).ThenBy(l => l.Licitante.Nome)
            .ToList();

        var desclassificacoes = posicoes
            .Where(p => SituacaoProposta.Desclassificada(p.Proposta) || !string.IsNullOrWhiteSpace(p.Proposta.MotivoDesclassificacao))
            .Select(p => new DesclassificacaoRelatorio(p.Proposta.ProcessItem!, p.Licitante, p.SuaEmpresa, p.Proposta.MotivoDesclassificacao, p.Situacao))
            .ToList();

        var habilitacao = posicoes
            .Where(p => p.Proposta.SituacaoUltimaSolicitacaoAnexos is not null || p.Proposta.SituacaoUltimaDiligencia is not null)
            .Select(p => new HabilitacaoRelatorio(p.Proposta.ProcessItem!, p.Licitante, p.SuaEmpresa, p.Proposta.SituacaoUltimaSolicitacaoAnexos, p.Proposta.SituacaoUltimaDiligencia))
            .ToList();

        string? NomeParticipante(string? documento) => string.IsNullOrEmpty(documento) ? null
            : todosParticipantes.FirstOrDefault(p => Digitos(p.Identificacao) == Digitos(documento))?.Nome ?? documento;

        var eventosMensagem = mensagens.Select(m => new EventoRelatorio(
            m.DataHoraPortal, true, FonteMensagem(m), m.IdentificadorItem,
            m.IdentificadorDestinatario is { } dest ? $"Para {NomeParticipante(dest)}" : null, m.Texto)).ToList();
        var eventosInformativo = informativos.Select(i => new EventoRelatorio(
            i.DataHoraInclusao, false, "Quadro informativo", null, null,
            i.Resposta is null ? i.Mensagem : $"{i.Mensagem}\n\nResposta: {i.Resposta}")).ToList();
        var eventosAgenda = agenda.Select(e => new EventoRelatorio(
            e.DataHoraEvento.UtcDateTime, true, "Agenda", null, null,
            $"{(e.Tipo == AgendaEventoTipos.Manual ? "Evento manual" : "Sessão")} ({e.Status}): {e.TrechoOriginal}")).ToList();

        var mencoesRecurso = eventosMensagem.Concat(eventosInformativo).Where(e => MencionaRecurso(e.Texto)).OrderBy(e => e.Quando).ToList();
        var linhaDoTempo = eventosMensagem.Concat(eventosInformativo).Concat(eventosAgenda).OrderBy(e => e.Quando).ToList();

        // Estimado pela extensão: só itens (avulsos ou dentro de grupo). A linha do grupo vale apenas
        // enquanto faltar algum item dele — senão seria somada junto com os seus próprios itens.
        var itensFolha = processo.Items.Where(i => i.Tipo != "G").ToList();
        var gruposIncompletos = processo.Items
            .Where(g => g.Tipo == "G" && g.ValorEstimadoTotal is not null
                && processo.Items.Count(i => i.ParentItemId == g.Id && i.ValorEstimadoTotal is not null) < Math.Max(1, g.QtdeItensDoGrupo ?? 0))
            .Select(g => g.Id).ToHashSet();
        var vencedoras = itens.Select(i => i.Ranking.FirstOrDefault(p => p.Vencedora)).Where(p => p is not null).ToList();
        var valores = new ResumoValores(
            EstimadoPortal: SomaOuNulo(processo.Items.Where(i => i.ParentItemId is not { } g || !gruposIncompletos.Contains(g))
                .Where(i => i.Tipo != "G" || gruposIncompletos.Contains(i.Id)).Select(i => i.ValorEstimadoTotal)),
            FinalVencedoresPortal: vencedoras.Count == 0 ? null : vencedoras.Sum(p => p!.Proposta.TotalVigente ?? 0),
            EstimadoOficial: SomaOuNulo(oficiais.Select(o => o.ValorTotalEstimado)),
            HomologadoOficial: SomaOuNulo(oficiais.Where(o => o.TemResultado).Select(o => o.ValorTotalResultado)),
            ItensPortal: itensFolha.Count,
            ItensHomologadosPortal: itensFolha.Count(i => i.Homologado),
            ItensOficiais: oficiais.Count,
            ItensComResultadoOficial: oficiais.Count(o => o.TemResultado),
            Licitantes: processo.Participants.Count,
            Propostas: validas.Count,
            Desclassificacoes: desclassificacoes.Count);

        var origem = new OrigemDados(
            ItensColetadosEm: processo.Items.Count == 0 ? null : processo.Items.Max(i => i.CollectedAt),
            PropostasColetadasEm: propostas.Count == 0 ? null : propostas.Max(p => p.CollectedAt),
            OficialConsultadoEm: oficiais.Count == 0 ? null : oficiais.Max(o => o.ConsultadoEm),
            Mensagens: mensagens.Count,
            Informativos: informativos.Count,
            UltimaMensagemColetadaEm: mensagens.Count == 0 ? null : mensagens.Max(m => m.CollectedAt));

        return new ProcessoRelatorio(
            processo,
            ModalidadesCompra.Conhecidas.FirstOrDefault(m => m.Codigo == processo.ModalidadeCodigo)?.Nome,
            DateTimeOffset.UtcNow, valores, itens, licitantes, oficiais, desclassificacoes, habilitacao,
            mencoesRecurso, informativos, linhaDoTempo, origem)
        {
            Favoritos = favoritos,
            FavoritosSemOficial = favoritosSemOficial,
        };
    }

    /// <summary>Recurso, recursal, contrarrazões, "intenção de recorrer"... sem acento e sem
    /// caixa. Heurística de texto, não dado estruturado do portal.</summary>
    public static bool MencionaRecurso(string texto) => RecursoRegex().IsMatch(SemAcento(texto));

    [GeneratedRegex(@"\b(recurs(o|os|al|ais)|contrarraz\w*|contra-raz\w*|recorr\w*)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RecursoRegex();

    private static string FonteMensagem(Message m) => m.Categoria switch
    {
        "8" => "Chat · convocação de anexos",
        "9" => "Chat · pregoeiro",
        "13" => "Chat · sistema",
        null => "Chat",
        var c => $"Chat · categoria {c}",
    };

    private static decimal? SomaOuNulo(IEnumerable<decimal?> valores)
    {
        var presentes = valores.Where(v => v is not null).ToList();
        return presentes.Count == 0 ? null : presentes.Sum();
    }

    private static string Digitos(string? texto) => texto is null ? "" : new string(texto.Where(char.IsDigit).ToArray());

    private static string SemAcento(string texto)
    {
        var decomposto = texto.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposto.Length);
        foreach (var c in decomposto)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }
}
