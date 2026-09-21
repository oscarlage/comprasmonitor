using System.Net;
using System.Text;
using ComprasMonitor.Collector;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class ComprasApiTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private const string ContratacaoBody = """
        {"resultado":[
          {"idCompra":123456,"numeroCompra":"00019","anoCompraPncp":2026,"unidadeOrgaoCodigoUnidade":"927919","codigoModalidade":6}
        ]}
        """;

    private const string ItensBody = """
        {"resultado":[
          {"idCompra":123456,"idCompraItem":9001,"numeroItemCompra":1,"numeroItemPncp":1,"numeroGrupo":null,
           "descricaoResumida":"Papel A4","situacaoCompraItem":"1","situacaoCompraItemNome":"Em disputa",
           "quantidade":100,"valorUnitarioEstimado":10.5,"valorTotal":1050.0,"temResultado":false},
          {"idCompra":123456,"idCompraItem":9002,"numeroItemCompra":2,"numeroItemPncp":2,"numeroGrupo":null,
           "descricaoResumida":"Caneta","situacaoCompraItem":"1","situacaoCompraItemNome":"Homologado",
           "quantidade":50,"valorUnitarioEstimado":2.0,"valorTotal":100.0,"temResultado":true,
           "codFornecedor":"11111111000101","nomeFornecedor":"Fornecedor Alfa","quantidadeResultado":50,
           "valorUnitarioResultado":1.9,"valorTotalResultado":95.0},
          {"idCompra":999999,"idCompraItem":8001,"numeroItemCompra":1,"numeroItemPncp":1,"numeroGrupo":null,
           "descricaoResumida":"Item de outra compra (mesma UASG)","situacaoCompraItem":"1","situacaoCompraItemNome":"Em disputa",
           "quantidade":1,"valorUnitarioEstimado":1,"valorTotal":1,"temResultado":false}
        ]}
        """;

    [Fact]
    public async Task BuscarContratacaoAsync_MatchesByNumeroAndAno_IgnoringLeadingZeros()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Contains("unidadeOrgaoCodigoUnidade=927919", request.RequestUri!.Query);
            Assert.Contains("codigoModalidade=6", request.RequestUri.Query);
            return Json(ContratacaoBody);
        }));

        var contratacao = await new ComprasApiClient(http).BuscarContratacaoAsync(927919, 6, 19, 2026);

        Assert.NotNull(contratacao);
        Assert.Equal(123456, contratacao!.IdCompra);
    }

    /// <summary>
    /// Regressão do bug de 21/09/2026: a versão anterior pedia uma janela de ~730 dias
    /// (ano-1 a ano+1), que a API sempre rejeita com HTTP 400 — a sincronização nunca
    /// funcionava de verdade. Nenhuma janela solicitada pode passar de 365 dias.
    /// </summary>
    [Fact]
    public async Task BuscarContratacaoAsync_NeverRequestsWindowLargerThan365Days()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            var query = request.RequestUri!.Query.TrimStart('?').Split('&')
                .Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
            var inicio = DateOnly.Parse(query["dataPublicacaoPncpInicial"]);
            var fim = DateOnly.Parse(query["dataPublicacaoPncpFinal"]);
            Assert.True(fim.DayNumber - inicio.DayNumber <= 365, $"Janela de {inicio} a {fim} excede 365 dias.");
            return Json("""{"resultado":[]}""");
        }));

        await new ComprasApiClient(http).BuscarContratacaoAsync(927919, 6, 19, 2026);
    }

    /// <summary>
    /// A data de publicação no PNCP pode ficar bem depois do "ano" do identificador (caso
    /// real observado em produção: contratação numerada .../2025 só publicada em 05/2026) —
    /// uma janela única de 365 dias em torno do ano pode não bastar; a busca precisa varrer
    /// janelas seguintes até encontrar ou esgotar o intervalo até hoje.
    /// </summary>
    [Fact]
    public async Task BuscarContratacaoAsync_ScansLaterWindows_WhenNotFoundInFirst()
    {
        var chamadas = 0;
        using var http = new HttpClient(new Handler(_ =>
        {
            chamadas++;
            return chamadas == 1 ? Json("""{"resultado":[]}""") : Json(ContratacaoBody);
        }));

        var contratacao = await new ComprasApiClient(http).BuscarContratacaoAsync(927919, 6, 19, 2026);

        Assert.True(chamadas >= 2, "Deveria ter tentado mais de uma janela.");
        Assert.NotNull(contratacao);
    }

    [Fact]
    public async Task BuscarContratacaoAsync_ReturnsNull_WhenNumeroOrAnoDontMatch()
    {
        using var http = new HttpClient(new Handler(_ => Json(ContratacaoBody)));

        var contratacao = await new ComprasApiClient(http).BuscarContratacaoAsync(927919, 6, 99, 2026);

        Assert.Null(contratacao);
    }

    [Fact]
    public async Task BuscarItensAsync_FiltersByIdCompra_ExcludingOtherContratacoesSameUasg()
    {
        using var http = new HttpClient(new Handler(_ => Json(ItensBody)));

        var itens = await new ComprasApiClient(http).BuscarItensAsync(123456, "927919");

        Assert.Equal(2, itens.Count);
        Assert.All(itens, i => Assert.Equal(123456, i.IdCompra));
    }

    [Fact]
    public async Task SyncAsync_UpsertsItensOficiais_SeparateFromProcessItem_AndIsIdempotent()
    {
        var company = Guid.NewGuid();
        using var factory = new TestDbContextFactory(company);
        var processId = Guid.NewGuid();
        factory.Db.Companies.Add(new Company { Id = company, Name = "Teste", Document = "12345678000190" });
        factory.Db.Processes.Add(new Process
        {
            Id = processId, CompanyId = company, Uasg = 927919, ModalidadeCodigo = 6, Numero = 19, Ano = 2026,
            ComprasGovId = "92791906000192026",
        });
        await factory.Db.SaveChangesAsync();
        factory.Db.ChangeTracker.Clear();

        using var http = new HttpClient(new Handler(request =>
            request.RequestUri!.AbsolutePath.Contains("1_consultarContratacoes") ? Json(ContratacaoBody) : Json(ItensBody)));
        var service = new ComprasApiSyncService(new ComprasApiClient(http));

        var first = await service.SyncAsync(factory.Db, processId);
        Assert.Equal(2, first);
        Assert.Equal(0, await factory.Db.ProcessItems.CountAsync()); // nunca toca ProcessItem

        var vencedor = await factory.Db.ItensOficiais.SingleAsync(i => i.TemResultado);
        Assert.Equal("Fornecedor Alfa", vencedor.FornecedorNome);
        Assert.Equal(95.0m, vencedor.ValorTotalResultado);

        var second = await service.SyncAsync(factory.Db, processId);
        Assert.Equal(2, second);
        Assert.Equal(2, await factory.Db.ItensOficiais.CountAsync()); // upsert, não duplica
    }
}
