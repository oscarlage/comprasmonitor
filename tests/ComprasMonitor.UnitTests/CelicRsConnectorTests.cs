using System.Net;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector.Opportunities.CelicRs;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.UnitTests;

public class CelicRsConnectorTests
{
    private const string Lotes0535 = "celicrs_lotes_0535_2026.json";

    /// <summary>Pesquisa real (10 editais) com o total trocado e um edital virado leilão.</summary>
    private static string Pesquisa(int total, long? leilaoId = null)
    {
        var json = JsonNode.Parse(StubHttpHandler.ReadFixture("celicrs_pesquisa.json"))!;
        json["iTotalDisplayRecords"] = total;
        foreach (var e in json["data"]!.AsArray())
            if (e!["id"]!.GetValue<long>() == leilaoId)
                e["biddingType"] = "AUCTION";
        return json.ToJsonString();
    }

    private static async Task<string> Form(HttpRequestMessage r) => await r.Content!.ReadAsStringAsync();

    [Fact]
    public async Task DiscoverAsync_PaginaAsDuasJanelasDescartaLeilaoEBuscaLotes()
    {
        var pesquisa = Pesquisa(total: 25, leilaoId: 357018);
        var lotes = StubHttpHandler.ReadFixture(Lotes0535);
        var handler = new StubHttpHandler(r =>
        {
            Assert.Equal("XMLHttpRequest", r.Headers.GetValues("X-Requested-With").Single());
            return StubHttpHandler.Json(r.RequestUri!.AbsolutePath == "/editais/pesquisa.json" ? pesquisa : lotes);
        });
        using var http = new HttpClient(handler);

        var opportunities = await new CelicRsConnector(http, TimeSpan.Zero).DiscoverAsync([], CancellationToken.None);

        var pesquisas = handler.Requests.Where(r => r.RequestUri!.AbsolutePath == "/editais/pesquisa.json").ToList();
        // 25 registros, 10 por página → 3 páginas por janela.
        Assert.Equal(6, pesquisas.Count);
        var forms = await Task.WhenAll(pesquisas.Select(Form));
        Assert.Equal(["start=0", "start=10", "start=20"], forms.Take(3).Select(f => f.Split('&')[1]));
        Assert.All(forms.Take(3), f => Assert.Contains("publicationStartDate=", f));
        Assert.All(forms, f => Assert.Contains("action=filter", f));
        Assert.Contains("startDateFrom=", forms[3]);

        // Mesmos 10 ids em todas as páginas → união por id; o leilão some.
        Assert.Equal(9, opportunities.Count);
        Assert.DoesNotContain(opportunities, o => o.ExternalId == "357018");
        Assert.Equal(9, handler.Requests.Count(r => r.RequestUri!.AbsolutePath == "/editais/internal/lotes.json"));

        var o537 = opportunities.Single(o => o.ExternalId == "357448");
        Assert.Equal("celic-rs", o537.Portal);
        Assert.Equal("celic-rs.editais", o537.Connector);
        Assert.Equal(OpportunitySourceType.Processo, o537.SourceType);
        Assert.Equal("26/1300-0002629-8", o537.ProcessNumber);
        Assert.Equal("Pregão Eletrônico (14.133/21) 0537/2026", o537.Title);
        Assert.Equal("RS", o537.Uf);
        Assert.Equal(OpportunitySphere.Estadual, o537.Sphere);
        Assert.Equal("https://www.compras.rs.gov.br/editais/0537_2026/357448", o537.DetailUrl);
        Assert.StartsWith("Famílias: 0205 BANDEIRAS/FLAMULAS/ACESSORIOS; 0295 ", o537.Description);
        // iTotalRecords = 0 em lotes.json não impede a leitura de data.
        Assert.Equal(8, o537.Items.Count);
        Assert.Equal("ASPIRADOR DE PÓ - PROFISSIONAL 2.400W 220V", o537.Items[0].Description);
    }

    [Fact]
    public async Task DiscoverAsync_RenovaSessaoQuandoRecebeHtmlEInterrompeSePersistir()
    {
        var handler = new StubHttpHandler(r => r.Method == HttpMethod.Get
            ? StubHttpHandler.Html("<html>pesquisar</html>")
            : StubHttpHandler.Html("<html>captcha</html>"));
        using var http = new HttpClient(handler);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new CelicRsConnector(http, TimeSpan.Zero).DiscoverAsync([], CancellationToken.None));

