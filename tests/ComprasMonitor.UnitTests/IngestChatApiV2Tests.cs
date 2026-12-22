using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Parsing;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

/// <summary>
/// Regressão do incidente de dez/2026: o portal passou a servir o chat em
/// <c>/comprasnet-mensagem/api/v2/chat/{id}</c> e o classificador só conhecia
/// <c>/comprasnet-mensagem/v2/chat/{id}</c> — toda página voltava "Desconhecido",
/// processado=false, novos=null, mesmo com HTTP 206 e JSON válido. Ver
/// docs/ingest-chat-api-v2.md.
/// </summary>
public class IngestChatApiV2Tests
{
    /// <summary>Identificador do certame em que o problema foi observado em produção.</summary>
    private const string Compra = "15812205004492026";

    private const string PaginaComDuasMensagens = """
        {
          "content": [
            {"chaveMensagemNaOrigem":"0b6f1c3e-1111-4a2b-9c3d-000000000001","identificadorItem":"1","texto":"Convoco o fornecedor a enviar a proposta ajustada.","categoria":"8","dataHora":"2026-12-18 09:15:00.000","tipoRemetente":"0","identificadorRemetente":"158122","identificadorDestinatario":"11111111000101"},
            {"chaveMensagemNaOrigem":"0b6f1c3e-1111-4a2b-9c3d-000000000002","texto":"Sessão suspensa, retorno às 14h.","categoria":"9","dataHora":"2026-12-18 09:20:00.000","tipoRemetente":"0"}
          ],
          "totalElements": 62, "totalPages": 7, "number": 6, "size": 10
        }
        """;

    private static async Task<Guid> Seed(TestDbContextFactory f)
    {
        var id = Guid.NewGuid();
        f.Db.Companies.Add(new Company { Id = f.CompanyId, Name = "Teste", Document = "12345678000190" });
        f.Db.Processes.Add(new Process { Id = id, CompanyId = f.CompanyId, ComprasGovId = Compra });
        await f.Db.SaveChangesAsync();
        return id;
    }

    private static IngestCaptura Capture(string url, string body, int status) => new(url, status, body, DateTimeOffset.UtcNow);

    [Theory]
    [InlineData("/comprasnet-mensagem/api/v2/chat/15812205004492026?page=6")]
    [InlineData("comprasnet-mensagem/api/v2/chat/15812205004492026?page=6")]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-mensagem/api/v2/chat/15812205004492026?size=10&page=6&legadoAsp=false&incluirMensagensCompra=true")]
    [InlineData("/comprasnet-mensagem/api/v2/chat/15812205004492026")]
    [InlineData("/comprasnet-mensagem/api/v2/chat/15812205004492026/?page=1")]
    // Rota anterior — capturas antigas continuam reprocessáveis.
    [InlineData("/comprasnet-mensagem/v2/chat/15812205004492026?page=0")]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-mensagem/v2/chat/15812205004492026?size=10&page=0")]
    public void ClassifyUrl_ReconheceChatNaRotaAtualENaAnterior(string url)
        => Assert.Equal("ChatPage", ComprasGovIngestion.ClassifyUrl(url)?.Kind);

    [Theory]
    [InlineData("/comprasnet-mensagem/api/v2/chat/15812205004492026/anexos")]
    [InlineData("/comprasnet-mensagem/api/v2/chats/15812205004492026")]
    [InlineData("/outro-servico/comprasnet-mensagem-x/api/v2/chat/15812205004492026")]
    public void ClassifyUrl_NaoConfundeOutrasRotasComChat(string url)
        => Assert.NotEqual("ChatPage", ComprasGovIngestion.ClassifyUrl(url)?.Kind);

    [Theory]
    [InlineData("comprasnet-fase-externa/public/v1/compras/15812205004492026/itens/3/propostas", "Propostas")]
    [InlineData("comprasnet-fase-externa/public/v1/compras/15812205004492026/itens/3/detalhamento", "Detalhamento")]
    [InlineData("comprasnet-fase-externa/public/v1/compras/15812205004492026/quadro-informativo/avisos", "Informativos")]
    [InlineData("comprasnet-fase-externa/public/v1/compras/15812205004492026", "Itens")]
    public void ClassifyUrl_AceitaUrlRelativaSemBarraInicial(string url, string esperado)
        => Assert.Equal(esperado, ComprasGovIngestion.ClassifyUrl(url)?.Kind);

