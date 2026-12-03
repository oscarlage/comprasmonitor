using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Extracao;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComprasMonitor.UnitTests;

/// <summary>Participar -> Oportunidade no LicitaCore (F2): sem rede, com StubHttpHandler e um adicionador falso.</summary>
public class ParticiparLicitaCoreTests
{
    private const string PncpComCnpj = "76970326000103-1-000123/2026";
    private const string IdentidadeUlid = "01JABCDEFGHJKMNPQRSTVWXYZ0";

    internal sealed class Fabrica(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>Faz o que o OportunidadeAdicionar faz, mínimo: cria processo + fonte uma única vez por oportunidade.</summary>
    internal sealed class AdicionadorFalso(ComprasMonitorDbContext db) : IOportunidadeAdicionar
    {
        public async Task<OportunidadeAdicionar.Resultado?> AdicionarAsync(Guid opportunityId, CancellationToken ct, bool consultarPncp = true)
        {
            var o = await db.Opportunities.FirstOrDefaultAsync(x => x.Id == opportunityId, ct);
            if (o is null) return null;
            var fonte = await db.ProcessSources.FirstOrDefaultAsync(s => s.Portal == o.Portal && s.ExternalProcessId == o.ExternalId, ct);
            if (fonte is not null) return new(fonte.ProcessId, null);
            var p = new Process { Id = Guid.NewGuid(), CompanyId = o.CompanyIdOuPadrao(db), Title = o.Title, OrgaoNome = o.BuyerEntity, MonitoringEnabled = true };
            db.Processes.Add(p);
            db.ProcessSources.Add(new ProcessSource
            {
                Id = Guid.NewGuid(), ProcessId = p.Id, CompanyId = p.CompanyId, Portal = o.Portal, Connector = o.Connector,
                ExternalProcessId = o.ExternalId, CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(ct);
            return new(p.Id, null);
        }
    }

    internal sealed class Cenario : IDisposable
    {
        public required TestDbContextFactory F { get; init; }
        public required StubHttpHandler Http { get; init; }
        public required OportunidadeParticipar Participar { get; init; }
        public required Guid UserId { get; init; }
        public required Guid OppId { get; init; }
        /// <summary>Corpos enviados, copiados na hora: o HttpContent é descartado depois do envio.</summary>
        public required List<string> Corpos { get; init; }
        public Guid CompanyId => F.CompanyId;
        public void Dispose() => F.Dispose();
    }

    internal static ExtracaoOptions ExtracaoDeTeste(bool configurado = true) => Extracao(configurado);

    private static ExtracaoOptions Extracao(bool configurado = true) => new(
        Ativa: false, Concorrencia: 1, TamanhoMaximoBytes: 1, DescompactadoMaximoBytes: 1, MaxArquivosPorEdital: 1, MaxPaginasPdf: 1,
        TimeoutDownload: TimeSpan.FromSeconds(1), TimeoutLeitura: TimeSpan.FromSeconds(1), MaxTentativas: 3, LoteEnfileiramento: 1,
        PastaTemporaria: "tmp", LicitaCoreUrl: configurado ? "https://licitacore.test" : null, LicitaCoreToken: configurado ? "tok" : null,
        LicitaCoreSegredo: configurado ? "seg" : null);

    internal static Cenario Montar(
        Func<HttpRequestMessage, HttpResponseMessage>? resposta = null, bool ativo = true, bool comLicitaCore = true,
        bool demo = false, string externalId = PncpComCnpj, Guid? companyId = null, string? buyer = "MUNICIPIO DE COLORADO")
    {
        var companyIdFinal = companyId ?? Guid.NewGuid();
        var f = new TestDbContextFactory(companyIdFinal);
        f.Db.Companies.Add(new Company { Id = companyIdFinal, Name = "Seger", Document = "12345678000195", DemoOfCompanyId = demo ? Guid.NewGuid() : null });
        var user = new User { Id = Guid.NewGuid(), CompanyId = companyIdFinal, Name = "Ana", Email = "ana@seger.test", PasswordHash = "x", AuthcoreIdentityId = IdentidadeUlid };
        f.Db.Users.Add(user);
        if (comLicitaCore)
            f.Db.AssinaturasEmpresas.Add(new AssinaturaEmpresa
            {
                CompanyId = companyIdFinal, GlobalTenantId = "g", Status = "active", ProdutosVinculadosJson = """[{"sistema":"licitacore","local_tenant_id":"12"}]""",
            });
        var opp = new Opportunity
        {
            Id = Guid.NewGuid(), Portal = externalId == PncpComCnpj ? PortalIds.Pncp : PortalIds.ComprasGov, Connector = "teste", ExternalId = externalId,
            Title = "Pregão 1/2026", Object = "Notebooks", BuyerEntity = buyer, Uf = "PR", SessionAt = DateTimeOffset.UtcNow.AddDays(10),
            CapturedAt = DateTimeOffset.UtcNow, FirstSeenAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
        };
        f.Db.Opportunities.Add(opp);
        f.Db.SaveChanges();

        var corpos = new List<string>();
        var padrao = new Func<HttpRequestMessage, HttpResponseMessage>(_ => StubHttpHandler.Json(
            """{"status":"created","oportunidade":{"id":900,"public_id":"01JAAAAAAAAAAAAAAAAAAAAAAA","url":"https://licitacore.test/o/900"}}"""));
        var http = new StubHttpHandler(req =>
        {
            corpos.Add(req.Content!.ReadAsStringAsync().Result);
            return (resposta ?? padrao)(req);
        });
        var participar = new OportunidadeParticipar(
            f.Db, new FixedCurrentCompanyAccessor(companyIdFinal), new AdicionadorFalso(f.Db),
            ativo ? AcompanhamentoOptions.Desligado with { Ativo = true } : AcompanhamentoOptions.Desligado,
            Extracao(), new Fabrica(http), NullLogger<OportunidadeParticipar>.Instance);
        return new Cenario { F = f, Http = http, Participar = participar, UserId = user.Id, OppId = opp.Id, Corpos = corpos };
    }

    private static HttpResponseMessage Erro(HttpStatusCode status, string codigo) =>
        new(status) { Content = new StringContent($$$"""{"error":{"code":"{{{codigo}}}","message":"x"}}""", Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Participar_EnviaPostAssinado_ComEmpresaProcessoEResponsavel()
    {
        using var c = Montar();
        var r = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);

        Assert.Equal(SituacaoParticipar.Entregue, r.Situacao);
        var req = Assert.Single(c.Http.Requests);
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        Assert.True(req.Headers.Contains("X-Signature"));
        Assert.True(req.Headers.Contains("Idempotency-Key"));
        var corpo = JsonNode.Parse(Assert.Single(c.Corpos))!;
        Assert.Equal(c.CompanyId, corpo["origem"]!["empresa_id"]!.GetValue<Guid>());
        Assert.Equal(r.ProcessId, corpo["origem"]!["processo_id"]!.GetValue<Guid>());
        Assert.Equal("ana@seger.test", corpo["responsavel"]!["email"]!.GetValue<string>());
        Assert.Equal(IdentidadeUlid, corpo["responsavel"]!["authcore_identity_id"]!.GetValue<string>());
        var a = await c.F.Db.AcompanhamentosLicitaCore.SingleAsync();
        Assert.Equal((SituacaoEnvioCriacao.Entregue, 900L), (a.EnvioCriacao, a.RemotoOpportunityId!.Value));
        Assert.Equal(OpportunityDecisionType.Participar, (await c.F.Db.OpportunityDecisions.SingleAsync()).Decision);
    }

    [Fact]
    public async Task CliqueDuplo_NaoDuplicaAcompanhamentoNemEnvio()
    {
        using var c = Montar();
        await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);
        var segundo = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);

        Assert.Equal(SituacaoParticipar.Entregue, segundo.Situacao);
        Assert.Single(c.Http.Requests);
        Assert.Equal(1, await c.F.Db.AcompanhamentosLicitaCore.CountAsync());
        Assert.Equal(1, await c.F.Db.OpportunityDecisions.CountAsync());
    }

    [Fact]
    public async Task SemCnpj_NaoEnvia_ERegistraRequerCnpj_EInformarLibera()
    {
        using var c = Montar(externalId: "ext-1");
        var r = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);

        Assert.Equal(SituacaoParticipar.RequerCnpj, r.Situacao);
        Assert.Empty(c.Http.Requests);
        Assert.Equal(SituacaoEnvioCriacao.RequerCnpj, (await c.F.Db.AcompanhamentosLicitaCore.SingleAsync()).EnvioCriacao);

        var invalido = await c.Participar.InformarCnpjAsync(c.UserId, false, r.AcompanhamentoId!.Value, "11111111111111", default);
        Assert.Equal(SituacaoParticipar.CnpjInvalido, invalido.Situacao);
        Assert.Empty(c.Http.Requests);

        var ok = await c.Participar.InformarCnpjAsync(c.UserId, false, r.AcompanhamentoId.Value, "76.970.326/0001-03", default);
        Assert.Equal(SituacaoParticipar.Entregue, ok.Situacao);
        var corpo = JsonNode.Parse(Assert.Single(c.Corpos))!;
        Assert.Contains("76970326000103", corpo.ToJsonString());
        Assert.Equal("76970326000103", (await c.F.Db.CnpjsOrgaosInformados.SingleAsync()).Cnpj);
    }

    [Fact]
    public async Task CnpjInvalidoNoParticipar_RecusaSemGravarNada()
    {
        using var c = Montar(externalId: "ext-2");
        var r = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, "123", true, true, default);
        Assert.Equal(SituacaoParticipar.CnpjInvalido, r.Situacao);
        Assert.Empty(c.F.Db.AcompanhamentosLicitaCore);
        Assert.Empty(c.F.Db.OpportunityDecisions);
        Assert.Empty(c.Http.Requests);
    }