        Assert.Contains("captcha/bloqueio", ex.Message);
        Assert.Single(handler.Requests, r => r.Method == HttpMethod.Get);
        Assert.Equal(2, handler.Requests.Count(r => r.Method == HttpMethod.Post));
    }

    [Fact]
    public async Task DiscoverAsync_RepeteEmErro5xx()
    {
        var chamadas = 0;
        var handler = new StubHttpHandler(r =>
            r.RequestUri!.AbsolutePath == "/editais/pesquisa.json" && chamadas++ == 0
                ? new HttpResponseMessage(HttpStatusCode.BadGateway)
                : StubHttpHandler.Json(r.RequestUri.AbsolutePath == "/editais/pesquisa.json"
                    ? """{"iTotalDisplayRecords":0,"data":[]}"""
                    : StubHttpHandler.ReadFixture(Lotes0535)));
        using var http = new HttpClient(handler);

        var opportunities = await new CelicRsConnector(http, TimeSpan.Zero).DiscoverAsync([], CancellationToken.None);

        Assert.Empty(opportunities);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public void Familias_ExtraiCodigosDoObjeto()
    {
        var objeto = "AQUISIÇÃO DE BENS DA(S) FAMÍLIA(S):\n0205-BANDEIRAS/FLAMULAS/ACESSORIOS;0295-EQUIPAMENTOS/MATERIAIS/ACESSORIOS P/PROJECAO/VIDEO/FOTO/SOM;0420-COMPONENTES P/EQUIPAMENTOS ELETRICOS/ELETRONICOS/ TECNOLOGIA;";

        var familias = CelicRsConnector.Familias(objeto);

        Assert.Equal(["0205", "0295", "0420"], familias.Select(f => f.Codigo));
        Assert.Equal("COMPONENTES P/EQUIPAMENTOS ELETRICOS/ELETRONICOS/ TECNOLOGIA", familias[2].Nome);
        // Última família terminando em ponto (formato do HTML de detalhe).
        Assert.Equal("ELETRODOMESTICOS", CelicRsConnector.Familias("FAMÍLIA(S):\n0285-ELETRODOMESTICOS.").Single().Nome);
    }

    [Theory]
    [InlineData("1792065600000", "2026-10-15T12:00:00Z")]
    [InlineData("\"2026-10-15T09:00:00\"", "2026-10-15T12:00:00Z")]
    [InlineData("null", null)]
    public void DataDoLote_AceitaEpochEIsoDeBrasilia(string json, string? esperado)
    {
        var lote = System.Text.Json.JsonSerializer.Deserialize<CelicLote>($$"""{"id":1,"number":1,"proposalsOpenDate":{{json}}}""")!;
        Assert.Equal(esperado is null ? null : DateTimeOffset.Parse(esperado, System.Globalization.CultureInfo.InvariantCulture), lote.ProposalsOpenDate);
    }

    [Fact]
    public void DataEmFormatoNovo_ErroMostraOValor()
    {
        var ex = Assert.Throws<System.Text.Json.JsonException>(() =>
            System.Text.Json.JsonSerializer.Deserialize<CelicLote>("""{"id":1,"number":1,"startDate":"15/10/2026"}"""));
        Assert.Contains("15/10/2026", ex.Message);
    }

    /// <summary>Resposta real de 28/12/2026, quando as datas viraram texto ISO sem fuso.</summary>
    [Fact]
    public async Task DiscoverAsync_LeDatasIso()
    {
        var pesquisa = StubHttpHandler.ReadFixture("celicrs_pesquisa_iso.json");
        var lotes = StubHttpHandler.ReadFixture(Lotes0535);
        using var http = new HttpClient(new StubHttpHandler(r =>
            StubHttpHandler.Json(r.RequestUri!.AbsolutePath == "/editais/pesquisa.json" ? pesquisa : lotes)));

        var o = (await new CelicRsConnector(http, TimeSpan.Zero).DiscoverAsync([], default)).Single(x => x.ExternalId == "360994");

        Assert.Equal(new DateTimeOffset(2027, 1, 13, 12, 30, 0, TimeSpan.Zero), o.SessionAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 3, 0, 0, TimeSpan.Zero), o.PublishedAt);
        Assert.Equal(TimeSpan.Zero, o.SessionAt!.Value.Offset);
    }

    [Fact]
    public void DescricaoLote_MarcaExclusivoMeEpp()
    {
        var exclusivo = new CelicLote(1, 5, "REFRESQUEIRA COMERCIAL", "EXCLUSIVE_TO_MEEPP", "SCHEDULED", "Recebendo propostas", null, null, null, null);
        var preferencia = exclusivo with { ProcessingType = "PREFERENCE_TO_MEEPP" };
        var suspenso = preferencia with { Status = "SUSPENDED", StatusDescription = "Suspenso" };

        Assert.Equal("REFRESQUEIRA COMERCIAL [Exclusivo ME/EPP]", CelicRsConnector.DescricaoLote(exclusivo));
        Assert.Equal("REFRESQUEIRA COMERCIAL", CelicRsConnector.DescricaoLote(preferencia));
        Assert.Equal("REFRESQUEIRA COMERCIAL [Suspenso]", CelicRsConnector.DescricaoLote(suspenso));
    }

    [Fact]
    public void DetailParser_ExtraiIdentificacaoPncpDocumentosEContato()
    {
        var html = StubHttpHandler.ReadFixture("celicrs_detalhe_0535_2026.html");

        var d = CelicRsDetailParser.Parse(html, CelicRsConnector.BaseUrl);

        Assert.Equal("87958658000199-1-001059/2026", d.PncpId);
        Assert.Equal("https://pncp.gov.br/editais/87958658000199/2026/1059", d.PncpUrl);
        Assert.Equal("Agendado", d.Situacao);
        Assert.Equal("Pregão Eletrônico (14.133/21) - para Registro de Preço", d.Modalidade);
        Assert.True(d.RegistroPrecos);
        Assert.Equal("Menor preço", d.CriterioJulgamento);
        Assert.Equal("Aberto", d.ModoDisputa);
        Assert.Equal("Bens", d.TipoObjeto);
        Assert.Equal(15, d.OrgaosRequisitantes.Count);
        Assert.Equal("PP", d.OrgaosRequisitantes[0]);
        Assert.Equal("(51) 3288-1160 pregoeiros-celic@planejamento.rs.gov.br", d.Contato);

        Assert.NotEmpty(d.Documentos);
        var edital = d.Documentos[0];
        Assert.Equal("EDITAL PE 0535/2026", edital.Name);
        Assert.Equal("Edital e anexos", edital.DocumentType);
        Assert.StartsWith("https://www.compras.rs.gov.br/anexos/905094-", edital.Url);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 12, 29, 0, TimeSpan.Zero), edital.PublishedAt);
        Assert.DoesNotContain(d.Documentos, x => x.Url.Contains('#'));
    }

    [Fact]
    public async Task EnrichDetailAsync_ComplementaComDetalhe()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Html(StubHttpHandler.ReadFixture("celicrs_detalhe_0535_2026.html")));
        using var http = new HttpClient(handler);
        var opportunity = new Domain.Connectors.NormalizedOpportunity
        {
            Portal = "celic-rs", Connector = "celic-rs.editais", SourceType = OpportunitySourceType.Processo, ExternalId = "357444",
            DetailUrl = "https://www.compras.rs.gov.br/editais/0535_2026/357444",
            Description = "Famílias: 0285 ELETRODOMESTICOS",
        };

        var enriched = await new CelicRsConnector(http, TimeSpan.Zero).EnrichDetailAsync(opportunity, CancellationToken.None);

        Assert.Equal("Agendado", enriched.Status);
        Assert.Contains("PNCP: 87958658000199-1-001059/2026", enriched.Description);
        Assert.StartsWith("Famílias: 0285 ELETRODOMESTICOS\n", enriched.Description);
        Assert.StartsWith("PP; DAER; BM", enriched.BuyerUnit);
        Assert.NotEmpty(enriched.Documents);
    }
}
