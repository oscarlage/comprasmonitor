using ComprasMonitor.Collector.Alerting;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class AlertEngineTests
{
    private static async Task<(Guid ProcessId, Guid VendedorId)> SeedAsync(
        TestDbContextFactory factory, bool comRegraMencao = true, bool comRegraPalavraChave = false, string[]? keywords = null)
    {
        var companyId = factory.CompanyId;
        var processId = Guid.NewGuid();
        var vendedorId = Guid.NewGuid();

        factory.Db.Companies.Add(new Company
        {
            Id = companyId, Name = "SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A.", Document = "04287754000125",
        });
        factory.Db.Users.Add(new User { Id = vendedorId, CompanyId = companyId, Name = "Vendedor", Email = "vendedor@teste.com", PasswordHash = "x" });
        factory.Db.Processes.Add(new Process { Id = processId, CompanyId = companyId, ComprasGovId = "92791905000192026", MonitoredKeywords = keywords ?? [] });
        factory.Db.ProcessAssignments.Add(new ProcessAssignment { Id = Guid.NewGuid(), ProcessId = processId, UserId = vendedorId, Papel = AssignmentRole.Vendedor });
        factory.Db.NotificationChannels.Add(new NotificationChannel
        {
            Id = Guid.NewGuid(), UserId = vendedorId, Tipo = NotificationChannelType.Sistema,
            Endereco = "", Verificado = true, Ativo = true,
        });
        if (comRegraMencao)
        {
            factory.Db.AlertRules.Add(new AlertRule
            {
                Id = Guid.NewGuid(), CompanyId = companyId, Evento = "mencao_empresa", Severidade = AlertSeverity.Critico,
                NotificarVendedor = true, NotificarGerente = true, Canais = ["sistema"], IgnoraSilencio = true, Ativo = true,
            });
        }
        if (comRegraPalavraChave)
        {
            factory.Db.AlertRules.Add(new AlertRule
            {
                Id = Guid.NewGuid(), CompanyId = companyId, Evento = "palavra_chave_processo", Severidade = AlertSeverity.Medio,
                NotificarVendedor = true, NotificarGerente = false, Canais = ["sistema"], IgnoraSilencio = false, Ativo = true,
            });
        }
        await factory.Db.SaveChangesAsync();
        return (processId, vendedorId);
    }

    private static Message NovaMensagem(Guid processId, string texto) => new()
    {
        Id = Guid.NewGuid(), ProcessId = processId, ChaveMensagemOrigem = Guid.NewGuid(),
        Texto = texto, DataHoraPortal = DateTime.UtcNow, CollectedAt = DateTimeOffset.UtcNow,
    };

    private static Informativo NovoInformativo(Guid processId, string mensagem) => new()
    {
        Id = Guid.NewGuid(), ProcessId = processId, Mensagem = mensagem,
        DataHoraInclusao = DateTime.UtcNow, ContentHash = Guid.NewGuid().ToString("N"), CollectedAt = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task PalavraChaveNoChat_CriaAlertaEEntrega()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, vendedorId) = await SeedAsync(f, comRegraMencao: false, comRegraPalavraChave: true, keywords: ["Concorrente Ltda"]);
        var mensagem = NovaMensagem(processId, "A empresa Concorrente Ltda apresentou recurso.");
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);

        var alert = await f.Db.Alerts.SingleAsync();
        Assert.Equal("palavra_chave_processo", alert.Evento);
        Assert.Equal("message", alert.OrigemTipo);
        var entrega = await f.Db.AlertDeliveries.SingleAsync();
        Assert.Equal(vendedorId, entrega.UserId);
    }

    [Fact]
    public async Task PalavraChaveNoInformativo_CriaAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, _) = await SeedAsync(f, comRegraMencao: false, comRegraPalavraChave: true, keywords: ["Concorrente Ltda"]);
        var informativo = NovoInformativo(processId, "Esclarecimento sobre proposta da Concorrente Ltda.");
        f.Db.Informativos.Add(informativo);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovosInformativosAsync(f.Db, f.CompanyId, processId, [informativo]);

        var alert = await f.Db.Alerts.SingleAsync();
        Assert.Equal("palavra_chave_processo", alert.Evento);
        Assert.Equal("informativo", alert.OrigemTipo);
    }

    [Fact]
    public async Task MesmoInformativoProcessadoDeNovo_NaoDuplicaAlertaDePalavraChave()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, _) = await SeedAsync(f, comRegraMencao: false, comRegraPalavraChave: true, keywords: ["recurso"]);
        var informativo = NovoInformativo(processId, "Foi apresentado recurso contra a decisão.");
        f.Db.Informativos.Add(informativo);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovosInformativosAsync(f.Db, f.CompanyId, processId, [informativo]);
        await AlertEngine.EvaluateNovosInformativosAsync(f.Db, f.CompanyId, processId, [informativo]);

        Assert.Single(await f.Db.Alerts.ToListAsync());
    }

    [Fact]
    public async Task ItemAlterado_CriaAlertaMudancaFase()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, vendedorId) = await SeedAsync(f, comRegraMencao: false);
        f.Db.AlertRules.Add(new AlertRule
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId, Evento = "mudanca_fase", Severidade = AlertSeverity.Alto,
            NotificarVendedor = true, NotificarGerente = false, Canais = ["sistema"], IgnoraSilencio = false, Ativo = true,
        });
        var item = new ProcessItem
        {
            Id = Guid.NewGuid(), ProcessId = processId, Numero = 1, Tipo = "I", Identificador = "1",
            Situacao = "2", Fase = "H", ContentHash = "hash-novo", ParserVersion = "1", CollectedAt = DateTimeOffset.UtcNow,
        };
        f.Db.ProcessItems.Add(item);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateItensAlteradosAsync(f.Db, f.CompanyId, processId, [item]);

        var alert = await f.Db.Alerts.SingleAsync();
        Assert.Equal("mudanca_fase", alert.Evento);
        Assert.Equal("item", alert.OrigemTipo);
        var entrega = await f.Db.AlertDeliveries.SingleAsync();
        Assert.Equal(vendedorId, entrega.UserId);
    }

    [Fact]
    public async Task MesmoItemProcessadoDeNovoComMesmoContentHash_NaoDuplicaAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, _) = await SeedAsync(f, comRegraMencao: false);
        f.Db.AlertRules.Add(new AlertRule
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId, Evento = "mudanca_fase", Severidade = AlertSeverity.Alto,
            NotificarVendedor = true, NotificarGerente = false, Canais = ["sistema"], IgnoraSilencio = false, Ativo = true,
        });
        var item = new ProcessItem
        {
            Id = Guid.NewGuid(), ProcessId = processId, Numero = 1, Tipo = "I", Identificador = "1",
            Situacao = "2", Fase = "H", ContentHash = "hash-novo", ParserVersion = "1", CollectedAt = DateTimeOffset.UtcNow,
        };
        f.Db.ProcessItems.Add(item);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateItensAlteradosAsync(f.Db, f.CompanyId, processId, [item]);
        await AlertEngine.EvaluateItensAlteradosAsync(f.Db, f.CompanyId, processId, [item]);

        Assert.Single(await f.Db.Alerts.ToListAsync());
    }

    [Fact]
    public async Task SemPalavraChaveCadastrada_NaoCriaAlertaDePalavraChave()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, _) = await SeedAsync(f, comRegraMencao: false, comRegraPalavraChave: true, keywords: []);
        var mensagem = NovaMensagem(processId, "A empresa Concorrente Ltda apresentou recurso.");
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);

        Assert.Empty(await f.Db.Alerts.ToListAsync());
    }

    [Fact]
    public async Task MencaoNoTexto_CriaAlertaCriticoEEntregaNoCanalSistema()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, vendedorId) = await SeedAsync(f);
        var mensagem = NovaMensagem(processId, "Solicitamos manifestação da empresa SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A.");
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);

        var alert = await f.Db.Alerts.SingleAsync();
        Assert.Equal("mencao_empresa", alert.Evento);
        Assert.Equal(AlertSeverity.Critico, alert.Severidade);
        var entrega = await f.Db.AlertDeliveries.SingleAsync();
        Assert.Equal(vendedorId, entrega.UserId);
        Assert.Equal(NotificationChannelType.Sistema, entrega.TipoCanal);
        Assert.Equal(AlertDeliveryStatus.Pendente, entrega.Status);
    }

    [Fact]
    public async Task MesmaMensagemProcessadaDeNovo_NaoDuplicaAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, _) = await SeedAsync(f);
        var mensagem = NovaMensagem(processId, "A empresa SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A. foi convocada.");
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);
        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);

        Assert.Single(await f.Db.Alerts.ToListAsync());
    }

    [Fact]
    public async Task SemRegraAtiva_NaoCriaAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, _) = await SeedAsync(f, comRegraMencao: false);
        var mensagem = NovaMensagem(processId, "A empresa SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A. foi convocada.");
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);

        Assert.Empty(await f.Db.Alerts.ToListAsync());
    }

    [Fact]
    public async Task MensagemSemMencao_NaoCriaAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, _) = await SeedAsync(f);
        var mensagem = NovaMensagem(processId, "A sessão foi encerrada às 18h.");
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);

        Assert.Empty(await f.Db.Alerts.ToListAsync());
    }

    private static async Task<(Opportunity Oportunidade, Guid GerenteId)> SeedOportunidadeAsync(TestDbContextFactory f)
    {
        var (_, _) = await SeedAsync(f, comRegraMencao: false);
        var gerenteId = Guid.NewGuid();
        f.Db.Users.Add(new User { Id = gerenteId, CompanyId = f.CompanyId, Name = "Gerente", Email = "gerente@teste.com", PasswordHash = "x", GerenteComercial = true });
        f.Db.NotificationChannels.Add(new NotificationChannel
        {
            Id = Guid.NewGuid(), UserId = gerenteId, Tipo = NotificationChannelType.Sistema, Endereco = "", Verificado = true, Ativo = true,
        });
        f.Db.AlertRules.Add(new AlertRule
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId, Evento = "oportunidade_relevante", Severidade = AlertSeverity.Alto,
            NotificarVendedor = true, NotificarGerente = true, Canais = ["sistema"], IgnoraSilencio = false, Ativo = true,
        });
        var agora = DateTimeOffset.UtcNow;
        var oportunidade = new Opportunity
        {
            Id = Guid.NewGuid(), Portal = "fieb", Connector = "fieb.processos", SourceType = OpportunitySourceType.Processo,
            ExternalId = "PRC1", ProcessNumber = "PRC1", Object = "Aquisição de Access Point", RelevanceScore = 50, ProposalEndAt = agora.AddDays(5),
            RelevanceLevel = RelevanceLevel.Analisar, CapturedAt = agora, FirstSeenAt = agora, LastSeenAt = agora, UpdatedAt = agora,
        };
        f.Db.Opportunities.Add(oportunidade);
        await f.Db.SaveChangesAsync();
        return (oportunidade, gerenteId);
    }

    [Fact]
    public async Task OportunidadeRelevante_CriaAlertaSemProcessoEEntregaAoGerente()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (oportunidade, gerenteId) = await SeedOportunidadeAsync(f);

        await AlertEngine.EvaluateOportunidadesRelevantesAsync(f.Db, f.CompanyId, [oportunidade]);

        var alert = await f.Db.Alerts.SingleAsync();
        Assert.Equal("oportunidade_relevante", alert.Evento);
        Assert.Null(alert.ProcessId);
        Assert.Null(alert.OpportunityId);
        Assert.Equal("opportunity_batch", alert.OrigemTipo);
        Assert.Equal("1 oportunidade forte encontrada", alert.Titulo);
        var entrega = await f.Db.AlertDeliveries.SingleAsync();
        Assert.Equal(gerenteId, entrega.UserId);
    }

    [Fact]
    public async Task MesmaOportunidadeAvaliadaDeNovo_NaoDuplicaAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (oportunidade, _) = await SeedOportunidadeAsync(f);

        await AlertEngine.EvaluateOportunidadesRelevantesAsync(f.Db, f.CompanyId, [oportunidade]);
        await AlertEngine.EvaluateOportunidadesRelevantesAsync(f.Db, f.CompanyId, [oportunidade]);

        Assert.Single(await f.Db.Alerts.ToListAsync());
    }

    [Fact]
    public async Task OportunidadeComPrazoPassadoOuSemData_NaoAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (oportunidade, _) = await SeedOportunidadeAsync(f);
        var passada = oportunidade.ProposalEndAt!.Value.AddDays(-30);

        oportunidade.ProposalEndAt = passada;
        await AlertEngine.EvaluateOportunidadesRelevantesAsync(f.Db, f.CompanyId, [oportunidade]);
        oportunidade.ProposalEndAt = null;
        await AlertEngine.EvaluateOportunidadesRelevantesAsync(f.Db, f.CompanyId, [oportunidade]);

        Assert.Empty(await f.Db.Alerts.ToListAsync());
    }

    [Fact]
    public async Task OportunidadeJaAdicionadaAosProcessos_NaoAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (oportunidade, _) = await SeedOportunidadeAsync(f);
        var processId = await f.Db.Processes.Select(p => p.Id).FirstAsync();
        f.Db.ProcessSources.Add(new ProcessSource
        {
            Id = Guid.NewGuid(), ProcessId = processId, CompanyId = f.CompanyId, Portal = "fieb", Connector = "fieb.processos",
            ExternalProcessId = "PRC1", CreatedAt = DateTimeOffset.UtcNow,
        });
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateOportunidadesRelevantesAsync(f.Db, f.CompanyId, [oportunidade]);

        Assert.Empty(await f.Db.Alerts.ToListAsync());
    }

    [Fact]
    public async Task VariasOportunidadesNaMesmaColeta_GeramUmAlertaUnico()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (oportunidade, _) = await SeedOportunidadeAsync(f);
        var outra = new Opportunity
        {
            Id = Guid.NewGuid(), Portal = "fieb", Connector = "fieb.processos", SourceType = OpportunitySourceType.Processo,
            ExternalId = "PRC2", ProcessNumber = "PRC2", Object = "Switch PoE", RelevanceScore = 90, ProposalEndAt = oportunidade.ProposalEndAt,
            RelevanceLevel = RelevanceLevel.MuitoAlta, CapturedAt = oportunidade.CapturedAt, FirstSeenAt = oportunidade.FirstSeenAt,
            LastSeenAt = oportunidade.LastSeenAt, UpdatedAt = oportunidade.UpdatedAt,
        };
        f.Db.Opportunities.Add(outra);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateOportunidadesRelevantesAsync(f.Db, f.CompanyId, [oportunidade, outra]);

        var alert = await f.Db.Alerts.SingleAsync();
        Assert.Equal("2 oportunidades fortes encontradas", alert.Titulo);
        Assert.StartsWith("• 90% — FIEB PRC2", alert.Corpo);
        Assert.Single(await f.Db.AlertDeliveries.ToListAsync());
    }

    [Fact]
    public async Task OportunidadeJaDecidida_NaoAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (oportunidade, _) = await SeedOportunidadeAsync(f);
        f.Db.OpportunityDecisions.Add(new OpportunityDecision
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId, OpportunityId = oportunidade.Id,
            Decision = OpportunityDecisionType.NaoParticipar, DecidedAt = DateTimeOffset.UtcNow,
        });
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateOportunidadesRelevantesAsync(f.Db, f.CompanyId, [oportunidade]);

        Assert.Empty(await f.Db.Alerts.ToListAsync());
    }

    [Fact]
    public async Task OportunidadeEmAnalise_SaiDaFilaDePendentes_ENaoGeraAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (oportunidade, _) = await SeedOportunidadeAsync(f);
        Assert.Contains(oportunidade.Id, await f.Db.Opportunities.Pendentes(f.Db, DateTimeOffset.UtcNow).Select(o => o.Id).ToListAsync());

        f.Db.OpportunityDecisions.Add(new OpportunityDecision
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId, OpportunityId = oportunidade.Id,
            Decision = OpportunityDecisionType.EmAnalise, DecidedAt = DateTimeOffset.UtcNow,
        });
        await f.Db.SaveChangesAsync();

        Assert.Empty(await f.Db.Opportunities.Pendentes(f.Db, DateTimeOffset.UtcNow).ToListAsync());
        await AlertEngine.EvaluateOportunidadesRelevantesAsync(f.Db, f.CompanyId, [oportunidade]);
        Assert.Empty(await f.Db.Alerts.ToListAsync());
    }
}
