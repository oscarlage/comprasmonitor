using System.Diagnostics;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

public enum SituacaoLinhaMigracao
{
    /// <summary>Sem CNPJ válido do órgão: o LicitaCore não é chamado (O7); na execução fica "Requer CNPJ".</summary>
    RequerCnpj,
    /// <summary>Simulação aceita pelo LicitaCore (responsável, conta e duplicatas na <see cref="LinhaMigracao.Simulacao"/>).</summary>
    Simulado,
    /// <summary>O LicitaCore recusou a simulação ou não respondeu; o erro está na <see cref="LinhaMigracao.Simulacao"/>.</summary>
    FalhaSimulacao,
    /// <summary>Tempo total da simulação esgotado antes desta linha, ou integração não configurada.</summary>
    NaoSimulado,
    /// <summary>O processo já tem acompanhamento (Participar ou migração anterior): a execução não cria outro.</summary>
    JaAcompanhado
}

public sealed record LinhaMigracao(
    Guid ProcessId, string Titulo, string Orgao, string? Edital, string Portal,
    string? Cnpj, string? CnpjFonte,
    string ResponsavelOrigem, string? VendedorNome, string? VendedorEmail,
    SituacaoLinhaMigracao Situacao, ResultadoDiagnostico? Simulacao, SituacaoEnvioCriacao? AcompanhamentoExistente,
    EstadoAcompanhamento? EstadoExistente = null, string? MotivoEncerramentoExistente = null);

public sealed record SimulacaoMigracao(string? Erro, IReadOnlyList<LinhaMigracao> Linhas, bool TempoEsgotado);

/// <param name="FalhasGravacao">Processos cujo acompanhamento não pôde ser gravado por erro de banco (não são duplicatas).</param>
/// <param name="ForaDaSimulacao">Elegíveis agora que não estavam na simulação conferida: ficam para uma nova simulação.</param>
public sealed record ResumoMigracao(
    string? Erro, int Elegiveis, int Criados, int JaAcompanhados, int Ignorados, int RequerCnpj, int Entregues, int AguardandoEnvio, int Falhas,
    int FalhasGravacao = 0, int ForaDaSimulacao = 0);

/// <summary>
/// F3: leva ao LicitaCore os processos em andamento de UMA empresa (o contexto já é da empresa). Elegível é o
/// processo com monitoramento ligado e status diferente de Encerrado, de qualquer origem, em empresa que não é
/// demonstração. A simulação não grava nada aqui (só leitura, sem rastreamento) e usa o POST de criação com
/// <c>simulacao=true</c>, que no LicitaCore também não grava. A execução cria o mesmo
/// <see cref="AcompanhamentoLicitaCore"/> do Participar (único por processo, então rodar de novo não duplica), com
/// <c>Origem=Migracao</c> e o responsável vindo do primeiro vendedor do processo; o envio é o mesmo do Participar
/// (<see cref="EnvioCertames"/>, mesma idempotência). O histórico (esclarecimentos, documentos, alertas) sai depois pelo
/// <see cref="DetectorNovidades"/>, marcado como importado na primeira detecção de um acompanhamento de migração.
/// </summary>
public sealed class MigracaoProcessos(AcompanhamentoOptions options, ILogger logger)
{
    public const string OrigemVendedor = "vendedor_processo", OrigemNenhum = "nenhum";

    private sealed record Vendedor(Guid UserId, string Nome, string Email, string? Identidade);

    private sealed record Existente(SituacaoEnvioCriacao Envio, EstadoAcompanhamento Estado, string? Motivo);

    private sealed record Candidato(ContextoProcesso Contexto, string OrgaoChave, CnpjResolvido? Cnpj, Vendedor? Vendedor, Existente? Existente);

