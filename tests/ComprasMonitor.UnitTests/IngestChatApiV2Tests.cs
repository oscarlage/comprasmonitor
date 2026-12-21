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
