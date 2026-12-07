using System.Text.Json.Nodes;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComprasMonitor.UnitTests;

/// <summary>Migração dos processos em andamento para o LicitaCore (F3): simulação, execução e histórico, sem rede.</summary>
public class MigracaoProcessosTests
{
    private static readonly DateTimeOffset Agora = new(2026, 12, 6, 15, 0, 0, TimeSpan.Zero);
    private static readonly AcompanhamentoOptions Ligado = AcompanhamentoOptions.Desligado with { Ativo = true };
    private const string Tenant = "12";
    private const string Cnpj = "76970326000103";
    private const string IdentidadeUlid = "01JABCDEFGHJKMNPQRSTVWXYZ0";

    private sealed class Cenario : IDisposable
    {
        public required TestDbContextFactory F { get; init; }
        public required StubHttpHandler Http { get; init; }
        public required LicitaCoreClient Criacao { get; init; }
        public required ClientesLicitaCore Clientes { get; init; }
        /// <summary>Corpos enviados, copiados na hora (o HttpContent é descartado depois do envio).</summary>
        public required List<(string Rota, string Corpo)> Corpos { get; init; }
        public required Guid AdminId { get; init; }
        public Guid CompanyId => F.CompanyId;

        public IEnumerable<JsonNode> CorposCriacao(bool simulacao) => Corpos
            .Where(c => c.Rota.EndsWith("/certames", StringComparison.Ordinal))
            .Select(c => JsonNode.Parse(c.Corpo)!)
            .Where(j => j["simulacao"]!.GetValue<bool>() == simulacao);

        public IEnumerable<JsonNode> CorposNovidades() => Corpos
            .Where(c => c.Rota.EndsWith("/novidades", StringComparison.Ordinal)).Select(c => JsonNode.Parse(c.Corpo)!);

        public void Dispose() => F.Dispose();
    }