    /// <summary>Lista o que seria criado. Não grava nada; sem cliente (integração não configurada) só monta as linhas.</summary>
    public async Task<SimulacaoMigracao> SimularAsync(
        ComprasMonitorDbContext db, Guid companyId, string localTenantId, LicitaCoreClient? client, TimeSpan orcamento, CancellationToken ct)
    {
        if (await BloqueioAsync(db, companyId, ct) is { } erro)
            return new(erro, [], false);

        var candidatos = await CandidatosAsync(db, ct);
        var relogio = Stopwatch.StartNew();
        var esgotado = false;
        var linhas = new List<LinhaMigracao>(candidatos.Count);
        foreach (var c in candidatos)
        {
            ct.ThrowIfCancellationRequested();
            if (c.Existente is not null)
            {
                linhas.Add(Linha(c, SituacaoLinhaMigracao.JaAcompanhado, null));
                continue;
            }
            if (c.Cnpj is null)
            {
                linhas.Add(Linha(c, SituacaoLinhaMigracao.RequerCnpj, null));
                continue;
            }
            if (client is null || relogio.Elapsed >= orcamento)
            {
                esgotado |= client is not null;
                linhas.Add(Linha(c, SituacaoLinhaMigracao.NaoSimulado, null));
                continue;
            }

            // O mesmo payload da execução (Origem=Migracao, responsável do vendedor), montado sobre um acompanhamento
            // que nunca entra no contexto: nada é gravado.
            var transitorio = Novo(companyId, localTenantId, null, c, DateTimeOffset.UtcNow);
            var dados = await MontagemCertame.CarregarAsync(db, transitorio, ct);
            if (dados is null)
            {
                linhas.Add(Linha(c, SituacaoLinhaMigracao.NaoSimulado, null));
                continue;
            }
            var resultado = await SimularUmAsync(client, dados, ct);
            linhas.Add(Linha(c, resultado.Sucesso ? SituacaoLinhaMigracao.Simulado : SituacaoLinhaMigracao.FalhaSimulacao, resultado));
        }
        return new(null, linhas, esgotado);
    }

    /// <summary>
    /// Execução real: só com LICITACORE_PROCESSOS_ATIVO ligada. Cria o acompanhamento dos elegíveis sem acompanhamento
    /// e não ignorados (Pendente com CNPJ, Requer CNPJ sem) e tenta enviar os pendentes dentro de
    /// <paramref name="orcamento"/>; o que sobrar fica com o serviço de fundo. Com <paramref name="exibidos"/> (os processos
    /// da simulação que o administrador conferiu), só a interseção com os elegíveis de agora é migrada: um processo que
    /// entrou depois da simulação não vai sem ter sido visto. Cada processo tem o próprio try/catch: um erro de banco
    /// num deles vira falha daquele processo e o laço continua.
    /// </summary>
    public async Task<ResumoMigracao> ExecutarAsync(
        ComprasMonitorDbContext db, Guid companyId, string localTenantId, Guid userId, IReadOnlyCollection<Guid> ignorar,
        LicitaCoreClient? client, bool extracaoAtiva, DateTimeOffset agora, TimeSpan orcamento, CancellationToken ct,
        IReadOnlyCollection<Guid>? exibidos = null)
    {
        if (!options.Ativo)
            return Vazio("O envio ao LicitaCore não está ativo (LICITACORE_PROCESSOS_ATIVO). A simulação continua disponível.");
        if (await BloqueioAsync(db, companyId, ct) is { } erro)
            return Vazio(erro);

        var candidatos = await CandidatosAsync(db, ct);
        int criados = 0, jaAcompanhados = 0, ignorados = 0, falhasGravacao = 0, foraDaSimulacao = 0;
        var novos = new List<Guid>();
        foreach (var c in candidatos)
        {
            ct.ThrowIfCancellationRequested();
            var processId = c.Contexto.Processo.Id;
            if (exibidos is not null && !exibidos.Contains(processId))
            {
                foraDaSimulacao++;
                continue;
            }
            if (ignorar.Contains(processId))
            {
                ignorados++;
                continue;
            }
            if (c.Existente is not null)
            {
                jaAcompanhados++;
                continue;
            }

            var acomp = Novo(companyId, localTenantId, userId, c, agora);
            db.AcompanhamentosLicitaCore.Add(acomp);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                // Só é duplicata se o acompanhamento do processo existe agora (outra execução ou um Participar ganhou a
                // corrida pela unicidade por processo). Qualquer outro erro é falha deste processo; os demais seguem.
                if (await db.AcompanhamentosLicitaCore.AsNoTracking().AnyAsync(a => a.ProcessId == processId, ct))
                {
                    jaAcompanhados++;
                }
                else
                {
                    falhasGravacao++;
                    logger.LogError("Gravação do acompanhamento da migração do processo {ProcessId} (empresa {CompanyId}) falhou: {Erro}",
                        processId, companyId, ex.GetType().Name);
                }
                continue;
            }
            criados++;
            novos.Add(acomp.Id);

            if (acomp.EnvioCriacao == SituacaoEnvioCriacao.RequerCnpj)
            {
                try
                {
                    await SolicitarExtracaoAsync(db, acomp, extracaoAtiva, agora, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // O acompanhamento já está gravado e vale; sem a extração, o CNPJ fica para o usuário informar.
                    db.ChangeTracker.Clear();
                    logger.LogError("Pedido de extração da migração do acompanhamento {AcompanhamentoId} (processo {ProcessId}) falhou: {Erro}",
                        acomp.Id, processId, ex.GetType().Name);
                }
            }
        }

        if (client is not null)
            await EnviarAsync(db, novos, client, agora, orcamento, ct);

        db.ChangeTracker.Clear();
        var situacoes = await db.AcompanhamentosLicitaCore.AsNoTracking()
            .Where(a => novos.Contains(a.Id)).Select(a => new { a.EnvioCriacao, a.ProximaTentativaEm }).ToListAsync(ct);
        return new ResumoMigracao(
            null, candidatos.Count, criados, jaAcompanhados, ignorados,
            RequerCnpj: situacoes.Count(s => s.EnvioCriacao == SituacaoEnvioCriacao.RequerCnpj),
            Entregues: situacoes.Count(s => s.EnvioCriacao == SituacaoEnvioCriacao.Entregue),
            AguardandoEnvio: situacoes.Count(s => s.EnvioCriacao == SituacaoEnvioCriacao.Pendente
                || (s.EnvioCriacao == SituacaoEnvioCriacao.Falha && s.ProximaTentativaEm != null)),
            Falhas: situacoes.Count(s => s.EnvioCriacao == SituacaoEnvioCriacao.Revisao
                || (s.EnvioCriacao == SituacaoEnvioCriacao.Falha && s.ProximaTentativaEm == null)),
            FalhasGravacao: falhasGravacao, ForaDaSimulacao: foraDaSimulacao);
    }