    [Theory]
    [InlineData(206)]
    [InlineData(200)]
    public async Task EndpointAtual_ProcessaPersisteEAtualizaCobertura(int httpStatus)
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var captura = Capture($"/comprasnet-mensagem/api/v2/chat/{Compra}?page=6&captcha=segredo", PaginaComDuasMensagens, httpStatus);

        var resposta = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [captura]), default)).Value!;

        var resultado = Assert.Single(resposta.Resultados);
        Assert.Equal("ChatPage", resultado.ClassificadoComo);
        Assert.True(resultado.Processado);
        Assert.Equal(2, resultado.Novos);
        Assert.DoesNotContain("segredo", resultado.Url);
        Assert.Equal($"/comprasnet-mensagem/api/v2/chat/{Compra}?page=6", resultado.Url);

        Assert.Equal(2, await f.Db.Messages.CountAsync());
        Assert.Equal("chat?page=6", (await f.Db.ApiRequests.SingleAsync()).Endpoint);
        var process = await f.Db.Processes.SingleAsync();
        Assert.NotNull(process.LastSyncAt);
        Assert.NotNull(process.LastMessageAt);
        var syncRun = await f.Db.SyncRuns.SingleAsync();
        Assert.Equal(2, syncRun.MessagesNew);

        var cobertura = Assert.IsType<Ok<CoberturaResponse>>(
            await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.NotNull(cobertura.ChatUltimaCapturaEm);

        // Reenvio da mesma página: nada duplicado.
        var reenvio = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [captura]), default)).Value!;
        Assert.Equal(0, Assert.Single(reenvio.Resultados).Novos);
        Assert.Equal(2, await f.Db.Messages.CountAsync());
    }

    [Fact]
    public async Task MesmaMensagemPelaRotaAntigaEPelaAtual_NaoDuplica()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var antiga = Capture($"/comprasnet-mensagem/v2/chat/{Compra}?page=0", PaginaComDuasMensagens, 206);
        var atual = Capture($"https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-mensagem/api/v2/chat/{Compra}?page=0", PaginaComDuasMensagens, 206);

        var resposta = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [antiga, atual]), default)).Value!;

        Assert.All(resposta.Resultados, r => Assert.Equal("ChatPage", r.ClassificadoComo));
        Assert.Equal(2, resposta.Resultados.Sum(r => r.Novos));
        Assert.Equal(2, await f.Db.Messages.CountAsync());
    }

    [Fact]
    public async Task ChaveRepetidaNaMesmaPagina_GravaUmaVez()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        const string corpo = """
            [{"chaveMensagemNaOrigem":"0b6f1c3e-1111-4a2b-9c3d-000000000009","texto":"A","dataHora":"2026-12-18 10:00:00.000"},
             {"chaveMensagemNaOrigem":"0b6f1c3e-1111-4a2b-9c3d-000000000009","texto":"A","dataHora":"2026-12-18 10:00:00.000"}]
            """;

        var resposta = Assert.IsType<Ok<IngestResponse>>(await ComprasGovIngestEndpoint.HandleAsync(
            f.Db, f.CompanyId, new(Compra, [Capture($"/comprasnet-mensagem/api/v2/chat/{Compra}?page=0", corpo, 206)]), default)).Value!;

        Assert.Equal(1, Assert.Single(resposta.Resultados).Novos);
        Assert.Equal(1, await f.Db.Messages.CountAsync());
    }

    /// <summary>
    /// JSON válido fora do formato conhecido não pode virar "processado, 0 novos": é
    /// reportado, guardado com outro nome de endpoint (para reprocessar) e não marca o chat
    /// como capturado na cobertura.
    /// </summary>
    [Theory]
    [InlineData("""{"resultado":[{"id":1,"mensagem":"x"}]}""")]
    [InlineData("""{"content":[{"id":"123","texto":"sem chave GUID"}]}""")]
    [InlineData("""[{"chaveMensagemNaOrigem":"123","texto":"chave não-GUID"}]""")]
    public async Task EstruturaDesconhecida_EReportadaENaoContaNaCobertura(string corpo)
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);

        var resposta = Assert.IsType<Ok<IngestResponse>>(await ComprasGovIngestEndpoint.HandleAsync(
            f.Db, f.CompanyId, new(Compra, [Capture($"/comprasnet-mensagem/api/v2/chat/{Compra}?page=2", corpo, 206)]), default)).Value!;

        var resultado = Assert.Single(resposta.Resultados);
        Assert.Equal("ChatEstruturaDesconhecida", resultado.ClassificadoComo);
        Assert.False(resultado.Processado);
        Assert.Empty(await f.Db.Messages.ToListAsync());
        Assert.Equal("chat-estrutura-desconhecida?page=2", (await f.Db.ApiRequests.SingleAsync()).Endpoint);
        Assert.Null((await f.Db.Processes.SingleAsync()).LastSyncAt);
        var cobertura = Assert.IsType<Ok<CoberturaResponse>>(
            await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.Null(cobertura.ChatUltimaCapturaEm);
    }

    [Theory]
    [InlineData("[]", true, 0)]
    [InlineData("""{"content":[]}""", true, 0)]
    [InlineData("""{"content":[],"totalElements":0}""", true, 0)]
    [InlineData("""{"mensagens":[{"chaveMensagemNaOrigem":"0b6f1c3e-1111-4a2b-9c3d-000000000001","texto":"x"}]}""", true, 1)]
    [InlineData("""{"totalElements":0}""", false, 0)]
    [InlineData("\"texto\"", false, 0)]
    public void ChatParser_Analisar_DistingueFormatoConhecido(string corpo, bool reconhecida, int mensagens)
    {
        var resultado = ChatParser.Analisar(corpo);
        Assert.Equal(reconhecida, resultado.EstruturaReconhecida);
        Assert.Equal(mensagens, resultado.Mensagens.Count);
    }
}