    /// <summary>Faz o SaveChanges lançar quando a condição vale para o que está sendo gravado (falha de banco simulada).</summary>
    private sealed class FalhaAoGravar(Func<DbContext, bool> condicao) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } ctx && condicao(ctx))
                throw new DbUpdateException("falha simulada");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private static Cenario Montar(bool demo = false, params IInterceptor[] interceptors)
    {
        var companyId = Guid.NewGuid();
        var f = new TestDbContextFactory(companyId, null, interceptors);
        f.Db.Companies.Add(new Company { Id = companyId, Name = "Seger", Document = "12345678000195", DemoOfCompanyId = demo ? Guid.NewGuid() : null });
        var admin = new User { Id = Guid.NewGuid(), CompanyId = companyId, Name = "Oscar", Email = "oscar@seger.test", PasswordHash = "x" };
        f.Db.Users.Add(admin);
        f.Db.SaveChanges();

        var corpos = new List<(string, string)>();
        var http = new StubHttpHandler(req =>
        {
            var corpo = req.Content!.ReadAsStringAsync().Result;
            var rota = req.RequestUri!.AbsolutePath;
            corpos.Add((rota, corpo));
            if (rota.EndsWith("/novidades", StringComparison.Ordinal))
                return StubHttpHandler.Json("""{"status":"ok","evento":{"id":1}}""");
            if (JsonNode.Parse(corpo)!["simulacao"]!.GetValue<bool>())
                return StubHttpHandler.Json("""
                    {"success":true,"status":"simulated","simulacao":true,"existente":null,"conta":{"id":null,"criada":true},
                     "responsavel":{"seller_user_id":7,"assigned_to":7,"nome":"Bruno no LicitaCore","origem":"vendedor_processo"},
                     "possiveis_duplicatas":[{"titulo":"Pregão manual","oportunidade_public_id":"01JBBBBBBBBBBBBBBBBBBBBBBB","motivo":"mesmo_cnpj_e_edital"}],
                     "avisos":[]}
                    """);
            return StubHttpHandler.Json("""{"status":"created","oportunidade":{"id":900,"public_id":"01JAAAAAAAAAAAAAAAAAAAAAAA","url":"https://licitacore.test/o/900"}}""");
        });
        var clientes = ClientesLicitaCore.Criar(new HttpClient(http), "https://licitacore.test", "tok", "seg");
        return new Cenario { F = f, Http = http, Criacao = clientes.Criacao, Clientes = clientes, Corpos = corpos, AdminId = admin.Id };
    }

    private static Process Processo(Cenario c, string titulo, string? pncpId = null, MonitoringStatus status = MonitoringStatus.Participando,
        bool monitorando = true, string orgao = "MUNICIPIO DE COLORADO", int numero = 0, int ano = 0)
    {
        var p = new Process
        {
            Id = Guid.NewGuid(), CompanyId = c.CompanyId, Title = titulo, OrgaoNome = orgao, PncpId = pncpId, PncpUf = "PR",
            MonitoringStatus = status, MonitoringEnabled = monitorando, Numero = numero, Ano = ano, Origin = ProcessOrigin.Manual,
        };
        c.F.Db.Processes.Add(p);
        c.F.Db.SaveChanges();
        return p;
    }

    private static User Vendedor(Cenario c, Guid processId, string nome, DateTimeOffset em, AssignmentRole papel = AssignmentRole.Vendedor, string? identidade = null)
    {
        var u = new User
        {
            Id = Guid.NewGuid(), CompanyId = c.CompanyId, Name = nome, Email = $"{nome.ToLowerInvariant()}-{Guid.NewGuid():N}@seger.test",
            PasswordHash = "x", AuthcoreIdentityId = identidade,
        };
        c.F.Db.Users.Add(u);
        c.F.Db.ProcessAssignments.Add(new ProcessAssignment { Id = Guid.NewGuid(), ProcessId = processId, UserId = u.Id, Papel = papel, CreatedAt = em });
        c.F.Db.SaveChanges();
        return u;
    }

    private static MigracaoProcessos Migracao(AcompanhamentoOptions? opcoes = null) => new(opcoes ?? Ligado, NullLogger.Instance);

    private static Task<SimulacaoMigracao> SimularAsync(Cenario c) =>
        Migracao().SimularAsync(c.F.Db, c.CompanyId, Tenant, c.Criacao, TimeSpan.FromMinutes(1), default);

    private static Task<ResumoMigracao> ExecutarAsync(
        Cenario c, IReadOnlyCollection<Guid>? ignorar = null, AcompanhamentoOptions? opcoes = null, bool extracaoAtiva = false,
        IReadOnlyCollection<Guid>? exibidos = null) =>
        Migracao(opcoes).ExecutarAsync(c.F.Db, c.CompanyId, Tenant, c.AdminId, ignorar ?? [], c.Criacao, extracaoAtiva, Agora, TimeSpan.FromMinutes(1), default,
            exibidos);

    // ---- elegibilidade ----

    [Fact]
    public async Task Elegiveis_SoEmAndamentoComMonitoramentoLigado_DeQualquerOrigem()
    {
        using var c = Montar();
        var participando = Processo(c, "A participando", $"{Cnpj}-1-000001/2026");
        var interesse = Processo(c, "B interesse", $"{Cnpj}-1-000002/2026", MonitoringStatus.Interesse);
        var recurso = Processo(c, "C recurso", $"{Cnpj}-1-000003/2026", MonitoringStatus.Recurso);
        Processo(c, "D encerrado", $"{Cnpj}-1-000004/2026", MonitoringStatus.Encerrado);
        Processo(c, "E desligado", $"{Cnpj}-1-000005/2026", monitorando: false);
        var importado = Processo(c, "F importado", $"{Cnpj}-1-000006/2026");
        c.F.Db.Processes.Single(p => p.Id == importado.Id).Origin = ProcessOrigin.Agente;
        await c.F.Db.SaveChangesAsync();

        var s = await SimularAsync(c);

        Assert.Null(s.Erro);
        Assert.Equal(new[] { participando.Id, interesse.Id, recurso.Id, importado.Id }.Order(), s.Linhas.Select(l => l.ProcessId).Order());
    }

    [Fact]
    public async Task EmpresaDemo_NaoSimulaNemExecuta()
    {
        using var c = Montar(demo: true);
        Processo(c, "A", $"{Cnpj}-1-000001/2026");

        Assert.NotNull((await SimularAsync(c)).Erro);
        Assert.NotNull((await ExecutarAsync(c)).Erro);
        Assert.Empty(c.Http.Requests);
        Assert.Empty(c.F.Db.AcompanhamentosLicitaCore);
    }

    // ---- simulação ----

    [Fact]
    public async Task Simulacao_NaoGravaNada_ESemCnpjNaoChamaOLicitaCore()
    {
        using var c = Montar();
        var comCnpj = Processo(c, "A com CNPJ", $"{Cnpj}-1-000001/2026", numero: 12, ano: 2026);
        var semCnpj = Processo(c, "B sem CNPJ", orgao: "ORGAO SEM CNPJ");

        var s = await SimularAsync(c);

        var linhaCom = s.Linhas.Single(l => l.ProcessId == comCnpj.Id);
        Assert.Equal(SituacaoLinhaMigracao.Simulado, linhaCom.Situacao);
        Assert.Equal((Cnpj, ResolucaoCnpjOrgao.FontePncp), (linhaCom.Cnpj, linhaCom.CnpjFonte));
        Assert.Equal("12/2026", linhaCom.Edital);
        Assert.Equal("Bruno no LicitaCore", linhaCom.Simulacao!.ResponsavelNome);
        Assert.Single(linhaCom.Simulacao.Duplicatas);
        Assert.True(linhaCom.Simulacao.ContaCriada);

        var linhaSem = s.Linhas.Single(l => l.ProcessId == semCnpj.Id);
        Assert.Equal(SituacaoLinhaMigracao.RequerCnpj, linhaSem.Situacao);
        Assert.Null(linhaSem.Simulacao);

        // Uma chamada só (a do processo com CNPJ), em modo simulação e com motivo de migração.
        var corpo = Assert.Single(c.CorposCriacao(simulacao: true));
        Assert.Single(c.Http.Requests);
        Assert.Equal("migracao", corpo["origem"]!["motivo"]!.GetValue<string>());
        Assert.Equal(comCnpj.Id, corpo["origem"]!["processo_id"]!.GetValue<Guid>());

        Assert.False(c.F.Db.ChangeTracker.HasChanges());
        Assert.Empty(c.F.Db.AcompanhamentosLicitaCore);
        Assert.Empty(c.F.Db.NovidadesLicitaCore);
        Assert.Empty(c.F.Db.CnpjsOrgaosInformados);
        Assert.Empty(c.F.Db.ExtracoesEditais);
    }

    [Fact]
    public async Task Simulacao_FuncionaComAVariavelDesligada()
    {
        using var c = Montar();
        Processo(c, "A", $"{Cnpj}-1-000001/2026");

        var s = await Migracao(AcompanhamentoOptions.Desligado).SimularAsync(c.F.Db, c.CompanyId, Tenant, c.Criacao, TimeSpan.FromMinutes(1), default);

        Assert.Equal(SituacaoLinhaMigracao.Simulado, Assert.Single(s.Linhas).Situacao);
        Assert.Empty(c.F.Db.AcompanhamentosLicitaCore);
    }

    [Fact]
    public async Task Simulacao_RecusaDoLicitaCoreViraLinhaDeFalha_SemExcecao()
    {
        using var c = Montar();
        Processo(c, "A", $"{Cnpj}-1-000001/2026");
        var http = new StubHttpHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
        {
            Content = new StringContent("""{"error":{"code":"CNPJ_CONFLICT","message":"x"}}""", System.Text.Encoding.UTF8, "application/json"),
        });
        var cliente = ClientesLicitaCore.Criar(new HttpClient(http), "https://licitacore.test", "tok", "seg").Criacao;

        var s = await Migracao().SimularAsync(c.F.Db, c.CompanyId, Tenant, cliente, TimeSpan.FromMinutes(1), default);

        var linha = Assert.Single(s.Linhas);
        Assert.Equal(SituacaoLinhaMigracao.FalhaSimulacao, linha.Situacao);
        Assert.Equal("CNPJ_CONFLICT", linha.Simulacao!.Codigo);
        Assert.Empty(c.F.Db.AcompanhamentosLicitaCore);
    }

    // ---- responsável ----

    [Fact]
    public async Task Responsavel_EOPrimeiroVendedorDoProcesso()
    {
        using var c = Montar();
        var p = Processo(c, "A", $"{Cnpj}-1-000001/2026");
        Vendedor(c, p.Id, "Gerente", Agora.AddDays(-10), AssignmentRole.Gerente);
        var primeiro = Vendedor(c, p.Id, "Bruno", Agora.AddDays(-5), identidade: IdentidadeUlid);
        Vendedor(c, p.Id, "Carla", Agora.AddDays(-1));

        var s = await SimularAsync(c);
        var linha = Assert.Single(s.Linhas);
        Assert.Equal((MigracaoProcessos.OrigemVendedor, "Bruno", primeiro.Email), (linha.ResponsavelOrigem, linha.VendedorNome, linha.VendedorEmail));
        var simulado = Assert.Single(c.CorposCriacao(simulacao: true));
        Assert.Equal("vendedor_processo", simulado["responsavel"]!["origem"]!.GetValue<string>());
        Assert.Equal(primeiro.Email, simulado["responsavel"]!["email"]!.GetValue<string>());

        await ExecutarAsync(c);

        var a = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync();
        Assert.Equal((OrigemAcompanhamento.Migracao, "vendedor_processo", primeiro.Email, IdentidadeUlid, "Bruno", (Guid?)c.AdminId),
            (a.Origem, a.ResponsavelOrigem, a.ResponsavelEmail, a.ResponsavelIdentidade, a.ResponsavelNome, a.SolicitadoPorUserId));
        var real = Assert.Single(c.CorposCriacao(simulacao: false));
        Assert.Equal("vendedor_processo", real["responsavel"]!["origem"]!.GetValue<string>());
        Assert.Equal(primeiro.Email, real["responsavel"]!["email"]!.GetValue<string>());
        Assert.Equal(IdentidadeUlid, real["responsavel"]!["authcore_identity_id"]!.GetValue<string>());
        Assert.Equal("migracao", real["origem"]!["motivo"]!.GetValue<string>());
    }

    [Fact]
    public async Task Responsavel_SemVendedor_VaiComoNenhum()
    {
        using var c = Montar();
        var p = Processo(c, "A", $"{Cnpj}-1-000001/2026");
        Vendedor(c, p.Id, "Observadora", Agora, AssignmentRole.Observador);

        await ExecutarAsync(c);

        var a = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync();
        Assert.Equal(("nenhum", (string?)null), (a.ResponsavelOrigem, a.ResponsavelEmail));
        var real = Assert.Single(c.CorposCriacao(simulacao: false));
        Assert.Equal("nenhum", real["responsavel"]!["origem"]!.GetValue<string>());
    }

    // ---- execução ----

    [Fact]
    public async Task Execucao_SoComAVariavelLigada()
    {
        using var c = Montar();
        Processo(c, "A", $"{Cnpj}-1-000001/2026");

        var r = await ExecutarAsync(c, opcoes: AcompanhamentoOptions.Desligado);

        Assert.NotNull(r.Erro);
        Assert.Empty(c.F.Db.AcompanhamentosLicitaCore);
        Assert.Empty(c.Http.Requests);
    }

    [Fact]
    public async Task Execucao_CriaUmAcompanhamentoPorProcesso_ERepetidaNaoDuplica()
    {
        using var c = Montar();
        var a = Processo(c, "A", $"{Cnpj}-1-000001/2026");
        var b = Processo(c, "B", $"{Cnpj}-1-000002/2026");
        Processo(c, "Encerrado", $"{Cnpj}-1-000003/2026", MonitoringStatus.Encerrado);

        var r1 = await ExecutarAsync(c);

        Assert.Equal((2, 2, 0, 2), (r1.Elegiveis, r1.Criados, r1.JaAcompanhados, r1.Entregues));
        var acomps = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().ToListAsync();
        Assert.Equal(new[] { a.Id, b.Id }.Order(), acomps.Select(x => x.ProcessId).Order());
        Assert.All(acomps, x => Assert.Equal((OrigemAcompanhamento.Migracao, SituacaoEnvioCriacao.Entregue, 900L), (x.Origem, x.EnvioCriacao, x.RemotoOpportunityId!.Value)));
        Assert.Equal(2, c.CorposCriacao(simulacao: false).Count());

        var r2 = await ExecutarAsync(c);

        Assert.Equal((0, 2), (r2.Criados, r2.JaAcompanhados));
        Assert.Equal(2, await c.F.Db.AcompanhamentosLicitaCore.CountAsync());
        Assert.Equal(2, c.CorposCriacao(simulacao: false).Count());

        // Depois da execução a simulação mostra os dois como já acompanhados e não chama o LicitaCore.
        var antes = c.Http.Requests.Count;
        var s = await SimularAsync(c);
        Assert.All(s.Linhas, l => Assert.Equal(SituacaoLinhaMigracao.JaAcompanhado, l.Situacao));
        Assert.Equal(antes, c.Http.Requests.Count);
    }

    [Fact]
    public async Task Execucao_EncerradosNaoVao()
    {
        using var c = Montar();
        var encerrado = Processo(c, "Encerrado", $"{Cnpj}-1-000001/2026", MonitoringStatus.Encerrado);
        var desligado = Processo(c, "Desligado", $"{Cnpj}-1-000002/2026", monitorando: false);

        var r = await ExecutarAsync(c);

        Assert.Equal((0, 0), (r.Elegiveis, r.Criados));
        Assert.False(await c.F.Db.AcompanhamentosLicitaCore.AnyAsync(x => x.ProcessId == encerrado.Id || x.ProcessId == desligado.Id));
        Assert.Empty(c.Http.Requests);
    }

    [Fact]
    public async Task Execucao_ProcessoJaParticipado_NaoGanhaOutroAcompanhamento()
    {
        using var c = Montar();
        var p = Processo(c, "A", $"{Cnpj}-1-000001/2026");
        c.F.Db.AcompanhamentosLicitaCore.Add(new AcompanhamentoLicitaCore
        {
            Id = Guid.NewGuid(), CompanyId = c.CompanyId, ProcessId = p.Id, LocalTenantId = Tenant, Origem = OrigemAcompanhamento.Participar,
            ResponsavelOrigem = "solicitante", OrgaoChave = "x", OrgaoCnpj = Cnpj, EnvioCriacao = SituacaoEnvioCriacao.Entregue,
            CriadoEm = Agora.AddDays(-1), AtualizadoEm = Agora.AddDays(-1),
        });
        await c.F.Db.SaveChangesAsync();

        var r = await ExecutarAsync(c);

        Assert.Equal((0, 1), (r.Criados, r.JaAcompanhados));
        Assert.Equal(OrigemAcompanhamento.Participar, (await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync()).Origem);
        Assert.Empty(c.Http.Requests);
    }

    [Fact]
    public async Task Execucao_IgnoradosFicamDeFora()
    {
        using var c = Montar();
        var a = Processo(c, "A", $"{Cnpj}-1-000001/2026");
        var b = Processo(c, "B", $"{Cnpj}-1-000002/2026");

        var r = await ExecutarAsync(c, ignorar: [b.Id]);

        Assert.Equal((1, 1), (r.Criados, r.Ignorados));
        Assert.Equal(a.Id, (await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync()).ProcessId);
    }

    [Fact]
    public async Task Execucao_SemCnpj_FicaRequerCnpj_NaoEnvia_EInformarLibera()
    {
        using var c = Montar();
        var p = Processo(c, "Sem CNPJ", orgao: "ORGAO SEM CNPJ");

        var r = await ExecutarAsync(c);

        Assert.Equal((1, 1, 0), (r.Criados, r.RequerCnpj, r.Entregues));
        var a = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync();
        Assert.Equal((p.Id, SituacaoEnvioCriacao.RequerCnpj, (string?)null), (a.ProcessId, a.EnvioCriacao, a.OrgaoCnpj));
        Assert.Empty(c.Http.Requests);

        // O ciclo de fundo também não envia sem CNPJ.
        var ciclo = new CicloAcompanhamento(Ligado, NullLogger.Instance);
        await ciclo.ExecutarAsync(c.F.NovoContexto(), c.Clientes, Agora.AddMinutes(5), default);
        Assert.Empty(c.Http.Requests);

        // Informar o CNPJ (o mesmo caminho da tela Envios) libera, e o ciclo envia.
        var (ok, _, liberados) = await ResolucaoCnpjOrgao.InformarAsync(c.F.Db, c.CompanyId, c.AdminId, a.OrgaoChave, "ORGAO SEM CNPJ", "76.970.326/0001-03", Agora, default);
        Assert.True(ok);
        Assert.Equal(1, liberados);
        await ciclo.ExecutarAsync(c.F.NovoContexto(), c.Clientes, Agora.AddMinutes(10), default);
        var corpo = Assert.Single(c.CorposCriacao(simulacao: false));
        Assert.Equal(Cnpj, corpo["orgao"]!["cnpj"]!.GetValue<string>());
        Assert.Equal(SituacaoEnvioCriacao.Entregue, (await c.F.NovoContexto().AcompanhamentosLicitaCore.SingleAsync()).EnvioCriacao);
    }

    [Fact]
    public async Task Execucao_CnpjInformadoAntesParaOOrgao_EUsadoNaMigracao()
    {
        using var c = Montar();
        var p = Processo(c, "Sem PNCP", orgao: "ORGAO INFORMADO");
        var contexto = await MontagemCertame.CarregarContextoAsync(c.F.Db, p.Id, null, default);
        await ResolucaoCnpjOrgao.InformarAsync(c.F.Db, c.CompanyId, c.AdminId, ResolucaoCnpjOrgao.ChaveOrgaoDe(contexto!), "ORGAO INFORMADO", Cnpj, Agora, default);

        var s = await SimularAsync(c);
        Assert.Equal((Cnpj, ResolucaoCnpjOrgao.FonteInformado), (Assert.Single(s.Linhas).Cnpj, s.Linhas[0].CnpjFonte));

        var r = await ExecutarAsync(c);
        Assert.Equal(1, r.Entregues);
    }

    // ---- isolamento ----

    [Fact]
    public async Task Isolamento_UmaEmpresaNaoVeNemMigraProcessosDeOutra()
    {
        using var c = Montar();
        var nossa = Processo(c, "Nosso", $"{Cnpj}-1-000001/2026");

        var outraId = Guid.NewGuid();
        using (var outra = c.F.NovoContexto(outraId))
        {
            outra.Companies.Add(new Company { Id = outraId, Name = "Outra", Document = "98765432000198" });
            outra.Processes.Add(new Process
            {
                Id = Guid.NewGuid(), CompanyId = outraId, Title = "Da outra", OrgaoNome = "ORGAO", PncpId = $"{Cnpj}-1-000009/2026",
                MonitoringStatus = MonitoringStatus.Participando, MonitoringEnabled = true,
            });
            await outra.SaveChangesAsync();
        }

        var s = await SimularAsync(c);
        Assert.Equal(nossa.Id, Assert.Single(s.Linhas).ProcessId);

        var r = await ExecutarAsync(c);
        Assert.Equal((1, 1), (r.Elegiveis, r.Criados));
        var todos = await c.F.Db.AcompanhamentosLicitaCore.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        var unico = Assert.Single(todos);
        Assert.Equal((c.CompanyId, nossa.Id), (unico.CompanyId, unico.ProcessId));
        Assert.All(c.CorposCriacao(simulacao: false), j => Assert.Equal(c.CompanyId, j["origem"]!["empresa_id"]!.GetValue<Guid>()));

        // A outra empresa, no próprio contexto, só vê o seu processo e nenhum acompanhamento.
        using var ctxOutra = c.F.NovoContexto(outraId);
        Assert.Empty(ctxOutra.AcompanhamentosLicitaCore);
        Assert.Single(ctxOutra.Processes);
    }

    // ---- histórico importado ----

    [Fact]
    public async Task Historico_PrimeiraDeteccaoDepoisDaMigracao_SaiComoImportado()
    {
        using var c = Montar();
        var p = Processo(c, "A", $"{Cnpj}-1-000001/2026");
        // Coletados depois do instante da migração, para provar que é a regra da migração (e não a data de coleta) que marca.
        c.F.Db.Informativos.Add(new Informativo
        {
            Id = Guid.NewGuid(), ProcessId = p.Id, Tipo = ConnectorProcessSyncService.TipoEsclarecimento, Mensagem = "Qual o prazo?", Resposta = "30 dias",
            ContentHash = Guid.NewGuid().ToString("N"), DataHoraInclusao = Agora.UtcDateTime, CollectedAt = Agora.AddMinutes(30),
        });
        c.F.Db.ProcessDocuments.Add(new ProcessDocument
        {
            Id = Guid.NewGuid(), ProcessId = p.Id, Nome = "Edital.pdf", Url = "https://portal.test/edital.pdf",
            FirstSeenAt = Agora.AddMinutes(30), LastSeenAt = Agora.AddMinutes(30),
        });
        await c.F.Db.SaveChangesAsync();

        await ExecutarAsync(c);
        Assert.Equal(SituacaoEnvioCriacao.Entregue, (await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync()).EnvioCriacao);

        var ciclo = new CicloAcompanhamento(Ligado, NullLogger.Instance);
        await ciclo.ExecutarAsync(c.F.NovoContexto(), c.Clientes, Agora.AddHours(1), default);

        var novidades = await c.F.NovoContexto().NovidadesLicitaCore.AsNoTracking().ToListAsync();
        var historico = novidades.Where(n => n.Tipo is "esclarecimento" or "documento").ToList();
        Assert.Equal(2, historico.Count);
        Assert.All(historico, n => Assert.True(n.Importada));
        Assert.All(historico, n => Assert.Equal(SituacaoNovidade.Entregue, n.Situacao));
        var enviados = c.CorposNovidades().Where(j => j["novidade"]!["tipo"]!.GetValue<string>() is "esclarecimento" or "documento").ToList();
        Assert.Equal(2, enviados.Count);
        Assert.All(enviados, j => Assert.True(j["novidade"]!["importada"]!.GetValue<bool>()));
    }

    // ---- isolamento de falha (revisão A1) ----

    [Fact]
    public async Task Execucao_FalhaAoGravarUmProcesso_NaoParaOsDemais_ENaoContaComoJaAcompanhado()
    {
        Guid? alvo = null;
        using var c = Montar(false, new FalhaAoGravar(ctx => ctx.ChangeTracker.Entries<AcompanhamentoLicitaCore>()
            .Any(e => e.State == EntityState.Added && e.Entity.ProcessId == alvo)));
        var a = Processo(c, "A", $"{Cnpj}-1-000001/2026");
        var b = Processo(c, "B", $"{Cnpj}-1-000002/2026");
        var d = Processo(c, "C", $"{Cnpj}-1-000003/2026");
        alvo = b.Id;

        var r = await ExecutarAsync(c);

        Assert.Equal((3, 2, 0, 1, 2), (r.Elegiveis, r.Criados, r.JaAcompanhados, r.FalhasGravacao, r.Entregues));
        var processos = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().Select(x => x.ProcessId).ToListAsync();
        Assert.Equal(new[] { a.Id, d.Id }.Order(), processos.Order());

        // Resolvida a falha, a próxima execução cria só o que faltou.
        alvo = null;
        var r2 = await ExecutarAsync(c);
        Assert.Equal((1, 2, 0), (r2.Criados, r2.JaAcompanhados, r2.FalhasGravacao));
    }

    [Fact]
    public async Task Execucao_ExtracaoQueLanca_NaoParaOsDemais_EOAcompanhamentoContinuaValendo()
    {
        var oppId = Guid.NewGuid();
        using var c = Montar(false, new FalhaAoGravar(ctx => ctx.ChangeTracker.Entries<ExtracaoEdital>()
            .Any(e => e.State == EntityState.Added && e.Entity.OpportunityId == oppId)));
        c.F.Db.Opportunities.Add(new Opportunity
        {
            Id = oppId, Portal = "fieb", Connector = "teste", ExternalId = "fieb-1", Title = "Sem CNPJ", BuyerEntity = "SENAI BA",
            CapturedAt = Agora, FirstSeenAt = Agora, LastSeenAt = Agora, UpdatedAt = Agora,
        });
        var semCnpj = Processo(c, "A sem CNPJ", orgao: "SENAI BA");
        c.F.Db.ProcessSources.Add(new ProcessSource
        {
            Id = Guid.NewGuid(), ProcessId = semCnpj.Id, CompanyId = c.CompanyId, Portal = "fieb", Connector = "teste", ExternalProcessId = "fieb-1", CreatedAt = Agora,
        });
        await c.F.Db.SaveChangesAsync();
        var comCnpj = Processo(c, "B com CNPJ", $"{Cnpj}-1-000001/2026");

        var r = await ExecutarAsync(c, extracaoAtiva: true);

        Assert.Equal((2, 0, 0, 1, 1), (r.Criados, r.JaAcompanhados, r.FalhasGravacao, r.RequerCnpj, r.Entregues));
        var acomps = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().ToListAsync();
        var requer = acomps.Single(x => x.ProcessId == semCnpj.Id);
        Assert.Equal((SituacaoEnvioCriacao.RequerCnpj, (Guid?)oppId, (DateTimeOffset?)null), (requer.EnvioCriacao, requer.OpportunityId, requer.ExtracaoSolicitadaEm));
        Assert.Equal(SituacaoEnvioCriacao.Entregue, acomps.Single(x => x.ProcessId == comCnpj.Id).EnvioCriacao);
        Assert.Empty(c.F.Db.ExtracoesEditais);
    }

    // ---- sugestões da revisão ----

    [Fact]
    public async Task Simulacao_TetoDeTempo_LinhasNaoSimuladas_SemChamada()
    {
        using var c = Montar();
        Processo(c, "A", $"{Cnpj}-1-000001/2026");
        Processo(c, "B sem CNPJ", orgao: "ORGAO SEM CNPJ");

        var s = await Migracao().SimularAsync(c.F.Db, c.CompanyId, Tenant, c.Criacao, TimeSpan.Zero, default);

        Assert.True(s.TempoEsgotado);
        Assert.Equal(SituacaoLinhaMigracao.NaoSimulado, s.Linhas.Single(l => l.Titulo == "A").Situacao);
        Assert.Equal(SituacaoLinhaMigracao.RequerCnpj, s.Linhas.Single(l => l.Titulo == "B sem CNPJ").Situacao);
        Assert.Empty(c.Http.Requests);
    }

    [Fact]
    public async Task Execucao_SoMigraOsProcessosExibidosNaSimulacao()
    {
        using var c = Montar();
        var visto = Processo(c, "A", $"{Cnpj}-1-000001/2026");
        Processo(c, "B entrou depois", $"{Cnpj}-1-000002/2026");

        var r = await ExecutarAsync(c, exibidos: [visto.Id, Guid.NewGuid()]);

        Assert.Equal((1, 1), (r.Criados, r.ForaDaSimulacao));
        Assert.Equal(visto.Id, (await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync()).ProcessId);
    }

    [Fact]
    public async Task Simulacao_AcompanhamentoEncerrado_MostraEstadoEMotivo()
    {
        using var c = Montar();
        var p = Processo(c, "A", $"{Cnpj}-1-000001/2026");
        c.F.Db.AcompanhamentosLicitaCore.Add(new AcompanhamentoLicitaCore
        {
            Id = Guid.NewGuid(), CompanyId = c.CompanyId, ProcessId = p.Id, LocalTenantId = Tenant, Origem = OrigemAcompanhamento.Participar,
            ResponsavelOrigem = "solicitante", OrgaoChave = "x", EnvioCriacao = SituacaoEnvioCriacao.Cancelado,
            Estado = EstadoAcompanhamento.Encerrado, MotivoEncerramento = "desfeito", CriadoEm = Agora.AddDays(-1), AtualizadoEm = Agora.AddDays(-1),
        });
        await c.F.Db.SaveChangesAsync();

        var linha = Assert.Single((await SimularAsync(c)).Linhas);

        Assert.Equal((SituacaoLinhaMigracao.JaAcompanhado, (EstadoAcompanhamento?)EstadoAcompanhamento.Encerrado, "desfeito"),
            (linha.Situacao, linha.EstadoExistente, linha.MotivoEncerramentoExistente));
        Assert.Empty(c.Http.Requests);
    }
}