    [Fact]
    public async Task ForaDoAr_FicaAguardando_ComBackoff_ERetentaNoCiclo()
    {
        var fora = true;
        using var c = Montar(_ => fora ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : StubHttpHandler.Json(
            """{"status":"created","oportunidade":{"id":901,"public_id":"01JAAAAAAAAAAAAAAAAAAAAAAA"}}"""));
        var r = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);

        Assert.Equal(SituacaoParticipar.Aguardando, r.Situacao);
        var a = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync();
        Assert.Equal(1, a.Tentativas);
        Assert.NotNull(a.ProximaTentativaEm);

        fora = false;
        var ciclo = new CicloAcompanhamento(AcompanhamentoOptions.Desligado with { Ativo = true }, NullLogger.Instance);
        var clientes = ClientesLicitaCore.Criar(new HttpClient(c.Http), "https://licitacore.test", "tok", "seg");
        c.F.Db.ChangeTracker.Clear();
        await ciclo.ExecutarAsync(c.F.Db, clientes, a.ProximaTentativaEm!.Value.AddMinutes(1), default);
        Assert.Equal(SituacaoEnvioCriacao.Entregue, (await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync()).EnvioCriacao);
    }

    [Fact]
    public async Task Erro422_VaiParaFalha_SemNovaTentativaAutomatica()
    {
        using var c = Montar(_ => Erro(HttpStatusCode.UnprocessableEntity, "VALIDATION_ERROR"));
        var r = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);
        Assert.Equal(SituacaoParticipar.Falha, r.Situacao);
        Assert.Null((await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync()).ProximaTentativaEm);
    }

    [Fact]
    public async Task CnpjConflict409_VaiParaRevisao()
    {
        using var c = Montar(_ => Erro(HttpStatusCode.Conflict, "CNPJ_CONFLICT"));
        var r = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);
        Assert.Equal(SituacaoParticipar.Revisao, r.Situacao);
    }

    [Fact]
    public async Task Gone410_EncerraOAcompanhamento()
    {
        using var c = Montar(_ => Erro(HttpStatusCode.Gone, "OPPORTUNITY_DELETED"));
        await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);
        var a = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync();
        Assert.Equal(EstadoAcompanhamento.Encerrado, a.Estado);
        Assert.False((await c.F.Db.Processes.AsNoTracking().SingleAsync()).MonitoringEnabled);
    }

    [Fact]
    public async Task SemLicitaCoreVinculado_TrialDemoEFlagDesligada_Bloqueiam()
    {
        using (var c = Montar(comLicitaCore: false))
            Assert.Equal(SituacaoParticipar.Bloqueado, (await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default)).Situacao);
        using (var c = Montar())
            Assert.Equal(SituacaoParticipar.Bloqueado, (await c.Participar.ParticiparOportunidadeAsync(c.UserId, true, c.OppId, null, true, true, default)).Situacao);
        using (var c = Montar(demo: true))
            Assert.Equal(SituacaoParticipar.Bloqueado, (await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default)).Situacao);
        using (var c = Montar(ativo: false))
        {
            var r = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);
            Assert.Equal(SituacaoParticipar.Bloqueado, r.Situacao);
            Assert.Empty(c.Http.Requests);
            Assert.Empty(c.F.Db.Processes);
            Assert.Empty(c.F.Db.OpportunityDecisions);
        }
    }

    [Fact]
    public async Task Desfazer_AntesDeEntregar_Cancela_EPermiteParticiparDeNovo()
    {
        var fora = true;
        using var c = Montar(_ => fora ? new HttpResponseMessage(HttpStatusCode.BadGateway) : StubHttpHandler.Json(
            """{"status":"created","oportunidade":{"id":902,"public_id":"01JAAAAAAAAAAAAAAAAAAAAAAA"}}"""));
        var r = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);
        Assert.Equal(SituacaoParticipar.Aguardando, r.Situacao);

        Assert.Equal(ResultadoDesfazer.Desfeito, await c.Participar.DesfazerAsync(r.ProcessId!.Value, default));
        c.F.Db.ChangeTracker.Clear();
        var a = await c.F.Db.AcompanhamentosLicitaCore.SingleAsync();
        Assert.Equal(SituacaoEnvioCriacao.Cancelado, a.EnvioCriacao);
        // Houve tentativa de envio: o LicitaCore é avisado de que a participação foi desfeita.
        Assert.Equal(EnvioCertames.TipoDesfeita, (await c.F.Db.NovidadesLicitaCore.SingleAsync()).Tipo);

        fora = false;
        var de_novo = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);
        Assert.Equal(SituacaoParticipar.Entregue, de_novo.Situacao);
        Assert.Equal(1, await c.F.Db.AcompanhamentosLicitaCore.CountAsync());
        c.F.Db.ChangeTracker.Clear();
        Assert.Equal(SituacaoNovidade.Descartada, (await c.F.Db.NovidadesLicitaCore.SingleAsync()).Situacao);
    }

    [Fact]
    public async Task Desfazer_DepoisDeCriada_EhBloqueado()
    {
        using var c = Montar();
        var r = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);
        Assert.Equal(ResultadoDesfazer.Bloqueado, await c.Participar.DesfazerAsync(r.ProcessId!.Value, default));
        Assert.Equal(SituacaoEnvioCriacao.Entregue, (await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync()).EnvioCriacao);
    }

    [Fact]
    public async Task LoteSemEnviarAgora_SoRegistra_ENaoFazHttp()
    {
        using var c = Montar();
        var r = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, false, false, default);
        Assert.Equal(SituacaoParticipar.Aguardando, r.Situacao);
        Assert.Empty(c.Http.Requests);
    }

    [Fact]
    public async Task EmAnalise_Participar_ViraParticipar()
    {
        using var c = Montar();
        c.F.Db.OpportunityDecisions.Add(new OpportunityDecision
        {
            Id = Guid.NewGuid(), CompanyId = c.CompanyId, OpportunityId = c.OppId, Decision = OpportunityDecisionType.EmAnalise, DecidedAt = DateTimeOffset.UtcNow,
        });
        await c.F.Db.SaveChangesAsync();
        await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);
        Assert.Equal(OpportunityDecisionType.Participar, (await c.F.Db.OpportunityDecisions.AsNoTracking().SingleAsync()).Decision);
    }

    [Fact]
    public async Task OutraEmpresa_NaoEnxergaNemMexeNoAcompanhamento()
    {
        using var c = Montar();
        var r = await c.Participar.ParticiparOportunidadeAsync(c.UserId, false, c.OppId, null, true, true, default);
        using var outra = c.F.NovoContexto(Guid.NewGuid());
        Assert.Empty(outra.AcompanhamentosLicitaCore);
        Assert.Equal(1, await c.F.Db.AcompanhamentosLicitaCore.CountAsync());
        Assert.NotNull(r.AcompanhamentoId);
    }

    [Fact]
    public async Task Diagnostico_EnviaSimulacao_SemGravarNada_EMostraResponsavel()
    {
        string? corpo = null;
        var http = new StubHttpHandler(req =>
        {
            corpo = req.Content!.ReadAsStringAsync().Result;
            return StubHttpHandler.Json("""
                {"status":"simulated","existente":false,"conta":{"id":5,"criada":false},
                 "responsavel":{"seller_user_id":7,"assigned_to":7,"nome":"Ana","origem":"email"},
                 "possiveis_duplicatas":[{"titulo":"Pregão 9/2026","oportunidade_public_id":"01JB","motivo":"mesmo órgão"}],"avisos":["x"]}
                """);
        });
        var clientes = ClientesLicitaCore.Criar(new HttpClient(http), "https://licitacore.test", "tok", "seg");
        var r = await DiagnosticoCertames.ExecutarAsync(clientes.Criacao, Guid.NewGuid(), "12", "ana@seger.test", IdentidadeUlid, "Ana", null, DateTimeOffset.UtcNow, default);

        Assert.True(r.Sucesso);
        Assert.Equal("Ana", r.ResponsavelNome);
        Assert.Single(r.Duplicatas);
        Assert.True(JsonNode.Parse(corpo!)!["simulacao"]!.GetValue<bool>());
    }
}

internal static class OpportunityTestExtensions
{
    /// <summary>Oportunidade é global; o processo criado pertence à empresa do contexto.</summary>
    public static Guid CompanyIdOuPadrao(this Opportunity _, ComprasMonitorDbContext db) =>
        db.Companies.IgnoreQueryFilters().Select(c => c.Id).First();
}
