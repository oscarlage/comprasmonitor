using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class OpportunitySyncServiceTests
{
    private sealed class FakeConnector(Func<IReadOnlyList<NormalizedOpportunity>> discover) : IOpportunityConnector
    {
        public ConnectorInfo Info { get; } = new("fieb", "fieb.processos", "FIEB - Processos (fake)", new ConnectorCapabilities(ProcessDiscovery: true));
        public ConnectorMode Mode => ConnectorMode.LocalFilter;
        public int EnrichCalls { get; private set; }

        public Task<IReadOnlyList<NormalizedOpportunity>> DiscoverAsync(IReadOnlyList<EffectiveKeyword> keywords, CancellationToken ct) =>
            Task.FromResult(discover());

        public Task<NormalizedOpportunity> EnrichDetailAsync(NormalizedOpportunity opportunity, CancellationToken ct)
        {
            EnrichCalls++;
            return Task.FromResult(opportunity);
        }

        public Task<ConnectorHealthResult> HealthCheckAsync(CancellationToken ct) => Task.FromResult(new ConnectorHealthResult(true, null, discover().Count));
    }

    private static NormalizedOpportunity BaseOpportunity(string status = "Em recebimento", string objeto = "Aquisição de Access Point Wi-Fi 6 para a unidade") => new()
    {
        Portal = "fieb",
        Connector = "fieb.processos",
        SourceType = OpportunitySourceType.Processo,
        ExternalId = "PRC1",
        ProcessNumber = "PRC1",
        Object = objeto,
        Status = status,
        DiscoveryMethod = "LOCAL_FILTER"
    };

    /// <summary>Garante a empresa do contexto: palavras e abrangência são por empresa, e a coleta
    /// só usa as de empresas reais.</summary>
    private static async Task<Guid> GarantirEmpresaAsync(ComprasMonitor.Persistence.ComprasMonitorDbContext db, Guid id, Guid? demoDe = null)
    {
        var companyId = id;
        if (!await db.Companies.IgnoreQueryFilters().AnyAsync(c => c.Id == companyId))
        {
            db.Companies.Add(new Company { Id = companyId, Name = "Empresa " + companyId.ToString()[..4], Document = companyId.ToString("N"), DemoOfCompanyId = demoDe });
            await db.SaveChangesAsync();
        }
        return companyId;
    }

    private static async Task<ConnectorKeyword> SeedAccessPointKeywordAsync(ComprasMonitor.Persistence.ComprasMonitorDbContext db, Guid companyId)
    {
        var empresa = await GarantirEmpresaAsync(db, companyId);
        var keyword = new ConnectorKeyword
        {
            Id = Guid.NewGuid(), CompanyId = empresa, ConnectorId = null, Keyword = "Access Point", NormalizedKeyword = "access point",
            Active = true, KeywordType = KeywordType.Include, MatchType = KeywordMatchType.Phrase, Weight = 50,
            ClassifyLocal = true, ScopeObject = true, ScopeTitle = true, ScopeDescription = true, ScopeItems = true,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        db.ConnectorKeywords.Add(keyword);
        await db.SaveChangesAsync();
        return keyword;
    }

    [Fact]
    public async Task FalhaDoCiclo_RegistraACausaInterna()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var connector = new FakeConnector(() => throw new HttpRequestException("An error occurred while sending the request.",
            new IOException("The response ended prematurely.")));

        var log = await new OpportunitySyncService(f.Db, new KeywordService(f.Db)).RunAsync(connector, default);

        Assert.Equal(ConnectorRunStatus.Failed, log.Status);
        Assert.StartsWith("An error occurred while sending the request. ← The response ended prematurely.", log.ErrorMessage);
    }

    [Fact]
    public async Task PrimeiraColeta_CriaOportunidadeNova()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        await SeedAccessPointKeywordAsync(factory.Db, factory.CompanyId);

        var connector = new FakeConnector(() => [BaseOpportunity()]);
        var service = new OpportunitySyncService(factory.Db, new KeywordService(factory.Db));

        var log = await service.RunAsync(connector, CancellationToken.None);

        Assert.Equal(1, log.RecordsNew);
        Assert.Equal(0, log.RecordsUpdated);
        var saved = await factory.Db.Opportunities.Include(o => o.ChangeEvents).SingleAsync();
        Assert.Equal("PRC1", saved.ExternalId);
        Assert.Equal(50, saved.RelevanceScore);
        Assert.Contains(saved.ChangeEvents, e => e.EventType == OpportunityChangeEventType.NewOpportunity);
    }

    [Fact]
    public async Task OportunidadeNovaNoLimiarDeAlerta_EntraEmRelevantes_SoNaPrimeiraColeta()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        await SeedAccessPointKeywordAsync(factory.Db, factory.CompanyId);

        var connector = new FakeConnector(() => [BaseOpportunity()]);
        var service = new OpportunitySyncService(factory.Db, new KeywordService(factory.Db));

        await service.RunAsync(connector, CancellationToken.None);
        Assert.Equal("PRC1", Assert.Single(service.RelevantesNaUltimaExecucao).ExternalId);

        await service.RunAsync(connector, CancellationToken.None);
        Assert.Empty(service.RelevantesNaUltimaExecucao);
    }

    [Fact]
    public async Task OportunidadeAbaixoDoLimiar_NaoEntraEmRelevantes()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        await SeedAccessPointKeywordAsync(factory.Db, factory.CompanyId);

        var connector = new FakeConnector(() => [BaseOpportunity(objeto: "Aquisição de cadeiras de escritório")]);
        var service = new OpportunitySyncService(factory.Db, new KeywordService(factory.Db));

        await service.RunAsync(connector, CancellationToken.None);

        Assert.Empty(service.RelevantesNaUltimaExecucao);
    }

    [Fact]
    public async Task SegundaColeta_SemAlteracao_NaoDuplicaENaoGeraEvento()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        await SeedAccessPointKeywordAsync(factory.Db, factory.CompanyId);

        var connector = new FakeConnector(() => [BaseOpportunity()]);
        var service = new OpportunitySyncService(factory.Db, new KeywordService(factory.Db));

        await service.RunAsync(connector, CancellationToken.None);
        var log2 = await service.RunAsync(connector, CancellationToken.None);

        Assert.Equal(0, log2.RecordsNew);
        Assert.Equal(1, log2.RecordsUnchanged);
        Assert.Equal(1, await factory.Db.Opportunities.CountAsync());

        var changeEventCount = await factory.Db.OpportunityChangeEvents.CountAsync();
        Assert.Equal(1, changeEventCount); // só o NEW_OPPORTUNITY da primeira coleta
    }

    [Fact]
    public async Task ColetaComMudancaDeStatus_AtualizaERegistraEvento()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        await SeedAccessPointKeywordAsync(factory.Db, factory.CompanyId);

        var status = "Em recebimento";
        var connector = new FakeConnector(() => [BaseOpportunity(status: status)]);
        var service = new OpportunitySyncService(factory.Db, new KeywordService(factory.Db));

        await service.RunAsync(connector, CancellationToken.None);

        status = "Encerrado";
        var log2 = await service.RunAsync(connector, CancellationToken.None);

        Assert.Equal(1, log2.RecordsUpdated);
        Assert.Equal(1, await factory.Db.Opportunities.CountAsync());

        var saved = await factory.Db.Opportunities.Include(o => o.ChangeEvents).SingleAsync();
        Assert.Equal("Encerrado", saved.Status);
        Assert.Contains(saved.ChangeEvents, e => e.EventType == OpportunityChangeEventType.StatusChanged && e.NewValue == "Encerrado");
    }

    [Fact]
    public async Task ColetaComNovoDocumento_AdicionaDocumentoERegistraEvento()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        await SeedAccessPointKeywordAsync(factory.Db, factory.CompanyId);

        // Muda o status (para gerar RawHash diferente e entrar no branch de atualização) e,
        // junto, entrega um documento novo que a primeira coleta não tinha.
        IReadOnlyList<NormalizedDocument> documents = [];
        var status = "Em recebimento";
        var connector = new FakeConnector(() => [BaseOpportunity(status: status) with { Documents = documents }]);
        var service = new OpportunitySyncService(factory.Db, new KeywordService(factory.Db));

        await service.RunAsync(connector, CancellationToken.None);

        status = "Encerrado";
        documents = [new NormalizedDocument("Termo de Referência", "Anexo", "https://sca.fieb.org.br/doc/1", null)];
        await service.RunAsync(connector, CancellationToken.None);

        var saved = await factory.Db.Opportunities.Include(o => o.Documents).Include(o => o.ChangeEvents).SingleAsync();
        Assert.Single(saved.Documents);
        Assert.Contains(saved.ChangeEvents, e => e.EventType == OpportunityChangeEventType.NewDocument && e.NewValue == "Termo de Referência");
    }

    [Fact]
    public async Task ColetaComItensAlterados_SubstituiItensERegistraEvento()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        await SeedAccessPointKeywordAsync(factory.Db, factory.CompanyId);

        IReadOnlyList<NormalizedItem> items = [new NormalizedItem(1, "Access Point antigo", 1, "un")];
        var connector = new FakeConnector(() => [BaseOpportunity() with { Items = items }]);
        var service = new OpportunitySyncService(factory.Db, new KeywordService(factory.Db));

        await service.RunAsync(connector, CancellationToken.None);

        items = [new NormalizedItem(1, "Access Point novo modelo", 2, "un")];
        await service.RunAsync(connector, CancellationToken.None);

        var saved = await factory.Db.Opportunities.Include(o => o.Items).Include(o => o.ChangeEvents).SingleAsync();
        Assert.Single(saved.Items);
        Assert.Equal("Access Point novo modelo", saved.Items.Single().Description);
        Assert.Contains(saved.ChangeEvents, e => e.EventType == OpportunityChangeEventType.ItemChanged);
    }

    [Fact]
    public async Task ScorePreliminarAbaixoDoLimiar_NaoBuscaDetalhe()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        // Sem palavra-chave cadastrada -> score 0 -> não é candidata.
        var connector = new FakeConnector(() => [BaseOpportunity(objeto: "Aquisição de cadeiras de escritório")]);
        var service = new OpportunitySyncService(factory.Db, new KeywordService(factory.Db));

        await service.RunAsync(connector, CancellationToken.None);

        Assert.Equal(0, connector.EnrichCalls);
    }

    [Fact]
    public async Task ScoreAcimaDoLimiar_BuscaDetalhe()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        await SeedAccessPointKeywordAsync(factory.Db, factory.CompanyId);

        var connector = new FakeConnector(() => [BaseOpportunity()]);
        var service = new OpportunitySyncService(factory.Db, new KeywordService(factory.Db));

        await service.RunAsync(connector, CancellationToken.None);

        Assert.Equal(1, connector.EnrichCalls);
    }

    [Fact]
    public async Task ColetaVazia_MarcaExecucaoComoDegradada()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var connector = new FakeConnector(() => []);
        var service = new OpportunitySyncService(factory.Db, new KeywordService(factory.Db));

        var log = await service.RunAsync(connector, CancellationToken.None);

        Assert.Equal(ConnectorRunStatus.Degraded, log.Status);
    }

    [Fact]
    public async Task ForaDaAbrangencia_NaoGrava_EContaNoLog()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        await SeedAccessPointKeywordAsync(factory.Db, factory.CompanyId);
        factory.Db.CollectionScopes.Add(new CollectionScope { Id = Guid.NewGuid(), CompanyId = factory.CompanyId, Regioes = ["Sul"], UpdatedAt = DateTimeOffset.UtcNow });
        await factory.Db.SaveChangesAsync();

        // Portal fieb = BA (Nordeste); a segunda vem com UF própria do Sul.
        var connector = new FakeConnector(() => [BaseOpportunity(), BaseOpportunity() with { ExternalId = "PRC2", Uf = "PR" }]);
        var service = new OpportunitySyncService(factory.Db, new KeywordService(factory.Db));

        var log = await service.RunAsync(connector, CancellationToken.None);

        Assert.Equal(1, log.RecordsOutOfScope);
        Assert.Equal(1, log.RecordsNew);
        Assert.Equal(1, connector.EnrichCalls);
        Assert.Equal("PRC2", (await factory.Db.Opportunities.SingleAsync()).ExternalId);
    }

    [Fact]
    public async Task PalavraDoModeloOuDeEmpresaDemo_NaoEntraNaColeta()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var real = await GarantirEmpresaAsync(factory.Db, factory.CompanyId);
        var demo = await GarantirEmpresaAsync(factory.Db, Guid.NewGuid(), demoDe: real);
        ConnectorKeyword Palavra(Guid? empresa, string texto, int peso) => new()
        {
            Id = Guid.NewGuid(), CompanyId = empresa, Keyword = texto, NormalizedKeyword = texto, Active = true,
            KeywordType = KeywordType.Include, MatchType = KeywordMatchType.Word, Weight = peso,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
        };
        factory.Db.ConnectorKeywords.AddRange(Palavra(null, "modelo", 10), Palavra(demo, "demo", 10), Palavra(real, "switch", 10));
        await factory.Db.SaveChangesAsync();

        var efetivas = await new KeywordService(factory.Db).GetEffectiveKeywordsAsync("fieb.processos", CancellationToken.None);

        Assert.Equal(["switch"], efetivas.Select(k => k.NormalizedKeyword));
    }

    [Fact]
    public async Task MesmaPalavraEmDuasEmpresas_UneComMaiorPesoEAliases()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var a = await GarantirEmpresaAsync(factory.Db, factory.CompanyId);
        var b = await GarantirEmpresaAsync(factory.Db, Guid.NewGuid());
        ConnectorKeyword Palavra(Guid empresa, int peso, string alias, bool remota) => new()
        {
            Id = Guid.NewGuid(), CompanyId = empresa, Keyword = "Wi-Fi", NormalizedKeyword = "wi fi", Active = true,
            KeywordType = KeywordType.Include, MatchType = KeywordMatchType.Phrase, Weight = peso, SearchRemote = remota,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            Aliases = [new ConnectorKeywordAlias { Id = Guid.NewGuid(), Alias = alias, NormalizedAlias = alias, Active = true }],
        };
        factory.Db.ConnectorKeywords.AddRange(Palavra(a, 20, "wifi", false), Palavra(b, 60, "wireless", true));
        await factory.Db.SaveChangesAsync();

        var k = Assert.Single(await new KeywordService(factory.Db).GetEffectiveKeywordsAsync("fieb.processos", CancellationToken.None));

        Assert.Equal(60, k.Weight);
        Assert.True(k.SearchRemote);
        Assert.Equal(["wifi", "wireless"], k.NormalizedAliases);
    }

    [Fact]
    public async Task Abrangencia_GravaSeAlgumaEmpresaTemInteresse()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        await SeedAccessPointKeywordAsync(factory.Db, factory.CompanyId);
        var outra = await GarantirEmpresaAsync(factory.Db, Guid.NewGuid());
        factory.Db.CollectionScopes.AddRange(
            new CollectionScope { Id = Guid.NewGuid(), CompanyId = factory.CompanyId, Regioes = ["Sul"], UpdatedAt = DateTimeOffset.UtcNow },
            new CollectionScope { Id = Guid.NewGuid(), CompanyId = outra, Ufs = ["BA"], UpdatedAt = DateTimeOffset.UtcNow },
            // Modelo: não restringe nem libera nada na coleta.
            new CollectionScope { Id = Guid.NewGuid(), CompanyId = null, Ufs = ["AM"], UpdatedAt = DateTimeOffset.UtcNow });
        await factory.Db.SaveChangesAsync();

        var connector = new FakeConnector(() => [BaseOpportunity(), BaseOpportunity() with { ExternalId = "PRC2", Uf = "PR" }, BaseOpportunity() with { ExternalId = "PRC3", Uf = "SP" }]);
        var log = await new OpportunitySyncService(factory.Db, new KeywordService(factory.Db)).RunAsync(connector, CancellationToken.None);

        Assert.Equal(1, log.RecordsOutOfScope);
        Assert.Equal(2, log.RecordsNew);
    }
}