/// <summary>
/// Mesma mudança de rota na fase externa: DiagnosticCaptures de 21/12/2026 mostram
/// /comprasnet-fase-externa/api/v1/..., e nenhum item/proposta do certame era gravado.
/// </summary>
public class IngestFaseExternaApiTests
{
    private const string Compra = "15812205004492026";

    private static async Task Seed(TestDbContextFactory f)
    {
        f.Db.Companies.Add(new Company { Id = f.CompanyId, Name = "Teste", Document = "12345678000190" });
        f.Db.Processes.Add(new Process { Id = Guid.NewGuid(), CompanyId = f.CompanyId, ComprasGovId = Compra });
        await f.Db.SaveChangesAsync();
    }

    private static IngestCaptura Capture(string url, string body, int status = 200) => new(url, status, body, DateTimeOffset.UtcNow);

    [Theory]
    [InlineData("/comprasnet-fase-externa/api/public/v1/compras/15812205004492026", "Itens")]
    [InlineData("/comprasnet-fase-externa/api/public/v1/compras/15812205004492026/itens/3/detalhamento", "Detalhamento")]
    [InlineData("/comprasnet-fase-externa/api/public/v1/compras/15812205004492026/itens/-1/propostas", "Propostas")]
    [InlineData("/comprasnet-fase-externa/api/public/v1/compras/15812205004492026/em-selecao-fornecedores/participacoes/12345678000190/itens/-1/itens-grupo/propostas", "PropostasParticipante")]
    [InlineData("/comprasnet-fase-externa/api/public/v1/compras/15812205004492026/informativos", "Informativos")]
    [InlineData("/comprasnet-fase-externa/api/public/v1/compras/15812205004492026/quadro-informativo/avisos", "Informativos")]
    [InlineData("/comprasnet-fase-externa/api/v1/compras/15812205004492026/responsavel-operacao-compra", "ResponsavelOperacao")]
    public void ClassifyUrl_AceitaPrefixoApiNaFaseExterna(string url, string esperado)
        => Assert.Equal(esperado, ComprasGovIngestion.ClassifyUrl(url)?.Kind);

    [Theory]
    [InlineData("/comprasnet-fase-externa/api/v1/enums")]
    [InlineData("/comprasnet-fase-externa/api/v1/captcha/configuracao")]
    public void ClassifyUrl_IgnoraRotasDeApoioDoPortal(string url)
        => Assert.Null(ComprasGovIngestion.ClassifyUrl(url));

    [Fact]
    public async Task ItensEPropostasNaRotaApi_SaoGravados()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var itens = Capture($"/comprasnet-fase-externa/api/public/v1/compras/{Compra}?captcha=x",
            """{"grupos":[],"itens":[{"numero":1,"tipo":"I","identificador":"1","descricao":"Switch"}]}""");
        var propostas = Capture($"/comprasnet-fase-externa/api/public/v1/compras/{Compra}/itens/1/propostas",
            """{"numero":1,"tipo":"I","identificador":"1","propostasItem":[{"participante":{"identificacao":"12345678000190","nome":"Fornecedor"},"valores":{"valorPropostaInicialOuLances":{"valorCalculado":{"valorTotal":1000}}}}]}""", 206);

