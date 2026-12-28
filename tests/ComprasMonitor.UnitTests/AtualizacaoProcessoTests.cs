using System.Net;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Integracao.Cowork;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComprasMonitor.UnitTests;

public class AtualizacaoProcessoTests
{
    private const string PncpId = "00394460000141-1-000123/2026";
    private const string Compra = """
        {"numeroControlePNCP":"00394460000141-1-000123/2026","objetoCompra":"Computadores","numeroCompra":"PE-0042","anoCompra":2026,
         "sequencialCompra":123,"modalidadeNome":"Pregão eletrônico","dataEncerramentoProposta":"2026-12-30T10:00:00",
         "orgaoEntidade":{"cnpj":"00394460000141","razaoSocial":"Ministério Teste"},
         "unidadeOrgao":{"codigoUnidade":"U","nomeUnidade":"Administração","ufSigla":"ES"}}
        """;
    private const string Arquivos = """
        [{"url":"https://pncp.gov.br/pncp-api/v1/orgaos/00394460000141/compras/2026/123/arquivos/2","titulo":"edital.pdf","statusAtivo":true}]
        """;

    private static async Task<(TestDbContextFactory F, Guid Id)> Seed(string? comprasGovId, string? pncpId, bool analiseEnviada = false)
    {
        var empresa = Guid.NewGuid();
        var f = new TestDbContextFactory(empresa);
        var id = Guid.NewGuid();
        f.Db.Companies.Add(new Company { Id = empresa, Name = "Teste", Document = "12345678000190", CoworkSlug = "teste" });
        f.Db.Processes.Add(new Process { Id = id, CompanyId = empresa, ComprasGovId = comprasGovId, PncpId = pncpId, Title = "Meu título" });
        if (analiseEnviada)
            f.Db.ProcessAnalyses.Add(new ProcessAnalysis { ProcessId = id, Status = AnaliseStatus.Analisado, EnviadoEm = DateTimeOffset.UtcNow });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        return (f, id);
    }

    private static AtualizacaoProcesso Servico(TestDbContextFactory f, Guid empresa, StubHttpHandler handler, CoworkOptions cowork)
    {
        var http = new HttpClient(handler);
        return new(f.Db, new ComprasApiSyncService(new ComprasApiClient(http)),
            new PncpImportService(f.Db, new FixedCurrentCompanyAccessor(empresa), new PncpClient(http, new MemoryCache(new MemoryCacheOptions()))),
            new ConnectorProcessSyncService(http), cowork, NullLogger<AtualizacaoProcesso>.Instance);
    }

    /// <summary>API oficial fora do ar não impede o PNCP; documento novo reenvia a análise, como no ciclo automático.</summary>
    [Fact]
    public async Task FalhaDeUmaFonteNaoImpedeAsDemais_EDocumentoNovoReenviaAnalise()
    {
        var (f, id) = await Seed("92791906000192026", PncpId, analiseEnviada: true);
        using var _ = f;
        var empresa = (await f.Db.Processes.AsNoTracking().SingleAsync()).CompanyId;
        var handler = new StubHttpHandler(r => r.RequestUri!.Host != "pncp.gov.br" ? new HttpResponseMessage(HttpStatusCode.BadRequest)
            : StubHttpHandler.Json(r.RequestUri.AbsolutePath.EndsWith("/arquivos") ? Arquivos : Compra));

        var fontes = await Servico(f, empresa, handler, new CoworkOptions(true, null, null, null, null, TimeSpan.Zero)).ExecutarAsync(id);

        Assert.Equal([true, false], fontes!.Select(x => x.Falhou));
        Assert.Contains("1 arquivo(s) novo(s)", fontes![1].Mensagem);
        f.Db.ChangeTracker.Clear();
        var processo = await f.Db.Processes.SingleAsync();
        Assert.Equal("Meu título", processo.Title);
        Assert.Equal("2026-12-30T10:00:00", processo.PncpEncerramentoProposta);
        Assert.Equal(AnaliseStatus.AguardandoEnvio, (await f.Db.ProcessAnalyses.SingleAsync()).Status);
        Assert.Equal(SyncRunStatus.Failed, (await f.Db.SyncRuns.SingleAsync()).Status);
    }

    private static async Task<(TestDbContextFactory F, Guid Id, Guid Empresa)> SeedMural(string externalId)
    {
        var (f, id) = await Seed(null, null);
        var empresa = (await f.Db.Processes.AsNoTracking().SingleAsync()).CompanyId;
        f.Db.ProcessSources.Add(new ProcessSource
        {
            Id = Guid.NewGuid(), ProcessId = id, CompanyId = empresa, Portal = PortalIds.Fieb, Connector = ConnectorIds.FiebMural,
            ExternalProcessId = externalId, CreatedAt = DateTimeOffset.UtcNow,
        });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        return (f, id, empresa);
    }

    private static readonly CoworkOptions SemCowork = new(false, null, null, null, null, TimeSpan.Zero);

