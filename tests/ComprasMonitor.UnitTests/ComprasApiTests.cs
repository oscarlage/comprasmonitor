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
          {"idCompra":"92791906000192026","numeroCompra":"00019","anoCompraPncp":2026,"unidadeOrgaoCodigoUnidade":"927919","codigoModalidade":6,
           "objetoCompra":"Aquisição de material de expediente","orgaoEntidadeRazaoSocial":"ORGAO TESTE"}
        ]}
        """;

    private const string ItensBody = """
        {"resultado":[
          {"idCompra":"92791906000192026","idCompraItem":"9279190600019202600001","numeroItemCompra":1,"numeroItemPncp":1,"numeroGrupo":null,
           "descricaoResumida":"Papel A4","situacaoCompraItem":"1","situacaoCompraItemNome":"Em disputa",
           "quantidade":100,"valorUnitarioEstimado":10.5,"valorTotal":1050.0,"temResultado":false},
          {"idCompra":"92791906000192026","idCompraItem":"9279190600019202600002","numeroItemCompra":2,"numeroItemPncp":2,"numeroGrupo":null,
           "descricaoResumida":"Caneta","situacaoCompraItem":"1","situacaoCompraItemNome":"Homologado",
           "quantidade":50,"valorUnitarioEstimado":2.0,"valorTotal":100.0,"temResultado":true,
           "codFornecedor":"11111111000101","nomeFornecedor":"Fornecedor Alfa","quantidadeResultado":50,
           "valorUnitarioResultado":1.9,"valorTotalResultado":95.0},
          {"idCompra":"92791906000202026","idCompraItem":"9279190600020202600001","numeroItemCompra":1,"numeroItemPncp":1,"numeroGrupo":null,
           "descricaoResumida":"Item de outra compra (mesma UASG)","situacaoCompraItem":"1","situacaoCompraItemNome":"Em disputa",
           "quantidade":1,"valorUnitarioEstimado":1,"valorTotal":1,"temResultado":false}
        ]}
        """;

    /// <summary>
    /// O idCompra da API é o próprio ComprasGovId (17 dígitos) — consulta direta por id, sem
    /// janela de datas, então certame antigo é encontrado igual a um corrente.
    /// </summary>
    [Fact]
    public async Task BuscarContratacaoAsync_QueriesDirectlyByIdCompra()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Contains("1.1_consultarContratacoes_PNCP_14133_Id", request.RequestUri!.AbsolutePath);
            Assert.Contains("tipo=idCompra", request.RequestUri.Query);
            Assert.Contains("codigo=92791906000192026", request.RequestUri.Query);
            Assert.DoesNotContain("dataPublicacao", request.RequestUri.Query);
            return Json(ContratacaoBody);
        }));

        var contratacao = await new ComprasApiClient(http).BuscarContratacaoAsync("92791906000192026");

        Assert.NotNull(contratacao);
        Assert.Equal("92791906000192026", contratacao!.IdCompra);
    }

    [Fact]
    public async Task BuscarContratacaoAsync_ReturnsNull_WhenApiHasNoResult()
    {
        using var http = new HttpClient(new Handler(_ => Json("""{"resultado":[],"totalRegistros":0}""")));

        var contratacao = await new ComprasApiClient(http).BuscarContratacaoAsync("92791906000992026");

        Assert.Null(contratacao);
    }

    /// <summary>
    /// Regressão de 24/09/2026: a listagem por UASG (2_consultarItensContratacoes) exige
    /// dataInclusaoPncpInicial/Final e respondia 404 sem elas — nenhum item era gravado.
    /// idCompraItem tem 22 dígitos (não cabe em long), por isso é string.
    /// </summary>
    [Fact]
    public async Task BuscarItensAsync_QueriesByIdCompra_AndKeepsOnlyThatContratacao()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Contains("2.1_consultarItensContratacoes_PNCP_14133_Id", request.RequestUri!.AbsolutePath);
            Assert.Contains("codigo=92791906000192026", request.RequestUri.Query);
            return Json(ItensBody);
        }));

        var itens = await new ComprasApiClient(http).BuscarItensAsync("92791906000192026");

        Assert.Equal(2, itens.Count);
        Assert.All(itens, i => Assert.Equal("92791906000192026", i.IdCompra));
        Assert.Contains(itens, i => i.IdCompraItem == "9279190600019202600001");
    }

    /// <summary>Formato real de dataResultado (espaço, sem fuso) — quebrava a desserialização.</summary>
    [Fact]
    public async Task BuscarItensAsync_ParsesDatesWithoutOffset_AsBrasiliaTime()
    {
        using var http = new HttpClient(new Handler(_ => Json("""
            {"resultado":[{"idCompra":"92791906000192026","idCompraItem":"9279190600019202600001",
              "dataResultado":"2024-02-09 00:00:00.0000000","dataAtualizacaoPncp":"2025-03-17T20:57:14"}]}
            """)));

        var item = Assert.Single(await new ComprasApiClient(http).BuscarItensAsync("92791906000192026"));

        Assert.Equal(new DateTimeOffset(2024, 2, 9, 3, 0, 0, TimeSpan.Zero), item.DataResultado);
        Assert.Equal(new DateTimeOffset(2025, 3, 17, 23, 57, 14, TimeSpan.Zero), item.DataAtualizacaoPncp);
    }

    /// <summary>Regressão de 24/09/2026: a API repetiu o mesmo idCompraItem na resposta e o
    /// upsert tentou inserir duas vezes (violação do índice único).</summary>
    [Fact]
    public async Task SyncAsync_ToleratesRepeatedIdCompraItem_InSameResponse()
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

        const string repetidos = """
            {"resultado":[
              {"idCompra":"92791906000192026","idCompraItem":"9279190600019202600001","descricaoResumida":"v1"},
              {"idCompra":"92791906000192026","idCompraItem":"9279190600019202600001","descricaoResumida":"v2"}
            ]}
            """;
        using var http = new HttpClient(new Handler(request =>
            request.RequestUri!.AbsolutePath.Contains("consultarContratacoes") ? Json(ContratacaoBody) : Json(repetidos)));

        await new ComprasApiSyncService(new ComprasApiClient(http)).SyncAsync(factory.Db, processId);

        var item = await factory.Db.ItensOficiais.SingleAsync();
        Assert.Equal("v2", item.DescricaoResumida);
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
            request.RequestUri!.AbsolutePath.Contains("consultarContratacoes") ? Json(ContratacaoBody) : Json(ItensBody)));
        var service = new ComprasApiSyncService(new ComprasApiClient(http));

        var first = await service.SyncAsync(factory.Db, processId);
        Assert.Equal(2, first);
        Assert.Equal(0, await factory.Db.ProcessItems.CountAsync()); // nunca toca ProcessItem

        var vencedor = await factory.Db.ItensOficiais.SingleAsync(i => i.TemResultado);
        Assert.Equal("Fornecedor Alfa", vencedor.FornecedorNome);
        Assert.Equal(95.0m, vencedor.ValorTotalResultado);

        var processo = await factory.Db.Processes.SingleAsync(p => p.Id == processId);
        Assert.Equal("Aquisição de material de expediente", processo.Object); // completa campo em branco
        Assert.Equal("ORGAO TESTE", processo.OrgaoNome);

        var second = await service.SyncAsync(factory.Db, processId);
        Assert.Equal(2, second);
        Assert.Equal(2, await factory.Db.ItensOficiais.CountAsync()); // upsert, não duplica
    }
}