        var resposta = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [itens, propostas]), default)).Value!;

        Assert.All(resposta.Resultados, r => Assert.True(r.Processado));
        Assert.Single(await f.Db.ProcessItems.ToListAsync());
        Assert.Single(await f.Db.Proposals.ToListAsync());
    }

    [Fact]
    public async Task CapturaSemClassificador_FicaRegistradaSemQuery()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var desconhecida = Capture($"/comprasnet-fase-externa/public/api/v9/compras/{Compra}/coisa-nova?captcha=segredo&x=1", """{"a":1}""");

        var resposta = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [desconhecida]), default)).Value!;

        var resultado = Assert.Single(resposta.Resultados);
        Assert.Equal("Desconhecido", resultado.ClassificadoComo);
        Assert.False(resultado.Processado);
        var registro = await f.Db.ApiRequests.SingleAsync();
        Assert.Equal($"nao-classificado:/comprasnet-fase-externa/public/api/v9/compras/{Compra}/coisa-nova", registro.Endpoint);
        Assert.Equal("comprasnet-fase-externa", registro.Service);
        Assert.DoesNotContain("segredo", registro.Endpoint);
        Assert.Null((await f.Db.Processes.SingleAsync()).LastSyncAt);
        Assert.Empty(await f.Db.SyncRuns.ToListAsync());
        var cobertura = Assert.IsType<Ok<CoberturaResponse>>(
            await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.Null(cobertura.ChatUltimaCapturaEm);
        Assert.Null(cobertura.InformativosUltimaCapturaEm);
    }
}

/// <summary>Chat filtrado por item (<c>/chat/{id}/itens/{n}</c>), visto em produção em 21/12/2026.</summary>
public class IngestChatItemTests
{
    private const string Compra = "15812205004492026";