    /// <summary>Mural Paradigma da FIEB: "Atualizar dados" dizia que o processo não tinha fonte consultável,
    /// embora ele tivesse sido coletado de lá.</summary>
    [Fact]
    public async Task ProcessoDeMural_RefazAColetaEAtualizaDatasEStatus()
    {
        // A fixture é da FIEC: mesma plataforma e mesmo contrato do mural da FIEB.
        var (f, id, empresa) = await SeedMural("17214");
        using var _ = f;
        var handler = new StubHttpHandler(r => StubHttpHandler.Json(r.RequestUri!.AbsolutePath.EndsWith("PesquisarProcessos")
            ? StubHttpHandler.ReadFixture("fiec_pesquisar_processos.json")
            : """{"d":{"nCdProcesso":17214,"sDsSituacao":"Prorrogado","tDtInicial":"\/Date(1790255700000)\/","tDtFinal":"\/Date(1790442000000)\/"}}"""));

        var fonte = Assert.Single((await Servico(f, empresa, handler, SemCowork).ExecutarAsync(id))!);

        Assert.False(fonte.Falhou);
        Assert.Contains("situação: Prorrogado", fonte.Mensagem);
        Assert.All(handler.Requests, r => Assert.Equal("compras.fieb.org.br", r.RequestUri!.Host));
        f.Db.ChangeTracker.Clear();
        var processo = await f.Db.Processes.Include(p => p.Sources).SingleAsync();
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1790442000000), DataCertame.De(processo));
        Assert.NotNull(processo.LastSyncAt);
        Assert.Equal("Prorrogado", processo.Sources.Single().StatusPortal);
    }

    [Fact]
    public async Task ProcessoForaDaListagem_UsaUltimaColeta_OuFalhaSemColeta()
    {
        var (f, id, empresa) = await SeedMural("999999");
        using var _ = f;
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(StubHttpHandler.ReadFixture("fiec_pesquisar_processos.json")));

        Assert.True(Assert.Single((await Servico(f, empresa, handler, SemCowork).ExecutarAsync(id))!).Falhou);

        var agora = DateTimeOffset.UtcNow;
        f.Db.Opportunities.Add(new Opportunity
        {
            Id = Guid.NewGuid(), Portal = PortalIds.Fieb, Connector = ConnectorIds.FiebMural, ExternalId = "999999", Status = "Encerrado",
            ProposalEndAt = DateTimeOffset.Parse("2026-12-22T17:00:00Z"), CapturedAt = agora, FirstSeenAt = agora, LastSeenAt = agora, UpdatedAt = agora,
        });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();

        var fonte = Assert.Single((await Servico(f, empresa, handler, SemCowork).ExecutarAsync(id))!);
        Assert.False(fonte.Falhou);
        Assert.Contains("não está mais na listagem", fonte.Mensagem);
        Assert.Equal("22/12/2026 14:00", (await f.Db.Processes.AsNoTracking().SingleAsync()).PeriodoPropostaFimTexto);
    }

    /// <summary>Caso real do CDE 2026000529 da FIEB: prazo de 22/12 14:00 prorrogado para 28/12 09:00.</summary>
    [Fact]
    public async Task Prorrogacao_ChegaAoProcessoPelaColeta_SemASessaoAntiga()
    {
        var (f, id, _) = await SeedMural("529");
        using var _f = f;
        await f.Db.Processes.ExecuteUpdateAsync(u => u.SetProperty(p => p.DataPrevistaAberturaSessaoTexto, "22/12/2026 14:00"));
        var agora = DateTimeOffset.UtcNow;
        f.Db.Opportunities.Add(new Opportunity
        {
            Id = Guid.NewGuid(), Portal = PortalIds.Fieb, Connector = ConnectorIds.FiebMural, ExternalId = "529", Status = "Em andamento",
            ProposalEndAt = DateTimeOffset.Parse("2026-12-28T12:00:00Z"), CapturedAt = agora, FirstSeenAt = agora, LastSeenAt = agora, UpdatedAt = agora,
        });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();

        Assert.True(await ConnectorProcessSyncService.RepassarColetaAsync(f.Db, id));
        Assert.False(await ConnectorProcessSyncService.RepassarColetaAsync(f.Db, id));

        f.Db.ChangeTracker.Clear();
        var processo = await f.Db.Processes.SingleAsync();
        Assert.Equal(DateTimeOffset.Parse("2026-12-28T12:00:00Z"), DataCertame.De(processo));
        Assert.NotNull(processo.LastSyncAt);
    }

    [Fact]
    public async Task ProcessoSemFonteNaoChamaRede_EDeOutraEmpresaNaoExiste()
    {
        var (f, id) = await Seed(null, null);
        using var _ = f;
        var handler = new StubHttpHandler(_ => throw new InvalidOperationException("não deveria chamar a rede"));
        var servico = Servico(f, Guid.NewGuid(), handler, new CoworkOptions(false, null, null, null, null, TimeSpan.Zero));

        Assert.Empty((await servico.ExecutarAsync(id))!);
        Assert.Empty(handler.Requests);
        Assert.Null(await servico.ExecutarAsync(Guid.NewGuid()));
    }
}
