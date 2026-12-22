using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class IngestEndpointTests
{
    private const string Compra = "92791905000192026";
    private static async Task<Guid> Seed(TestDbContextFactory factory)
    {
        var id = Guid.NewGuid();
        factory.Db.Companies.Add(new Company { Id = factory.CompanyId, Name = "Teste", Document = "12345678000190" });
        factory.Db.Processes.Add(new Process { Id = id, CompanyId = factory.CompanyId, ComprasGovId = Compra });
        await factory.Db.SaveChangesAsync();
        return id;
    }
    private static IngestCaptura Capture(string path, string body, int status = 200) => new(path, status, body, DateTimeOffset.UtcNow);

    [Fact]
    public async Task RelativeChat206_PersistsUtc_AndReplayDoesNotDuplicate()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var capture = Capture($"/comprasnet-mensagem/v2/chat/{Compra}?size=10&page=3&captcha=secret",
            """[{"chaveMensagemNaOrigem":"7e54824b-6d8e-4385-97db-bcb78b34232a","texto":"Retomaremos amanhã","categoria":"9","dataHora":"2026-09-14 12:44:11.075"}]""", 206);
        var result = Assert.IsType<Ok<IngestResponse>>(await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [capture]), default));
        Assert.DoesNotContain("secret", result.Value!.Resultados[0].Url);
        var message = await f.Db.Messages.SingleAsync();
        Assert.Equal(DateTimeKind.Utc, message.DataHoraPortal.Kind);
        Assert.Equal(new DateTime(2026, 9, 14, 15, 44, 11, 75, DateTimeKind.Utc), message.DataHoraPortal);
        Assert.Equal("chat?page=3", (await f.Db.ApiRequests.SingleAsync()).Endpoint);
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [capture]), default);
        Assert.Single(await f.Db.Messages.ToListAsync());
        Assert.NotNull((await f.Db.Processes.SingleAsync()).LastMessageAt);
    }

    [Fact]
    public async Task GroupAndParticipantProposals_CreateMissingItemsAndParent()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var group = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/itens/-1/propostas",
            """{"numero":-1,"tipo":"G","identificador":"G1","propostasItem":[{"participante":{"identificacao":"12345678000190","nome":"Fornecedor"},"valores":{"valorPropostaInicialOuLances":{"valorCalculado":{"valorTotal":481600}}}}]}""");
        var child = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/em-selecao-fornecedores/participacoes/12345678000190/itens/-1/itens-grupo/propostas",
            """[{"numero":1,"tipo":"S","identificador":"1","descricao":"Wireless","propostaItem":{"participante":{"identificacao":"12345678000190","nome":"Fornecedor"},"marcaFabricante":"Marca","valores":{"valorPropostaInicialOuLances":{"valorCalculado":{"valorUnitario":1600,"valorTotal":480000}}}}}]""");
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [child, group]), default);
        var parent = await f.Db.ProcessItems.SingleAsync(i => i.Numero == -1);
        Assert.Equal(parent.Id, (await f.Db.ProcessItems.SingleAsync(i => i.Numero == 1)).ParentItemId);
        Assert.Equal(2, await f.Db.Proposals.CountAsync());
        Assert.Single(await f.Db.Participants.ToListAsync());
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [child, group]), default);
        Assert.Equal(2, await f.Db.ProcessItems.CountAsync());
        Assert.Equal(2, await f.Db.Proposals.CountAsync());
    }

    [Fact]
    public async Task CertamePorGrupo_ReabrirItemMantemGrupo_ECoberturaIncluiPaginaDoGrupo()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        const string rota = $"/comprasnet-fase-externa/api/public/v1/compras/{Compra}/itens";
        var lista = Capture(rota, """[{"numero":-1,"tipo":"G","identificador":"G1","itensGrupo":[{"numero":1,"tipo":"S","identificador":"1"},{"numero":2,"tipo":"S","identificador":"2"}]}]""");
        // A página do item não informa o grupo.
        var item = Capture($"{rota}/1/propostas", """{"numero":1,"tipo":"S","identificador":"1","propostasItem":[]}""");
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [lista]), default);
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [item]), default);

        var grupo = await f.Db.ProcessItems.SingleAsync(i => i.Tipo == "G");
        Assert.Equal(grupo.Id, (await f.Db.ProcessItems.SingleAsync(i => i.Numero == 1)).ParentItemId);

        await ComprasGovIngestEndpoint.HandleMeusItensAsync(f.Db, Compra, new("1"), default);
        var c = Assert.IsType<Ok<CoberturaResponse>>(await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.Equal([-1, 2], c.ItensPendentes.Where(i => i.FaltaPropostas).Select(i => i.Numero));
        Assert.False(c.ItensPendentes.Single(i => i.Numero == -1).FaltaDetalhamento);
        Assert.Equal([-1, 1], c.MeusItens.Select(i => i.Numero)); // o grupo do item indicado vem junto
        Assert.Equal(2, c.ItensConhecidos); // o grupo não conta: a comparação é com os itens oficiais

        var paginaGrupo = Capture($"{rota}/-1/propostas", """{"numero":-1,"tipo":"G","identificador":"G1","propostasItem":[]}""");
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [paginaGrupo]), default);
        c = Assert.IsType<Ok<CoberturaResponse>>(await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.DoesNotContain(c.ItensPendentes, i => i.Numero == -1);
    }

    [Fact]
    public async Task HandleCoberturaAsync_ListaItensPendentesEUltimaCapturaDeChatEInformativos()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var itens = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}",
            """{"grupos":[],"itens":[{"numero":1,"tipo":"I","identificador":"1","descricao":"Item avulso"}]}""");
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [itens]), default);

        var coberturaInicial = Assert.IsType<Ok<CoberturaResponse>>(
            await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.Null(coberturaInicial.ChatUltimaCapturaEm);
        Assert.Null(coberturaInicial.InformativosUltimaCapturaEm);
        var pendente = Assert.Single(coberturaInicial.ItensPendentes);
        Assert.True(pendente.FaltaDetalhamento);
        Assert.True(pendente.FaltaPropostas);

        var detalhamento = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/itens/1/detalhamento",
            """{"numero":1,"tipo":"I","identificador":"1","descricao":"Item avulso","unidadeFornecimento":"UN"}""");
        var propostas = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/itens/1/propostas", "[]");
        var chat = Capture($"/comprasnet-mensagem/v2/chat/{Compra}?page=0", "[]");
        var informativos = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/informativos", "[]");
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [detalhamento, propostas, chat, informativos]), default);

        var coberturaFinal = Assert.IsType<Ok<CoberturaResponse>>(
            await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.Empty(coberturaFinal.ItensPendentes);
        Assert.NotNull(coberturaFinal.ChatUltimaCapturaEm);
        Assert.NotNull(coberturaFinal.InformativosUltimaCapturaEm);
    }

    [Fact]
    public async Task OtherProcess_IsRejectedWithoutWrites()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var result = await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId,
            new(Compra, [Capture("/comprasnet-mensagem/v2/chat/12345605000012026", "[]")]), default);
        Assert.Equal(400, ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode);
        Assert.Empty(await f.Db.ApiRequests.ToListAsync());
    }

    /// <summary>
    /// Uma captura com corpo inválido (ex.: resposta parcial 206 de um endpoint ainda não
    /// mapeado, capturado junto por engano) é reportada individualmente, nunca derruba o
    /// lote inteiro — outras capturas boas do mesmo envio continuam sendo processadas.
    /// </summary>
    [Fact]
    public async Task InvalidJsonBody_IsSkippedIndividually_OtherCapturasStillProcess()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var invalida = Capture($"/comprasnet-mensagem/v2/chat/{Compra}", "<html>");
        var valida = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/informativos",
            """[{"tipo":"A","dataHoraInclusao":"2026-09-15T12:00:00.000000","mensagem":"Aviso"}]""");

        var result = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [invalida, valida]), default));

        var invalidoResultado = Assert.Single(result.Value!.Resultados, r => r.ClassificadoComo == "CorpoInvalido");
        Assert.False(invalidoResultado.Processado);
        var validoResultado = Assert.Single(result.Value.Resultados, r => r.ClassificadoComo == "Informativos");
        Assert.True(validoResultado.Processado);
        Assert.Single(await f.Db.Informativos.ToListAsync());
    }

    /// <summary>
    /// A raiz da compra (endpoint "itens" sem parâmetro de item, reclassificada como "Compra"
    /// quando o corpo tem numeroUasg) precisa ficar auditada em ApiRequests igual às demais —
    /// era a única sem registro, dificultando depurar o que o portal realmente devolve ali.
    /// </summary>
    [Fact]
    public async Task CompraRoot_IsRecordedInApiRequests()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var raiz = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}",
            """{"numeroUasg":155009,"nomeUasg":"HOSPITAL X","objeto":"Objeto teste","modoDisputa":"A","criterioJulgamento":"1"}""");

        var result = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [raiz]), default));

        Assert.Equal("Compra", Assert.Single(result.Value!.Resultados).ClassificadoComo);
        var registrado = Assert.Single(await f.Db.ApiRequests.ToListAsync());
        Assert.Equal("compra", registrado.Endpoint);
        Assert.Contains("HOSPITAL X", registrado.ResponseBody);
        Assert.Equal("HOSPITAL X", (await f.Db.Processes.SingleAsync()).OrgaoNome);
    }
}
