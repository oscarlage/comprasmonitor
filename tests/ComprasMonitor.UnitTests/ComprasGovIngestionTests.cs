using ComprasMonitor.Collector;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class ComprasGovIngestionTests
{
    private static string ReadFixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static async Task<Guid> SeedProcessAsync(ComprasMonitor.Persistence.ComprasMonitorDbContext db, Guid companyId)
    {
        var processId = Guid.NewGuid();

        db.Companies.Add(new Company
        {
            Id = companyId,
            Name = "Empresa Teste",
            Document = Guid.NewGuid().ToString("N")[..14],
        });

        db.Processes.Add(new Process
        {
            Id = processId,
            CompanyId = companyId,
            Uasg = 927919,
            ModalidadeCodigo = 5,
            Numero = 19,
            Ano = 2026,
            ComprasGovId = "92791905000192026",
        });
        await db.SaveChangesAsync();

        return processId;
    }

    [Fact]
    public async Task IngestItensAsync_CreatesGroupsAndItemsWithParentLinking()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var companyId = factory.CompanyId;
        var processId = await SeedProcessAsync(factory.Db, companyId);
        factory.Db.ChangeTracker.Clear();

        var body = ReadFixture("itens_grupos_e_avulso.json");
        var results = await ComprasGovIngestion.IngestItensAsync(factory.Db, processId, body);

        Assert.Equal(6, results.Count); // 2 grupos + 3 itens "S" (2 no G1, 1 no G2) + 1 item avulso
        Assert.All(results, r => Assert.True(r.IsNew));

        var g1 = await factory.Db.ProcessItems.FirstAsync(x => x.Identificador == "G1");
        var item1 = await factory.Db.ProcessItems.FirstAsync(x => x.Numero == 1);
        var item2 = await factory.Db.ProcessItems.FirstAsync(x => x.Numero == 2);
        var avulso = await factory.Db.ProcessItems.FirstAsync(x => x.Numero == 19);

        Assert.Equal(g1.Id, item1.ParentItemId);
        Assert.Equal(g1.Id, item2.ParentItemId);
        Assert.Null(avulso.ParentItemId);
        Assert.Equal("G", g1.Tipo);
        Assert.Equal("S", item1.Tipo);
        Assert.Equal("I", avulso.Tipo);
    }

    [Fact]
    public async Task IngestItensAsync_IsIdempotent_OnSecondCallWithSameBody()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcessAsync(factory.Db, factory.CompanyId);
        factory.Db.ChangeTracker.Clear();

        var body = ReadFixture("itens_grupos_e_avulso.json");
        await ComprasGovIngestion.IngestItensAsync(factory.Db, processId, body);
        var totalAfterFirst = await factory.Db.ProcessItems.CountAsync();

        var second = await ComprasGovIngestion.IngestItensAsync(factory.Db, processId, body);
        var totalAfterSecond = await factory.Db.ProcessItems.CountAsync();

        Assert.Equal(totalAfterFirst, totalAfterSecond);
        Assert.All(second, r => Assert.False(r.IsNew));
        Assert.All(second, r => Assert.False(r.WasChanged));
    }

    [Fact]
    public async Task IngestItensAsync_FlagsWasChanged_WhenSituacaoOuFaseMudam()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcessAsync(factory.Db, factory.CompanyId);
        factory.Db.ChangeTracker.Clear();

        var body = ReadFixture("itens_grupos_e_avulso.json");
        await ComprasGovIngestion.IngestItensAsync(factory.Db, processId, body);

        var bodyAlterado = body.Replace(
            "\"descricao\": \"Item avulso - Impressora\", \"situacao\": \"1\", \"fase\": \"E\"",
            "\"descricao\": \"Item avulso - Impressora\", \"situacao\": \"1\", \"fase\": \"H\"");
        Assert.NotEqual(body, bodyAlterado);

        var results = await ComprasGovIngestion.IngestItensAsync(factory.Db, processId, bodyAlterado);

        var avulso = Assert.Single(results, r => r.ItemId == factory.Db.ProcessItems.Single(x => x.Numero == 19).Id);
        Assert.True(avulso.WasChanged);
        Assert.False(avulso.IsNew);
        Assert.DoesNotContain(results, r => r.ItemId != avulso.ItemId && r.WasChanged);
    }

    [Fact]
    public async Task IngestDetalhamentoAsync_BootstrapsItem_WhenListingNeverCaptured()
    {
        // Usuário pode ter navegado direto para a página de um item, sem nunca carregar a
        // listagem do certame — a captura de detalhamento não pode ser descartada nesse caso
        // (bug real observado em produção em 15/09/2026: 11 capturas de detalhamento
        // silenciosamente perdidas por esse motivo).
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcessAsync(factory.Db, factory.CompanyId);
        factory.Db.ChangeTracker.Clear();

        var result = await ComprasGovIngestion.IngestDetalhamentoAsync(factory.Db, processId, 1, ReadFixture("detalhamento_item.json"));

        Assert.NotNull(result);
        var item = await factory.Db.ProcessItems.SingleAsync();
        Assert.Equal(1, item.Numero);
        Assert.Equal("RESMA", item.UnidadeFornecimento);
    }

    [Fact]
    public async Task IngestDetalhamentoAsync_MergesOntoKnownItem_PreservesParentLink()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcessAsync(factory.Db, factory.CompanyId);
        factory.Db.ChangeTracker.Clear();

        await ComprasGovIngestion.IngestItensAsync(factory.Db, processId, ReadFixture("itens_grupos_e_avulso.json"));
        var g1Id = (await factory.Db.ProcessItems.FirstAsync(x => x.Identificador == "G1")).Id;

        var itemId = await ComprasGovIngestion.IngestDetalhamentoAsync(factory.Db, processId, 1, ReadFixture("detalhamento_item.json"));

        Assert.NotNull(itemId);
        var item = await factory.Db.ProcessItems.FirstAsync(x => x.Id == itemId);
        Assert.Equal("RESMA", item.UnidadeFornecimento);
        Assert.Equal(g1Id, item.ParentItemId); // não pode zerar o vínculo com o grupo ao mesclar detalhamento
    }

    [Fact]
    public async Task IngestPropostasAsync_UpsertsParticipantsAndProposals_WithAllSituacoes()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcessAsync(factory.Db, factory.CompanyId);
        factory.Db.ChangeTracker.Clear();

        await ComprasGovIngestion.IngestItensAsync(factory.Db, processId, ReadFixture("itens_grupos_e_avulso.json"));

        var result = await ComprasGovIngestion.IngestPropostasAsync(
            factory.Db, processId, 1, ReadFixture("propostas_classificada_desclassificada_vencedora.json"));

        Assert.Equal(3, result.NewCount);
        Assert.Equal(3, await factory.Db.Participants.CountAsync());
        Assert.Equal(3, await factory.Db.Proposals.CountAsync());

        var vencedora = await factory.Db.Proposals.FirstAsync(p => p.Classificacao == 1);
        Assert.Equal("6", vencedora.Situacao);

        var desclassificadas = await factory.Db.Proposals.CountAsync(p => p.MotivoDesclassificacao != null);
        Assert.Equal(2, desclassificadas);
    }

    [Fact]
    public async Task IngestPropostasAsync_BootstrapsItem_WhenListingNeverCaptured()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcessAsync(factory.Db, factory.CompanyId);
        factory.Db.ChangeTracker.Clear();

        var result = await ComprasGovIngestion.IngestPropostasAsync(
            factory.Db, processId, 1, ReadFixture("propostas_classificada_desclassificada_vencedora.json"));

        Assert.Equal(3, result.NewCount);
        Assert.Equal(1, await factory.Db.ProcessItems.CountAsync());
        Assert.Equal(3, await factory.Db.Proposals.CountAsync());
    }

    [Fact]
    public async Task IngestChatPageAsync_DedupsByChaveMensagemOrigem_PreservesUnknownCategoria()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var companyId = factory.CompanyId;
        var processId = await SeedProcessAsync(factory.Db, companyId);
        factory.Db.ChangeTracker.Clear();

        var body = ReadFixture("chat_page0.json");

        var first = await ComprasGovIngestion.IngestChatPageAsync(factory.Db, companyId, processId, body);
        Assert.Equal(2, first.NewCount);
        Assert.False(first.PageEmpty);

        var second = await ComprasGovIngestion.IngestChatPageAsync(factory.Db, companyId, processId, body);
        Assert.Equal(0, second.NewCount);
        Assert.True(second.ReachedKnownMessage);

        Assert.Equal(2, await factory.Db.Messages.CountAsync());
        var categoriaDesconhecida = await factory.Db.Messages.FirstAsync(m => m.Categoria == "99");
        Assert.NotNull(categoriaDesconhecida); // raw preservado mesmo sem tradução conhecida
    }

    [Fact]
    public async Task IngestChatPageAsync_EmptyPage_SignalsPageEmpty()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var companyId = factory.CompanyId;
        var processId = await SeedProcessAsync(factory.Db, companyId);
        factory.Db.ChangeTracker.Clear();

        var result = await ComprasGovIngestion.IngestChatPageAsync(factory.Db, companyId, processId, """{ "content": [] }""");

        Assert.Equal(0, result.NewCount);
        Assert.True(result.PageEmpty);
    }

    [Fact]
    public async Task IngestInformativosAsync_DedupsByContentHash()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcessAsync(factory.Db, factory.CompanyId);
        factory.Db.ChangeTracker.Clear();

        var body = ReadFixture("informativos.json");

        var first = await ComprasGovIngestion.IngestInformativosAsync(factory.Db, factory.CompanyId, processId, body);
        Assert.Equal(2, first);

        var second = await ComprasGovIngestion.IngestInformativosAsync(factory.Db, factory.CompanyId, processId, body);
        Assert.Equal(0, second);

        Assert.Equal(2, await factory.Db.Informativos.CountAsync());
    }

    [Fact]
    public async Task IngestInformativosAsync_EsclarecimentoRespostaChegandoDepois_CompletaRegistroExistente()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcessAsync(factory.Db, factory.CompanyId);
        factory.Db.ChangeTracker.Clear();

        const string pergunta = """{"tipo":"E","quantidade":1,"permitirInclusao":false,"informativos":[{"tipo":"E","dataHoraInclusao":"2026-09-08T14:20:20.748601","mensagem":"Pode usar controladora dedicada?"}]}""";
        var novos = await ComprasGovIngestion.IngestInformativosAsync(factory.Db, factory.CompanyId, processId, pergunta);
        Assert.Equal(1, novos);
        Assert.Null((await factory.Db.Informativos.SingleAsync()).Resposta);

        const string comResposta = """{"tipo":"E","quantidade":1,"permitirInclusao":false,"informativos":[{"tipo":"E","dataHoraInclusao":"2026-09-08T14:20:20.748601","mensagem":"Pode usar controladora dedicada?","resposta":"CORRETO O ENTENDIMENTO"}]}""";
        novos = await ComprasGovIngestion.IngestInformativosAsync(factory.Db, factory.CompanyId, processId, comResposta);
        Assert.Equal(0, novos);

        var registro = await factory.Db.Informativos.SingleAsync();
        Assert.Equal("CORRETO O ENTENDIMENTO", registro.Resposta);
    }

    [Theory]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-fase-externa/public/v1/compras/92791905000192026/quadro-informativo/esclarecimentos?captcha=xyz&tamanhoPagina=10&pagina=0", "Informativos")]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-fase-externa/public/v1/compras/92791905000192026/quadro-informativo/impugnacoes?captcha=xyz", "Informativos")]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-fase-externa/public/v1/compras/92791905000192026/quadro-informativo/avisos?captcha=xyz", "Informativos")]
    public void ClassifyUrl_RecognizesQuadroInformativoSubTipos(string url, string expectedKind)
        => Assert.Equal(expectedKind, ComprasGovIngestion.ClassifyUrl(url)?.Kind);

    [Fact]
    public async Task IngestResponsavelOperacaoAsync_UpdatesProcessFields_AndSetsPncpIdOnlyWhenEmpty()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcessAsync(factory.Db, factory.CompanyId);
        factory.Db.ChangeTracker.Clear();

        var body = """
            {"tipoObjeto":"Serviços comuns","dataInicioProposta":"14/09/2026 08:00:00",
             "dataFimProposta":"13/10/2026 10:00:00","dataPrevistaAberturaSessaoPublica":"13/10/2026 10:00:00",
             "responsavelDesignado":null,"ufUasg":"DF","idContratacaoPncp":"15126437000305-1-003593/2026"}
            """;

        var ok = await ComprasGovIngestion.IngestResponsavelOperacaoAsync(factory.Db, processId, body);
        Assert.True(ok);

        var process = await factory.Db.Processes.SingleAsync();
        Assert.Equal("Serviços comuns", process.TipoObjeto);
        Assert.Equal("14/09/2026 08:00:00", process.PeriodoPropostaInicioTexto);
        Assert.Equal("13/10/2026 10:00:00", process.PeriodoPropostaFimTexto);
        Assert.Equal("15126437000305-1-003593/2026", process.PncpId);
        Assert.Null(process.ResponsavelOperacaoNome); // campo ausente no JSON (null), não sobrescreve com lixo

        // Segunda chamada com PncpId diferente não sobrescreve o já preenchido.
        var body2 = body.Replace("15126437000305-1-003593/2026", "00000000000000-1-000001/2026");
        await ComprasGovIngestion.IngestResponsavelOperacaoAsync(factory.Db, processId, body2);
        var updated = await factory.Db.Processes.SingleAsync();
        Assert.Equal("15126437000305-1-003593/2026", updated.PncpId);
    }

    [Fact]
    public async Task RecordApiRequestAsync_NeverPersistsRawUrlOrCaptchaToken()
    {
        using var factory = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcessAsync(factory.Db, factory.CompanyId);
        factory.Db.ChangeTracker.Clear();

        await ComprasGovIngestion.RecordApiRequestAsync(
            factory.Db, processId, "comprasnet-fase-externa", "itens", ApiRequestSource.Extensao,
            200, "{}", null, null, 0);

        var row = await factory.Db.ApiRequests.FirstAsync();
        Assert.Equal(ApiRequestSource.Extensao, row.Source);
        Assert.DoesNotContain("captcha", row.Endpoint, StringComparison.OrdinalIgnoreCase);
        Assert.Null(row.ResponseHeadersJson);
    }

    [Theory]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-fase-externa/public/v1/compras/92791905000192026?captcha=xyz", "Itens")]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-fase-externa/public/v1/compras/92791905000192026/itens/1/detalhamento?captcha=xyz", "Detalhamento")]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-fase-externa/public/v1/compras/92791905000192026/itens/-1/propostas?ordenacao-propostas=V&captcha=xyz", "Propostas")]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-fase-externa/public/v1/compras/92791905000192026/informativos?captcha=xyz", "Informativos")]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-mensagem/v2/chat/92791905000192026?size=10&page=0", "ChatPage")]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-fase-externa/v1/compras/92791905000192026/responsavel-operacao-compra", "ResponsavelOperacao")]
    public void ClassifyUrl_MatchesEachKnownPattern(string url, string expectedKind)
    {
        var result = ComprasGovIngestion.ClassifyUrl(url);

        Assert.NotNull(result);
        Assert.Equal(expectedKind, result!.Value.Kind);
    }

    [Fact]
    public void ClassifyUrl_PrefersSpecificItensSubpathsOverBareItens()
    {
        var detalhamento = ComprasGovIngestion.ClassifyUrl(
            "https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-fase-externa/public/v1/compras/1/itens/1/detalhamento");
        var propostas = ComprasGovIngestion.ClassifyUrl(
            "https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-fase-externa/public/v1/compras/1/itens/1/propostas");

        Assert.Equal("Detalhamento", detalhamento!.Value.Kind);
        Assert.Equal("Propostas", propostas!.Value.Kind);
    }

    [Fact]
    public void ClassifyUrl_ReturnsNull_ForUnrelatedUrl()
    {
        var result = ComprasGovIngestion.ClassifyUrl("https://cnetmobile.estaleiro.serpro.gov.br/analytics/track?event=pageview");

        Assert.Null(result);
    }
}