    private async Task EnviarAsync(ComprasMonitorDbContext db, List<Guid> ids, LicitaCoreClient client, DateTimeOffset agora, TimeSpan orcamento, CancellationToken ct)
    {
        var envio = new EnvioCertames(options, logger);
        var relogio = Stopwatch.StartNew();
        foreach (var id in ids)
        {
            if (ct.IsCancellationRequested || relogio.Elapsed >= orcamento)
                break;
            try
            {
                // Só os Pendente passam pela reserva do EnvioCertames; Requer CNPJ é recusado lá também (sem CNPJ).
                await envio.EnviarCriacaoAsync(db, id, client, agora, TimeSpan.FromSeconds(options.TimeoutParticiparSegundos), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // O acompanhamento já está gravado: o serviço de fundo tenta de novo.
                logger.LogError(ex, "Envio da migração do acompanhamento {AcompanhamentoId} falhou fora do tratamento", id);
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<ResultadoDiagnostico> SimularUmAsync(LicitaCoreClient client, DadosCertame dados, CancellationToken ct)
    {
        using var limitado = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limitado.CancelAfter(TimeSpan.FromSeconds(options.TimeoutParticiparSegundos));
        try
        {
            return await DiagnosticoCertames.SimularAsync(client, dados, limitado.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ResultadoDiagnostico(false, null, null, "LicitaCore não respondeu no tempo limite.", null, null, null, null, null, null, false,
                [], [], dados.OrgaoCnpj, dados.LocalTenantId);
        }
    }

    /// <summary>Empresa de demonstração não migra (nem simula): ela não participa de oportunidades.</summary>
    private static async Task<string?> BloqueioAsync(ComprasMonitorDbContext db, Guid companyId, CancellationToken ct)
    {
        var empresa = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == companyId, ct);
        return empresa is null || empresa.DemoOfCompanyId is not null ? "Empresas de demonstração não usam o LicitaCore." : null;
    }

    /// <summary>
    /// Elegíveis da empresa do contexto (query filter) com tudo resolvido em lote: CNPJ do órgão (mesma ordem do
    /// Participar), primeiro vendedor e acompanhamento existente. Só leitura.
    /// </summary>
    private static async Task<List<Candidato>> CandidatosAsync(ComprasMonitorDbContext db, CancellationToken ct)
    {
        var ids = await db.Processes.AsNoTracking()
            .Where(p => p.MonitoringEnabled && p.MonitoringStatus != MonitoringStatus.Encerrado)
            .OrderBy(p => p.Title).ThenBy(p => p.Id)
            .Select(p => p.Id).ToListAsync(ct);
        if (ids.Count == 0)
            return [];

        var existentes = await db.AcompanhamentosLicitaCore.AsNoTracking()
            .Where(a => ids.Contains(a.ProcessId))
            .ToDictionaryAsync(a => a.ProcessId, a => new Existente(a.EnvioCriacao, a.Estado, a.MotivoEncerramento), ct);

        // Decisão da migração (spec 6.2): o primeiro vendedor atribuído ao processo; sem vendedor, "nenhum" (o LicitaCore
        // cai no gerente comercial configurado).
        var atribuicoes = await db.ProcessAssignments.AsNoTracking()
            .Where(x => ids.Contains(x.ProcessId) && x.Papel == AssignmentRole.Vendedor)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
            .Select(x => new { x.ProcessId, x.UserId, x.User!.Name, x.User.Email, x.User.AuthcoreIdentityId })
            .ToListAsync(ct);
        var vendedores = new Dictionary<Guid, Vendedor>();
        foreach (var x in atribuicoes)
            vendedores.TryAdd(x.ProcessId, new Vendedor(x.UserId, x.Name, x.Email,
                PayloadCertame.IdentidadeAuthCoreValida(x.AuthcoreIdentityId) ? x.AuthcoreIdentityId : null));

        var contextos = new List<(ContextoProcesso Contexto, string OrgaoChave)>(ids.Count);
        foreach (var id in ids)
            if (await MontagemCertame.CarregarContextoAsync(db, id, null, ct) is { } contexto)
                contextos.Add((contexto, ResolucaoCnpjOrgao.ChaveOrgaoDe(contexto)));

        var cnpjs = await ResolucaoCnpjOrgao.ResolverAsync(
            db, contextos.Select(c => ResolucaoCnpjOrgao.EntradaDe(c.Contexto.Processo.Id, c.Contexto, null, c.OrgaoChave)).ToList(), ct);

        return contextos.Select(c =>
        {
            var id = c.Contexto.Processo.Id;
            return new Candidato(c.Contexto, c.OrgaoChave, cnpjs.GetValueOrDefault(id), vendedores.GetValueOrDefault(id),
                existentes.TryGetValue(id, out var existente) ? existente : null);
        }).ToList();
    }

    private static AcompanhamentoLicitaCore Novo(Guid companyId, string localTenantId, Guid? userId, Candidato c, DateTimeOffset agora) => new()
    {
        Id = Guid.NewGuid(), CompanyId = companyId, ProcessId = c.Contexto.Processo.Id, OpportunityId = c.Contexto.Oportunidade?.Id,
        LocalTenantId = localTenantId, Origem = OrigemAcompanhamento.Migracao, SolicitadoPorUserId = userId,
        ResponsavelOrigem = c.Vendedor is null ? OrigemNenhum : OrigemVendedor,
        ResponsavelEmail = PayloadCertame.Cortar(c.Vendedor?.Email, 255), ResponsavelIdentidade = c.Vendedor?.Identidade,
        ResponsavelNome = PayloadCertame.Cortar(c.Vendedor?.Nome, 255),
        OrgaoChave = c.OrgaoChave, OrgaoCnpj = c.Cnpj?.Cnpj, OrgaoCnpjFonte = c.Cnpj?.Fonte,
        EnvioCriacao = c.Cnpj is null ? SituacaoEnvioCriacao.RequerCnpj : SituacaoEnvioCriacao.Pendente,
        CriadoEm = agora, AtualizadoEm = agora,
    };

    /// <summary>Como no Participar: sem CNPJ, pede a extração do edital (uma vez) para tentar achá-lo.</summary>
    private static async Task SolicitarExtracaoAsync(ComprasMonitorDbContext db, AcompanhamentoLicitaCore acomp, bool extracaoAtiva, DateTimeOffset agora, CancellationToken ct)
    {
        if (!extracaoAtiva || acomp.OpportunityId is not { } id
            || await db.ExtracoesEditais.AnyAsync(e => e.OpportunityId == id && e.ConcluidaEm != null, ct))
            return;
        await ExtracaoService.SolicitarAsync(db, id, agora, ct);
        acomp.ExtracaoSolicitadaEm = agora;
        acomp.AtualizadoEm = agora;
        await db.SaveChangesAsync(ct);
    }

    private static LinhaMigracao Linha(Candidato c, SituacaoLinhaMigracao situacao, ResultadoDiagnostico? simulacao)
    {
        var p = c.Contexto.Processo;
        var opp = c.Contexto.Oportunidade;
        var orgao = ResolucaoCnpjOrgao.OrgaoNomeDe(c.Contexto);
        return new LinhaMigracao(
            p.Id, string.IsNullOrWhiteSpace(p.Title) ? opp?.Title ?? p.Object ?? "Processo" : p.Title,
            string.IsNullOrWhiteSpace(orgao) ? "Órgão não identificado" : orgao,
            p.Numero > 0 && p.Ano > 0 ? $"{p.Numero}/{p.Ano}" : p.PncpNumeroCompra ?? opp?.ProcessNumber,
            ResolucaoCnpjOrgao.PortalDe(c.Contexto),
            c.Cnpj?.Cnpj, c.Cnpj?.Fonte,
            c.Vendedor is null ? OrigemNenhum : OrigemVendedor, c.Vendedor?.Nome, c.Vendedor?.Email,
            situacao, simulacao, c.Existente?.Envio, c.Existente?.Estado, c.Existente?.Motivo);
    }

    private static ResumoMigracao Vazio(string erro) => new(erro, 0, 0, 0, 0, 0, 0, 0, 0);
}
