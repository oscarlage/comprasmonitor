using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
using ComprasMonitor.Domain;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.Web.Infrastructure;

public enum SituacaoParticipar
{
    /// <summary>Não pode participar (trial/demo, usuário inativo, sem LicitaCore vinculado, integração desligada).</summary>
    Bloqueado,
    CnpjInvalido,
    NaoEncontrada,
    /// <summary>Decisão registrada, mas sem CNPJ do órgão: nada é enviado até a pessoa informar.</summary>
    RequerCnpj,
    /// <summary>Decisão registrada; o envio ao LicitaCore está na fila (ou tentando de novo).</summary>
    Aguardando,
    Entregue,
    Falha,
    Revisao
}

public sealed record ResultadoParticipar(
    SituacaoParticipar Situacao, Guid? ProcessId = null, Guid? AcompanhamentoId = null,
    string? RemotoUrl = null, string? Erro = null, string? Aviso = null);

public enum ResultadoDesfazer { SemAcompanhamento, Bloqueado, EmAndamento, Desfeito }

public sealed record Permissao(string? Erro, DestinoEntrega? Destino, User? Usuario);

/// <summary>
/// "Participar" com a Oportunidade criada no LicitaCore (LICITACORE_PROCESSOS_ATIVO=true). Orquestra: quem pode
/// participar (R4/R5/R19), adicionar o processo (acompanhamento interno, sem tela), registrar a decisão, criar ou
/// reativar o <see cref="AcompanhamentoLicitaCore"/> (único por processo: clique duplo e Participar → Desfazer →
/// Participar caem no mesmo), resolver o CNPJ do órgão (sem CNPJ nada é enviado, O7) e tentar o envio na hora
/// com um tempo curto — o que não der fica para o serviço de fundo. Com a variável desligada nada disto é chamado.
/// </summary>
public sealed class OportunidadeParticipar(
    ComprasMonitorDbContext db, ICurrentCompanyAccessor currentCompany, IOportunidadeAdicionar adicionar,
    AcompanhamentoOptions options, ExtracaoOptions extracao, IHttpClientFactory httpFactory, ILogger<OportunidadeParticipar> logger)
{
    public const string MensagemSemLicitaCore =
        "Vincule o LicitaCore para participar. O acompanhamento do certame fica na oportunidade do LicitaCore.";
    public const string MensagemRequerCnpj = "Informe o CNPJ do órgão para enviar ao LicitaCore";

    private static readonly Regex Ulid = new("^[0-9A-HJKMNP-TV-Z]{26}$", RegexOptions.Compiled);

    /// <summary>Identidade AuthCore no formato ULID; qualquer outra coisa não vai no payload (o LicitaCore recusaria o corpo).</summary>
    public static bool IdentidadeValida(string? id) => id is not null && Ulid.IsMatch(id);

    /// <summary>Servidor decide quem pode participar; a tela só esconde botões.</summary>
    public async Task<Permissao> VerificarAsync(Guid userId, bool trial, CancellationToken ct)
    {
        if (!options.Ativo)
            return new("O envio ao LicitaCore não está ativo.", null, null);
        if (trial)
            return new("Acesso de demonstração: somente leitura.", null, null);
        var usuario = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (usuario is null || !usuario.Active)
            return new("Usuário inativo.", null, null);
        var empresa = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == currentCompany.CompanyId, ct);
        if (empresa is null || empresa.DemoOfCompanyId is not null)
            return new("Empresas de demonstração não participam de oportunidades.", null, usuario);
        var assinatura = await db.AssinaturasEmpresas.AsNoTracking().FirstOrDefaultAsync(ct);
        var destino = assinatura is not null && DestinosEntrega.Ativa(assinatura) ? DestinosEntrega.Escolher(assinatura) : null;
        if (destino is null || destino.Sistema != DestinosEntrega.LicitaCore)
            return new(MensagemSemLicitaCore, null, usuario);
        if (!extracao.LicitaCoreConfigurado)
            return new("A integração com o LicitaCore não está configurada neste ambiente.", null, usuario);
        return new(null, destino, usuario);
    }

    /// <param name="cnpj">CNPJ informado na tela (opcional); DV inválido recusa sem gravar nada.</param>
    /// <param name="enviarAgora">false no lote depois de estourado o orçamento de tempo: só registra e deixa para o serviço de fundo.</param>
    public async Task<ResultadoParticipar> ParticiparOportunidadeAsync(
        Guid userId, bool trial, Guid opportunityId, string? cnpj, bool consultarPncp, bool enviarAgora, CancellationToken ct)
    {
        var permissao = await VerificarAsync(userId, trial, ct);
        if (permissao.Erro is not null)
            return new(SituacaoParticipar.Bloqueado, Erro: permissao.Erro);
        if (!CnpjInformadoValido(cnpj, out var normalizado))
            return new(SituacaoParticipar.CnpjInvalido, Erro: "CNPJ inválido");

        var adicionada = await adicionar.AdicionarAsync(opportunityId, ct, consultarPncp);
        if (adicionada is null)
            return new(SituacaoParticipar.NaoEncontrada);
        if (adicionada.Erro is not null || adicionada.ProcessId is null)
            return new(SituacaoParticipar.Falha, Erro: adicionada.Erro ?? "Não foi possível adicionar o processo.");
        return await RegistrarAsync(permissao, adicionada.ProcessId.Value, opportunityId, normalizado, adicionada.Aviso, enviarAgora, ct);
    }

    /// <summary>Participar de um processo que já existe (ex.: busca no PNCP, que não tem oportunidade de conector).</summary>
    public async Task<ResultadoParticipar> ParticiparProcessoAsync(Guid userId, bool trial, Guid processId, string? cnpj, CancellationToken ct)
    {
        var permissao = await VerificarAsync(userId, trial, ct);
        if (permissao.Erro is not null)
            return new(SituacaoParticipar.Bloqueado, Erro: permissao.Erro);
        if (!CnpjInformadoValido(cnpj, out var normalizado))
            return new(SituacaoParticipar.CnpjInvalido, Erro: "CNPJ inválido");
        return await RegistrarAsync(permissao, processId, null, normalizado, null, true, ct);
    }

    private static bool CnpjInformadoValido(string? texto, out string? normalizado)
    {
        normalizado = null;
        if (string.IsNullOrWhiteSpace(texto))
            return true;
        var limpo = Cnpj.Normalizar(texto);
        if (!Cnpj.Valido(limpo))
            return false;
        normalizado = limpo;
        return true;
    }

    private async Task<ResultadoParticipar> RegistrarAsync(
        Permissao permissao, Guid processId, Guid? opportunityId, string? cnpjInformado, string? aviso, bool enviarAgora, CancellationToken ct)
    {
        var agora = DateTimeOffset.UtcNow;
        var usuario = permissao.Usuario!;
        var destino = permissao.Destino!;
        var companyId = currentCompany.CompanyId;

        var contexto = await MontagemCertame.CarregarContextoAsync(db, processId, opportunityId, ct);
        if (contexto is null)
            return new(SituacaoParticipar.NaoEncontrada);
        if (opportunityId is { } oportunidade)
            await RegistrarDecisaoAsync(oportunidade, usuario.Id, agora, ct);

        var orgaoNome = contexto.Oportunidade?.BuyerEntity ?? contexto.Processo.OrgaoNome ?? "";
        var orgaoChave = ResolucaoCnpjOrgao.ChaveOrgao(PortalDe(contexto), contexto.Oportunidade?.Uf ?? contexto.Processo.PncpUf, orgaoNome);
        var identidade = usuario.AuthcoreIdentityId is { } id && IdentidadeValida(id) ? id : null;

        var acomp = await db.AcompanhamentosLicitaCore.FirstOrDefaultAsync(a => a.ProcessId == processId, ct);
        if (acomp is null)
        {
            acomp = new AcompanhamentoLicitaCore
            {
                Id = Guid.NewGuid(), CompanyId = companyId, ProcessId = processId,
                OpportunityId = opportunityId ?? contexto.Oportunidade?.Id, LocalTenantId = destino.LocalTenantId,
                Origem = OrigemAcompanhamento.Participar, SolicitadoPorUserId = usuario.Id,
                ResponsavelEmail = usuario.Email, ResponsavelIdentidade = identidade, ResponsavelNome = usuario.Name,
                ResponsavelOrigem = "solicitante", OrgaoChave = orgaoChave, EnvioCriacao = SituacaoEnvioCriacao.RequerCnpj,
                CriadoEm = agora, AtualizadoEm = agora,
            };
            db.AcompanhamentosLicitaCore.Add(acomp);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Clique duplo / dois usuários ao mesmo tempo: o outro já criou (unicidade por processo).
                db.Entry(acomp).State = EntityState.Detached;
                acomp = await db.AcompanhamentosLicitaCore.FirstOrDefaultAsync(a => a.ProcessId == processId, ct)
                    ?? throw new InvalidOperationException("Acompanhamento não pôde ser criado nem encontrado.");
            }
        }
        else if (acomp.EnvioCriacao == SituacaoEnvioCriacao.Cancelado)
        {
            await ReativarAsync(acomp, usuario, identidade, orgaoChave, opportunityId, agora, ct);
        }

        // Já na fila de envio ou entregue (clique repetido, retentativa em curso): não refaz o CNPJ nem recria nada.
        if (acomp.EnvioCriacao is SituacaoEnvioCriacao.RequerCnpj)
        {
            if (cnpjInformado is not null)
            {
                await ResolucaoCnpjOrgao.InformarAsync(db, companyId, usuario.Id, acomp.OrgaoChave, orgaoNome, cnpjInformado, agora, ct);
                await db.Entry(acomp).ReloadAsync(ct);
            }
            else
            {
                var resolvidos = await ResolucaoCnpjOrgao.ResolverAsync(db, [EntradaDe(acomp, contexto)], ct);
                if (resolvidos.TryGetValue(acomp.Id, out var resolvido))
                {
                    acomp.OrgaoCnpj = resolvido.Cnpj;
                    acomp.OrgaoCnpjFonte = resolvido.Fonte;
                    acomp.EnvioCriacao = SituacaoEnvioCriacao.Pendente;
                    acomp.AtualizadoEm = agora;
                    await db.SaveChangesAsync(ct);
                }
            }

            if (acomp.EnvioCriacao == SituacaoEnvioCriacao.RequerCnpj)
            {
                await SolicitarExtracaoAsync(acomp, opportunityId ?? acomp.OpportunityId, agora, ct);
                return Mapear(acomp, processId, aviso);
            }
        }

        if (enviarAgora && acomp.EnvioCriacao == SituacaoEnvioCriacao.Pendente)
            await TentarEnviarAsync(acomp, agora, ct);
        return Mapear(acomp, processId, aviso);
    }

    /// <summary>"Informar CNPJ e enviar": grava o CNPJ da empresa para o órgão, libera os do mesmo órgão e tenta enviar este.</summary>
    public async Task<ResultadoParticipar> InformarCnpjAsync(Guid userId, bool trial, Guid acompanhamentoId, string? cnpj, CancellationToken ct)
    {
        var permissao = await VerificarAsync(userId, trial, ct);
        if (permissao.Erro is not null)
            return new(SituacaoParticipar.Bloqueado, Erro: permissao.Erro);
        var acomp = await db.AcompanhamentosLicitaCore.FirstOrDefaultAsync(a => a.Id == acompanhamentoId, ct);
        if (acomp is null)
            return new(SituacaoParticipar.NaoEncontrada);

        var processo = await db.Processes.AsNoTracking().Where(p => p.Id == acomp.ProcessId).Select(p => new { p.OrgaoNome }).FirstOrDefaultAsync(ct);
        var agora = DateTimeOffset.UtcNow;
        var (ok, erro, _) = await ResolucaoCnpjOrgao.InformarAsync(
            db, currentCompany.CompanyId, permissao.Usuario!.Id, acomp.OrgaoChave, processo?.OrgaoNome ?? acomp.OrgaoChave, cnpj, agora, ct);
        if (!ok)
            return new(SituacaoParticipar.CnpjInvalido, acomp.ProcessId, acomp.Id, Erro: erro);

        await db.Entry(acomp).ReloadAsync(ct);
        if (acomp.EnvioCriacao == SituacaoEnvioCriacao.Pendente)
            await TentarEnviarAsync(acomp, agora, ct);
        return Mapear(acomp, acomp.ProcessId, null);
    }

    /// <summary>"Tentar de novo": só falha ou revisão com CNPJ; zera as tentativas e devolve para a fila.</summary>
    public async Task<bool> ReenviarAsync(Guid acompanhamentoId, CancellationToken ct) =>
        await db.AcompanhamentosLicitaCore
            .Where(a => a.Id == acompanhamentoId && a.Estado == EstadoAcompanhamento.Ativo && a.OrgaoCnpj != null
                && (a.EnvioCriacao == SituacaoEnvioCriacao.Falha || a.EnvioCriacao == SituacaoEnvioCriacao.Revisao))
            .ExecuteUpdateAsync(u => u
                .SetProperty(a => a.EnvioCriacao, SituacaoEnvioCriacao.Pendente)
                .SetProperty(a => a.Tentativas, 0)
                .SetProperty(a => a.ProximaTentativaEm, (DateTimeOffset?)null)
                .SetProperty(a => a.PrimeiraFalhaTransitoriaEm, (DateTimeOffset?)null)
                .SetProperty(a => a.Erro, (string?)null), ct) > 0;

    /// <summary>
    /// Desfazer (R7/O3): bloqueado depois que a Oportunidade foi criada no LicitaCore. Antes disso cancela o envio
    /// (se não houver um em andamento), para o acompanhamento e, se já houve tentativa de envio, avisa o LicitaCore
    /// ("participacao_desfeita"): se a criação tinha chegado lá sem a resposta voltar, o vínculo fica parado.
    /// </summary>
    public async Task<ResultadoDesfazer> DesfazerAsync(Guid processId, CancellationToken ct)
    {
        var acomp = await db.AcompanhamentosLicitaCore.AsNoTracking().FirstOrDefaultAsync(a => a.ProcessId == processId, ct);
        if (acomp is null)
            return ResultadoDesfazer.SemAcompanhamento;
        if (acomp.EnvioCriacao == SituacaoEnvioCriacao.Entregue || acomp.RemotoOpportunityId is not null)
            return ResultadoDesfazer.Bloqueado;

        var agora = DateTimeOffset.UtcNow;
        var acompanhamentoId = acomp.Id;
        var linhas = await db.AcompanhamentosLicitaCore
            .Where(a => a.Id == acompanhamentoId
                && (a.EnvioCriacao == SituacaoEnvioCriacao.RequerCnpj || a.EnvioCriacao == SituacaoEnvioCriacao.Pendente
                    || a.EnvioCriacao == SituacaoEnvioCriacao.Falha || a.EnvioCriacao == SituacaoEnvioCriacao.Revisao)
                && (a.EnviandoAte == null || a.EnviandoAte < agora))
            .ExecuteUpdateAsync(u => u
                .SetProperty(a => a.EnvioCriacao, SituacaoEnvioCriacao.Cancelado)
                .SetProperty(a => a.Estado, EstadoAcompanhamento.Encerrado)
                .SetProperty(a => a.MotivoEncerramento, (string?)"desfeito")
                .SetProperty(a => a.EncerradoEm, (DateTimeOffset?)agora)
                .SetProperty(a => a.AtualizadoEm, agora), ct);
        if (linhas == 0)
            return ResultadoDesfazer.EmAndamento;

        await db.Processes.Where(p => p.Id == processId)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.MonitoringEnabled, false), ct);
        await db.NovidadesLicitaCore
            .Where(n => n.AcompanhamentoId == acompanhamentoId && (n.Situacao == SituacaoNovidade.Pendente || n.Situacao == SituacaoNovidade.Falha))
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.Situacao, SituacaoNovidade.Descartada), ct);

        if (acomp.Tentativas > 0)
        {
            var chave = $"desfeito:{agora:yyyyMMddHHmmssfff}";
            var eventoId = PayloadNovidade.EventoId(acomp.ProcessId, EnvioCertames.TipoDesfeita, chave);
            var corpo = PayloadNovidade.Montar(
                new EnvelopeNovidade(acomp.CompanyId, acomp.ProcessId, acomp.LocalTenantId, [], agora, "desfeito"),
                eventoId, 1, EnvioCertames.TipoDesfeita, false, agora, "Participação desfeita no Compras Monitor",
                "A participação foi desfeita antes de a oportunidade ser confirmada; o acompanhamento do portal parou.", null, null, new JsonObject());
            db.NovidadesLicitaCore.Add(new NovidadeLicitaCore
            {
                Id = Guid.NewGuid(), CompanyId = acomp.CompanyId, AcompanhamentoId = acomp.Id, Tipo = EnvioCertames.TipoDesfeita,
                ChaveOrigem = chave, EventoId = eventoId, Revisao = 1, HashConteudo = PayloadCertame.Sha256Hex(chave), PayloadJson = corpo,
                OcorridaEm = agora, Situacao = SituacaoNovidade.Pendente, CriadaEm = agora,
            });
            await db.SaveChangesAsync(ct);
        }
        return ResultadoDesfazer.Desfeito;
    }

    private async Task ReativarAsync(
        AcompanhamentoLicitaCore acomp, User usuario, string? identidade, string orgaoChave, Guid? opportunityId, DateTimeOffset agora, CancellationToken ct)
    {
        acomp.EnvioCriacao = SituacaoEnvioCriacao.RequerCnpj;
        acomp.Estado = EstadoAcompanhamento.Ativo;
        acomp.MotivoEncerramento = null;
        acomp.EncerradoEm = null;
        acomp.Tentativas = 0;
        acomp.ProximaTentativaEm = null;
        acomp.PrimeiraFalhaTransitoriaEm = null;
        acomp.Erro = null;
        acomp.OrgaoCnpj = null;
        acomp.OrgaoCnpjFonte = null;
        acomp.ExtracaoSolicitadaEm = null;
        acomp.OrgaoChave = orgaoChave;
        acomp.OpportunityId = opportunityId ?? acomp.OpportunityId;
        acomp.SolicitadoPorUserId = usuario.Id;
        acomp.ResponsavelEmail = usuario.Email;
        acomp.ResponsavelIdentidade = identidade;
        acomp.ResponsavelNome = usuario.Name;
        acomp.ResponsavelOrigem = "solicitante";
        acomp.AtualizadoEm = agora;
        await db.SaveChangesAsync(ct);

        // Quem participa de novo não pode ser parado por um aviso de "desfeito" que ficou na fila.
        var acompanhamentoId = acomp.Id;
        await db.NovidadesLicitaCore
            .Where(n => n.AcompanhamentoId == acompanhamentoId && n.Tipo == EnvioCertames.TipoDesfeita
                && (n.Situacao == SituacaoNovidade.Pendente || n.Situacao == SituacaoNovidade.Falha))
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.Situacao, SituacaoNovidade.Descartada), ct);
        var processId = acomp.ProcessId;
        await db.Processes.Where(p => p.Id == processId).ExecuteUpdateAsync(u => u.SetProperty(p => p.MonitoringEnabled, true), ct);
    }

    private async Task TentarEnviarAsync(AcompanhamentoLicitaCore acomp, DateTimeOffset agora, CancellationToken ct)
    {
        var clientes = ClientesLicitaCore.Criar(httpFactory.CreateClient(LicitaCoreClient.HttpClientName), extracao);
        if (clientes is null)
            return;
        try
        {
            await new EnvioCertames(options, logger).EnviarCriacaoAsync(
                db, acomp.Id, clientes.Criacao, agora, TimeSpan.FromSeconds(options.TimeoutParticiparSegundos), ct);
            await db.Entry(acomp).ReloadAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // O envio é do serviço de fundo: um erro aqui não desfaz a decisão já gravada.
            logger.LogError(ex, "Tentativa de envio do acompanhamento {AcompanhamentoId} falhou", acomp.Id);
        }
    }

    /// <summary>Pede a extração do edital (prioridade) para tentar achar o CNPJ, uma vez, se ainda não houver extração concluída.</summary>
    private async Task SolicitarExtracaoAsync(AcompanhamentoLicitaCore acomp, Guid? opportunityId, DateTimeOffset agora, CancellationToken ct)
    {
        if (extracao.Ativa && opportunityId is { } id && acomp.ExtracaoSolicitadaEm is null
            && !await db.ExtracoesEditais.AnyAsync(e => e.OpportunityId == id && e.ConcluidaEm != null, ct))
        {
            await ExtracaoService.SolicitarAsync(db, id, agora, ct);
            acomp.ExtracaoSolicitadaEm = agora;
            acomp.AtualizadoEm = agora;
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task RegistrarDecisaoAsync(Guid opportunityId, Guid userId, DateTimeOffset agora, CancellationToken ct)
    {
        var decisao = await db.OpportunityDecisions.FirstOrDefaultAsync(d => d.OpportunityId == opportunityId, ct);
        if (decisao is null)
        {
            decisao = new OpportunityDecision { Id = Guid.NewGuid(), CompanyId = currentCompany.CompanyId, OpportunityId = opportunityId };
            db.OpportunityDecisions.Add(decisao);
        }
        decisao.Decision = OpportunityDecisionType.Participar;
        decisao.DecidedAt = agora;
        decisao.DecidedByUserId = userId;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) when (db.Entry(decisao).State == EntityState.Added)
        {
            // Duplo clique / dois usuários ao mesmo tempo: a outra decisão já foi gravada.
            db.Entry(decisao).State = EntityState.Detached;
        }
    }

    private static string? PortalDe(ContextoProcesso c) =>
        c.Fontes.FirstOrDefault()?.Portal ?? c.Oportunidade?.Portal
        ?? (!string.IsNullOrEmpty(c.Processo.PncpId) ? PortalIds.Pncp : PortalIds.ComprasGov);

    private static EntradaOrgao EntradaDe(AcompanhamentoLicitaCore a, ContextoProcesso c) =>
        new(a.Id, c.Fontes.FirstOrDefault()?.Portal, c.Fontes.FirstOrDefault()?.ExternalProcessId, c.Processo.PncpId, c.Oportunidade?.Id ?? a.OpportunityId, a.OrgaoChave);

    private static ResultadoParticipar Mapear(AcompanhamentoLicitaCore a, Guid processId, string? aviso) => a.EnvioCriacao switch
    {
        SituacaoEnvioCriacao.RequerCnpj => new(SituacaoParticipar.RequerCnpj, processId, a.Id, Erro: MensagemRequerCnpj, Aviso: aviso),
        SituacaoEnvioCriacao.Pendente => new(SituacaoParticipar.Aguardando, processId, a.Id, Aviso: aviso),
        SituacaoEnvioCriacao.Entregue => new(SituacaoParticipar.Entregue, processId, a.Id, a.RemotoUrl, Aviso: aviso),
        // Falha transitória com nova tentativa marcada é só espera; sem próxima tentativa é falha visível.
        SituacaoEnvioCriacao.Falha when a.ProximaTentativaEm is not null => new(SituacaoParticipar.Aguardando, processId, a.Id, Erro: a.Erro, Aviso: aviso),
        SituacaoEnvioCriacao.Falha => new(SituacaoParticipar.Falha, processId, a.Id, Erro: a.Erro, Aviso: aviso),
        SituacaoEnvioCriacao.Revisao => new(SituacaoParticipar.Revisao, processId, a.Id, Erro: a.Erro, Aviso: aviso),
        _ => new(SituacaoParticipar.Falha, processId, a.Id, Erro: "Participação cancelada.", Aviso: aviso),
    };
}