    private static string Fixture() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "chat_item_api_v2.json"));

    private static async Task Seed(TestDbContextFactory f)
    {
        f.Db.Companies.Add(new Company { Id = f.CompanyId, Name = "Teste", Document = "12345678000190" });
        f.Db.Processes.Add(new Process { Id = Guid.NewGuid(), CompanyId = f.CompanyId, ComprasGovId = Compra });
        await f.Db.SaveChangesAsync();
    }

    private static IngestCaptura Capture(string url, string body, int status = 200) => new(url, status, body, DateTimeOffset.UtcNow);

    [Theory]
    [InlineData("/comprasnet-mensagem/api/v2/chat/15812205004492026/itens/11", "11")]
    [InlineData("comprasnet-mensagem/api/v2/chat/15812205004492026/itens/11?page=2", "11")]
    [InlineData("https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-mensagem/v2/chat/15812205004492026/itens/G1/", "G1")]
    public void ClassifyUrl_ReconheceChatDoItem(string url, string item)
    {
        var resultado = ComprasGovIngestion.ClassifyUrl(url);
        Assert.Equal("ChatItem", resultado?.Kind);
        Assert.Equal(item, resultado!.Value.Match.Groups["item"].Value);
    }

    [Fact]
    public void ChatParser_ReconheceFormatoDoChatDoItem()
    {
        var pagina = ChatParser.Analisar(Fixture());
        Assert.True(pagina.EstruturaReconhecida);
        Assert.Equal(2, pagina.Mensagens.Count);
        Assert.All(pagina.Mensagens, m => Assert.Equal("11", m.IdentificadorItem));
    }

    [Fact]
    public async Task ChatDoItem_GravaMensagens_SemDuplicarComChatGeral_ESemContarComoChatDoCertame()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var chatItem = Capture($"/comprasnet-mensagem/api/v2/chat/{Compra}/itens/11?captcha=x", Fixture(), 206);

        var resposta = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [chatItem]), default)).Value!;

        var resultado = Assert.Single(resposta.Resultados);
        Assert.Equal("ChatItem", resultado.ClassificadoComo);
        Assert.True(resultado.Processado);
        Assert.Equal(2, resultado.Novos);
        Assert.Equal("chat-item/11?page=0", (await f.Db.ApiRequests.SingleAsync()).Endpoint);
        Assert.Equal(2, (await f.Db.SyncRuns.SingleAsync()).MessagesNew);
        var cobertura = Assert.IsType<Ok<CoberturaResponse>>(
            await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.Null(cobertura.ChatUltimaCapturaEm);

        // As mesmas mensagens chegando depois pelo chat geral não duplicam.
        var chatGeral = Capture($"/comprasnet-mensagem/api/v2/chat/{Compra}?page=0", Fixture(), 206);
        var reenvio = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [chatGeral]), default)).Value!;
        Assert.Equal(0, Assert.Single(reenvio.Resultados).Novos);
        Assert.Equal(2, await f.Db.Messages.CountAsync());
    }

    /// <summary>
    /// Lista paginada de itens vista em 22/12/2026: sem o classificador, só ficavam conhecidos
    /// os itens abertos um a um (6 de 47 no certame observado).
    /// </summary>
    [Fact]
    public async Task ListaDeItensPaginada_CadastraItensEEntraNaCobertura()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var corpo = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "itens_lista_api_v1.json"));
        var rota = $"/comprasnet-fase-externa/api/public/v1/compras/{Compra}/itens";
        var propostas = Capture($"{rota}/2/propostas", "[]", 200);
        IngestCaptura[] lote = [Capture($"{rota}?tamanhoPagina=10&pagina=0&captcha=segredo", corpo, 206), propostas];

        var resposta = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [.. lote]), default)).Value!;

        Assert.Equal("Itens", resposta.Resultados[0].ClassificadoComo);
        Assert.Equal(10, resposta.Resultados[0].Novos);
        Assert.Equal(10, await f.Db.ProcessItems.CountAsync());
        var item2 = await f.Db.ProcessItems.SingleAsync(i => i.Numero == 2);
        Assert.Equal(("I", "Equipamento Wireless", true, 120000m), (item2.Tipo, item2.Descricao, item2.Homologado, item2.ValorEstimadoTotal));

        var cobertura = Assert.IsType<Ok<CoberturaResponse>>(
            await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.Equal(10, cobertura.ItensConhecidos);
        Assert.Equal([1, 3, 4, 5, 6, 7, 8, 9, 10], cobertura.ItensPendentes.Where(i => i.FaltaPropostas).Select(i => i.Numero));

        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [.. lote]), default);
        Assert.Equal(10, await f.Db.ProcessItems.CountAsync());
    }

    /// <summary>
    /// A página de propostas repete o item sem valor estimado nem situação de envio: alternar
    /// entre ela e a lista não apaga dado nem conta como alteração; mudar a fase, sim.
    /// </summary>
    [Fact]
    public async Task ListaEPropostasAlternadas_NaoApagamValorNemAcusamAlteracao()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var id = (await f.Db.Processes.SingleAsync()).Id;
        const string lista = """[{"numero":2,"tipo":"I","identificador":"2","descricao":"Rede","fase":"AE","situacao":"1","homologado":true,"julgHabEncerrada":true,"quantidadeSolicitada":15,"priorizarAbertura":false,"situacaoEnvioResultado":"SP","valorEstimado":8000.0,"valorEstimadoUnitario":8000.0,"valorEstimadoTotal":120000.0}]""";
        const string propostas = """{"numero":2,"tipo":"I","identificador":"2","descricao":"Rede","fase":"AE","situacao":"1","homologado":true,"julgHabEncerrada":true,"quantidadeSolicitada":15,"possuiDiligenciaFinalizada":true,"propostasItem":[]}""";

        await ComprasGovIngestion.IngestItensAsync(f.Db, id, lista);
        Assert.False(Assert.Single(await ComprasGovIngestion.IngestItensAsync(f.Db, id, propostas)).WasChanged);
        var item = await f.Db.ProcessItems.SingleAsync();
        Assert.Equal((120000m, "SP"), (item.ValorEstimadoTotal, item.SituacaoEnvioResultado));
        Assert.False(Assert.Single(await ComprasGovIngestion.IngestItensAsync(f.Db, id, lista)).WasChanged);

        Assert.True(Assert.Single(await ComprasGovIngestion.IngestItensAsync(f.Db, id, lista.Replace("\"AE\"", "\"HE\""))).WasChanged);
        Assert.True(Assert.Single(await ComprasGovIngestion.IngestItensAsync(f.Db, id, lista.Replace("\"AE\"", "\"HE\"").Replace("120000.0", "110000.0"))).WasChanged);
    }
}
