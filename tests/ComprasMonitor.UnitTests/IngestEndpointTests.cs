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

    /// <summary>
    /// Falha isolada por captura: um parser que lança no meio do processamento (aqui,
    /// participante da proposta divergente da URL, depois de o item já ter sido gravado) não
    /// derruba o lote — a gravação parcial dela é desfeita pelo savepoint, ela volta como
    /// "ErroProcessamento" e as capturas válidas, antes e depois dela, são gravadas.
    /// </summary>
    [Fact]
    public async Task ParserQueLanca_EhReportadoIndividualmente_DemaisCapturasSaoGravadas()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        const string participacoes = $"/comprasnet-fase-externa/public/v1/compras/{Compra}/em-selecao-fornecedores/participacoes";
        var invalida = Capture($"{participacoes}/12345678000190/itens/-1/itens-grupo/propostas",
            """[{"numero":7,"tipo":"S","identificador":"7","descricao":"Parcial","propostaItem":{"participante":{"identificacao":"99999999000199","nome":"Outro"},"valores":{"valorPropostaInicialOuLances":{"valorCalculado":{"valorUnitario":1,"valorTotal":1}}}}}]""");
        var chat = Capture($"/comprasnet-mensagem/v2/chat/{Compra}?page=0",
            """[{"chaveMensagemNaOrigem":"0b8f5a9e-1c2d-4e3f-8a9b-0c1d2e3f4a5b","texto":"Bom dia","categoria":"9","dataHora":"2026-09-14 12:44:11.075"}]""");
        var valida = Capture($"{participacoes}/11111111000111/itens/-1/itens-grupo/propostas",
            """[{"numero":1,"tipo":"S","identificador":"1","descricao":"Wireless","propostaItem":{"participante":{"identificacao":"11111111000111","nome":"Fornecedor"},"marcaFabricante":"Marca","valores":{"valorPropostaInicialOuLances":{"valorCalculado":{"valorUnitario":1600,"valorTotal":480000}}}}}]""");

        var result = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [invalida, chat, valida]), default));

        var erro = Assert.Single(result.Value!.Resultados, r => r.ClassificadoComo == "ErroProcessamento");
        Assert.False(erro.Processado);
        Assert.Contains("/participacoes/12345678000190/", erro.Url);
        Assert.Equal(2, result.Value.Resultados.Count(r => r.Processado));

        // A captura que falhou não deixou item parcial nem auditoria; a válida posterior gravou.
        var item = Assert.Single(await f.Db.ProcessItems.ToListAsync());
        Assert.Equal(1, item.Numero);
        Assert.Single(await f.Db.Proposals.ToListAsync());
        Assert.Single(await f.Db.Messages.ToListAsync());
        Assert.Equal(2, await f.Db.ApiRequests.CountAsync());

        // Alterações no Process feitas antes da falha (chat) sobrevivem à limpeza do tracker.
        var process = await f.Db.Processes.AsNoTracking().SingleAsync();
        Assert.NotNull(process.LastMessageAt);
        Assert.NotNull(process.LastSyncAt);
        var syncRun = await f.Db.SyncRuns.SingleAsync();
        Assert.Contains("Participante da proposta diverge da URL.", syncRun.ErrorMessage);
    }
}
