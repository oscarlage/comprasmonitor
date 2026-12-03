using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;
using ComprasMonitor.Collector;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ComprasMonitor.UnitTests;

public class PncpTests
{
    private static PncpClient NewClient(HttpClient http) => new(http, new MemoryCache(new MemoryCacheOptions()));

    private const string Id = "00394460000141-1-000123/2026";
    private const string Compra = """
        {"numeroControlePNCP":"00394460000141-1-000123/2026","objetoCompra":"Aquisição de computadores",
        "numeroCompra":"PE-0042","anoCompra":2026,"sequencialCompra":123,"modalidadeNome":"Pregão eletrônico",
        "dataAberturaProposta":"2026-09-15T08:00:00","dataEncerramentoProposta":"2026-09-30T10:00:00",
        "orgaoEntidade":{"cnpj":"00394460000141","razaoSocial":"Ministério Teste"},
        "unidadeOrgao":{"codigoUnidade":"UNIDADE-X","nomeUnidade":"Administração","ufSigla":"ES"}}
        """;

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
    }
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Search_UsesOfficialFilters_AndMatchesAccentsWithinPage()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal("pncp.gov.br", request.RequestUri!.Host);
            Assert.Contains("dataFinal=20260930", request.RequestUri.Query);
            Assert.Contains("codigoUnidadeAdministrativa=001234", request.RequestUri.Query);
            Assert.Contains("uf=ES", request.RequestUri.Query);
            Assert.Contains("pagina=2", request.RequestUri.Query);
            Assert.DoesNotContain("Termo", request.RequestUri.Query);
            return Json("{\"data\":[" + Compra + "],\"totalPaginas\":3,\"totalRegistros\":101}");
        }));
        var page = await NewClient(http).SearchAsync(new PncpSearch
        { DataInicial = "2026-09-01", DataFinal = "2026-09-30", Uf = "ES", Cnpj = "00394460000141", Unidade = "001234", Pagina = 2, Termo = "aquisicao ministerio" });
        Assert.Single(page.Data);
        Assert.Equal(101, page.TotalRegistros);
        Assert.Equal(3, page.TotalPaginas);
    }

    [Fact]
    public async Task Search_RemovesDuplicatedContratacoes()
    {
        using var http = new HttpClient(new Handler(_ =>
            Json("{\"data\":[" + Compra + "," + Compra + "],\"totalPaginas\":1,\"totalRegistros\":2}")));
        var page = await NewClient(http).SearchAsync(new PncpSearch { DataInicial = "2026-09-01", DataFinal = "2026-09-30" });
        Assert.Equal(Id, Assert.Single(page.Data).NumeroControlePNCP);
    }

    [Fact]
    public async Task Scan_ReadsAllPages_AndRemovesDuplicatesAcrossPages()
    {
        var outra = Compra.Replace("000123/2026", "000124/2026").Replace("\"sequencialCompra\":123", "\"sequencialCompra\":124");
        var paginas = new List<string>();
        using var http = new HttpClient(new Handler(request =>
        {
            paginas.Add(request.RequestUri!.Query);
            var body = request.RequestUri.Query.Contains("pagina=1&") ? Compra : Compra + "," + outra;
            return Json("{\"data\":[" + body + "],\"totalPaginas\":2,\"totalRegistros\":3}");
        }));
        var client = new PncpClient(http, new MemoryCache(new MemoryCacheOptions())) { ScanPageDelay = TimeSpan.Zero };
        var scan = await client.ScanAsync(new PncpSearch { DataInicial = "2026-09-01", DataFinal = "2026-09-30" }, maxPages: 10);
        Assert.Equal(2, paginas.Count);
        Assert.Equal(2, scan.PaginasLidas);
        Assert.False(scan.Truncado);
        Assert.Equal(2, scan.Data.Count);
    }

    [Fact]
    public async Task Scan_KeepsPagesAlreadyRead_WhenRateLimitPersists()
    {
        using var http = new HttpClient(new Handler(request => request.RequestUri!.Query.Contains("pagina=1&")
            ? Json("{\"data\":[" + Compra + "],\"totalPaginas\":3,\"totalRegistros\":3}")
            : new HttpResponseMessage((HttpStatusCode)429)));
        var client = new PncpClient(http, new MemoryCache(new MemoryCacheOptions()))
        { ScanPageDelay = TimeSpan.Zero, ScanRetryDelays = [TimeSpan.Zero] };
        var scan = await client.ScanAsync(new PncpSearch { DataInicial = "2026-09-01", DataFinal = "2026-09-30" }, maxPages: 10);
        Assert.Single(scan.Data);
        Assert.True(scan.Truncado);
        Assert.Contains("Página 2", scan.Interrompido);
    }

    [Fact]
    public void UnitFilter_AllowsOptionalCnpj_AndDatesMustBeValid()
    {
        var query = new PncpSearch { Unidade = "927919" }.Query();
        Assert.DoesNotContain("codigoUnidadeAdministrativa", query);
        Assert.DoesNotContain("cnpj=", query);
        Assert.Throws<ValidationException>(() => new PncpSearch { DataFinal = "2026-02-30" }.Query());
        Assert.Throws<ValidationException>(() => new PncpSearch { DataInicial = "2026-10-01", DataFinal = "2026-09-30" }.Query());
    }

    [Theory]
    [InlineData("2026-09-30T00:00:00", "001234", true)]
    [InlineData("2026-09-30T23:59:59", "1234", true)]
    [InlineData("2026-09-29T23:59:59", "001234", false)]
    [InlineData("2026-10-01T00:00:00", "001234", false)]
    [InlineData("2026-09-30T10:00:00", "999999", false)]
    [InlineData("invalid", "001234", false)]
    public async Task SearchWithoutCnpj_FiltersUnitAndInclusiveDateRange(string closing, string unit, bool expected)
    {
        var fixture = Compra.Replace("2026-09-30T10:00:00", closing).Replace("UNIDADE-X", unit);
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.DoesNotContain("codigoUnidadeAdministrativa", request.RequestUri!.Query);
            Assert.DoesNotContain("cnpj=", request.RequestUri.Query);
            Assert.DoesNotContain("dataInicial=", request.RequestUri.Query);
            return Json("{\"data\":[" + fixture + "],\"totalPaginas\":2,\"totalRegistros\":51}");
        }));
        var result = await NewClient(http).SearchAsync(new PncpSearch
        { DataInicial = "2026-09-30", DataFinal = "2026-09-30", Unidade = "001234" });
        Assert.Equal(expected ? 1 : 0, result.Data.Count);
        Assert.Equal(2, result.TotalPaginas);
        Assert.Equal(51, result.TotalRegistros);
    }

    [Fact]
    public async Task EmptyAndUnavailable_AreDistinct()
    {
        using var empty = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.NoContent)));
        Assert.Empty((await NewClient(empty).SearchAsync(new PncpSearch())).Data);
        using var failed = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await Assert.ThrowsAsync<HttpRequestException>(() => NewClient(failed).SearchAsync(new PncpSearch()));
        using var html = new HttpClient(new Handler(_ => Json("<html>indisponível</html>")));
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => NewClient(html).SearchAsync(new PncpSearch()));
    }

    [Theory]
    [InlineData("../../etc")]
    [InlineData("https://example.com")]
    [InlineData("00394460000141-1-000000/2026")]
    public async Task InvalidIdentity_IsRejectedBeforeNetwork(string id)
    {
        using var http = new HttpClient(new Handler(_ => throw new Exception("Não deveria acessar a rede")));
        await Assert.ThrowsAsync<ValidationException>(() => NewClient(http).GetCompraAsync(id));
    }

    [Fact]
    public async Task Detail_MustMatchRequestedIdentity()
    {
        using var http = new HttpClient(new Handler(_ => Json(Compra)));
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => NewClient(http).GetCompraAsync(Id.Replace("000123", "000124")));
    }

    [Fact]
    public async Task Import_IsIdempotent_AndDoesNotInventComprasGovCodes()
    {
        var company = Guid.NewGuid();
        using var factory = new TestDbContextFactory(company);
        factory.Db.Companies.Add(new Company { Id = company, Name = "Teste", Document = "12345678000190" });
        await factory.Db.SaveChangesAsync();
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/arquivos")) return Json("[]");
            Assert.Equal("/api/consulta/v1/orgaos/00394460000141/compras/2026/123", request.RequestUri.AbsolutePath);
            return Json(Compra);
        }));
        var service = new PncpImportService(factory.Db, new FixedCurrentCompanyAccessor(company), NewClient(http));
        var first = await service.ImportAsync(Id);
        Assert.Equal(first, await service.ImportAsync(Id));
        var process = await factory.Db.Processes.SingleAsync();
        Assert.Null(process.ComprasGovId);
        Assert.Equal(0, process.Uasg);
        Assert.Equal(0, process.ModalidadeCodigo);
        Assert.Equal("UNIDADE-X", process.PncpUnidadeCodigo);
        Assert.Equal("PE-0042", process.PncpNumeroCompra);
        Assert.Equal(ProcessOrigin.Pncp, process.Origin);
        Assert.Equal(MonitoringStatus.Interesse, process.MonitoringStatus);
        Assert.Null(process.LastSyncAt);
        Assert.Equal("https://pncp.gov.br/app/editais/00394460000141/2026/123", process.PncpUrl);
    }

    [Fact]
    public async Task CriarComDadosDaColeta_SemPncp_DepoisCompletar_PreencheMetadados()
    {
        var company = Guid.NewGuid();
        using var factory = new TestDbContextFactory(company);
        factory.Db.Companies.Add(new Company { Id = company, Name = "Teste", Document = "12345678000190" });
        await factory.Db.SaveChangesAsync();
        var agora = DateTimeOffset.UtcNow;
        var opp = new Opportunity
        {
            Id = Guid.NewGuid(), Portal = PortalIds.Pncp, Connector = ConnectorIds.PncpApi, SourceType = OpportunitySourceType.Processo,
            ExternalId = Id, Title = "Pregão eletrônico PE-0042/2026", Object = "Aquisição de computadores", BuyerEntity = "Ministério Teste",
            ProposalEndAt = new DateTimeOffset(2026, 9, 30, 13, 0, 0, TimeSpan.Zero),
            DetailUrl = "https://pncp.gov.br/app/editais/00394460000141/2026/123",
            CapturedAt = agora, FirstSeenAt = agora, LastSeenAt = agora, UpdatedAt = agora,
        };
        var pncpFora = true;
        using var http = new HttpClient(new Handler(_ => pncpFora ? throw new HttpRequestException("fora") : Json(Compra)));
        var service = new PncpImportService(factory.Db, new FixedCurrentCompanyAccessor(company), NewClient(http));

        var id = await service.CriarComDadosDaColetaAsync(opp);
        Assert.Equal(id, await service.CriarComDadosDaColetaAsync(opp));
        var process = await factory.Db.Processes.SingleAsync();
        Assert.Equal(Id, process.PncpId);
        Assert.Null(process.PncpConsultadoEm);
        Assert.Equal("2026-09-30T10:00:00", process.PncpEncerramentoProposta); // 13:00 UTC = 10:00 Brasília
        Assert.Single(await factory.Db.ProcessSources.Where(s => s.Portal == PortalIds.Pncp).ToListAsync());

        pncpFora = false;
        await service.CompletarAsync(id);
        Assert.NotNull(process.PncpConsultadoEm);
        Assert.Equal("UNIDADE-X", process.PncpUnidadeCodigo);
        Assert.Equal("Pregão eletrônico PE-0042/2026", process.Title);
    }

    [Fact]
    public async Task Import_RegistraLinksDosArquivos_SemBaixar_EIgnoraLinkDeOutroHost()
    {
        var company = Guid.NewGuid();
        using var factory = new TestDbContextFactory(company);
        factory.Db.Companies.Add(new Company { Id = company, Name = "Teste", Document = "12345678000190" });
        await factory.Db.SaveChangesAsync();
        const string arquivos = """
            [{"url":"https://pncp.gov.br/pncp-api/v1/orgaos/00394460000141/compras/2026/123/arquivos/2","titulo":"edital_assinado.pdf",
              "tipoDocumentoNome":"Edital","dataPublicacaoPncp":"2026-08-11T04:00:09","statusAtivo":true},
             {"url":"https://evil.example/x.pdf","titulo":"x.pdf","statusAtivo":true},
             {"url":"https://pncp.gov.br/pncp-api/v1/orgaos/00394460000141/compras/2026/123/arquivos/9","titulo":"inativo.pdf","statusAtivo":false}]
            """;
        var baixouArquivo = false;
        using var http = new HttpClient(new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/arquivos")) return Json(arquivos);
            if (path.Contains("/arquivos/")) baixouArquivo = true;
            return Json(Compra);
        }));
        var service = new PncpImportService(factory.Db, new FixedCurrentCompanyAccessor(company), NewClient(http));

        var id = await service.ImportAsync(Id);

        var doc = await factory.Db.ProcessDocuments.SingleAsync(d => d.ProcessId == id);
        Assert.Equal("edital_assinado.pdf", doc.Nome);
        Assert.Equal("Edital • publicado em 11/08/2026", doc.Info);
        Assert.False(baixouArquivo);
        Assert.Equal(0, await service.SincronizarArquivosAsync(id));
    }

    [Fact]
    public async Task Import_DoesNotReuseAnotherCompanyProcess_AndUniqueIndexProtectsTenant()
    {
        var company = Guid.NewGuid();
        var other = Guid.NewGuid();
        using var factory = new TestDbContextFactory(company);
        factory.Db.Companies.AddRange(new Company { Id = company, Name = "A", Document = "11111111000111" },
            new Company { Id = other, Name = "B", Document = "22222222000122" });
        factory.Db.Processes.Add(new Process { Id = Guid.NewGuid(), CompanyId = other, PncpId = Id });
        await factory.Db.SaveChangesAsync();
        using var http = new HttpClient(new Handler(_ => Json(Compra)));
        await new PncpImportService(factory.Db, new FixedCurrentCompanyAccessor(company), NewClient(http)).ImportAsync(Id);
        Assert.Single(await factory.Db.Processes.ToListAsync());
        Assert.Equal(2, await factory.Db.Processes.IgnoreQueryFilters().CountAsync());
        factory.Db.Processes.Add(new Process { Id = Guid.NewGuid(), CompanyId = company, PncpId = Id });
        await Assert.ThrowsAsync<DbUpdateException>(() => factory.Db.SaveChangesAsync());
    }

    [Theory]
    [InlineData("00394460000141-1-000123/2026", "00394460000141-1-000123/2026")]
    [InlineData("https://pncp.gov.br/app/editais/00394460000141/2026/123", "00394460000141-1-123/2026")]
    [InlineData("https://pncp.gov.br/app/editais/00394460000141/2026/123?tab=documentos", "00394460000141-1-123/2026")]
    public void ParseIdOrUrl_AcceptsCanonicalIdAndPublicLink(string input, string expected)
        => Assert.Equal(expected, PncpClient.ParseIdOrUrl(input));

    [Theory]
    [InlineData("")]
    [InlineData("qualquer coisa")]
    [InlineData("https://example.com/editais/00394460000141/2026/123")]
    public void ParseIdOrUrl_RejectsAnythingElse(string input)
        => Assert.Throws<ValidationException>(() => PncpClient.ParseIdOrUrl(input));

    /// <summary>Formato real observado na listagem de participações (ver
    /// docs/descoberta-processos-empresa.md) — regressão do bug que quebrava /Processos
    /// inteira quando esse valor era gravado sem conversão em Process.PncpId.</summary>
    [Theory]
    [InlineData("0716169900011010000402025", "07161699000110-1-000040/2025")]
    [InlineData("0039467600010710000672025", "00394676000107-1-000067/2025")]
    public void FromChaveCompraPncp_ConvertsCompactFormToCanonical(string chave, string expected)
        => Assert.Equal(expected, PncpClient.FromChaveCompraPncp(chave));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("muito curto")]
    [InlineData("00394676000107-1-000067/2025")] // já canônico, não compacto
    [InlineData("003946760001072000067202X")] // não numérico
    public void FromChaveCompraPncp_ReturnsNullInsteadOfThrowing(string? chave)
        => Assert.Null(PncpClient.FromChaveCompraPncp(chave));

    [Fact]
    public async Task LinkExisting_AttachesPncpDataToAlreadyCadastradoProcess()
    {
        var company = Guid.NewGuid();
        using var factory = new TestDbContextFactory(company);
        factory.Db.Companies.Add(new Company { Id = company, Name = "Teste", Document = "12345678000190" });
        var processo = new Process { Id = Guid.NewGuid(), CompanyId = company, ComprasGovId = "92791905000192026" };
        factory.Db.Processes.Add(processo);
        await factory.Db.SaveChangesAsync();

        using var http = new HttpClient(new Handler(_ => Json(Compra)));
        var service = new PncpImportService(factory.Db, new FixedCurrentCompanyAccessor(company), NewClient(http));
        await service.LinkExistingAsync(processo.Id, "https://pncp.gov.br/app/editais/00394460000141/2026/123");

        var atualizado = await factory.Db.Processes.SingleAsync();
        Assert.Equal(Id, atualizado.PncpId);
        Assert.Equal("92791905000192026", atualizado.ComprasGovId);
        Assert.Equal("https://pncp.gov.br/app/editais/00394460000141/2026/123", atualizado.PncpUrl);
        Assert.Equal(PortalIds.Pncp, (await factory.Db.ProcessSources.SingleAsync(s => s.Portal == PortalIds.Pncp)).Portal);
    }

    [Fact]
    public async Task LinkExisting_RejectsWhenAlreadyLinkedOrDuplicate()
    {
        var company = Guid.NewGuid();
        using var factory = new TestDbContextFactory(company);
        factory.Db.Companies.Add(new Company { Id = company, Name = "Teste", Document = "12345678000190" });
        var jaVinculado = new Process { Id = Guid.NewGuid(), CompanyId = company, PncpId = Id };
        var outro = new Process { Id = Guid.NewGuid(), CompanyId = company, ComprasGovId = "92791905000192026" };
        factory.Db.Processes.AddRange(jaVinculado, outro);
        await factory.Db.SaveChangesAsync();

        using var http = new HttpClient(new Handler(_ => throw new Exception("Não deveria acessar a rede")));
        var service = new PncpImportService(factory.Db, new FixedCurrentCompanyAccessor(company), NewClient(http));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.LinkExistingAsync(jaVinculado.Id, Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.LinkExistingAsync(outro.Id, Id));
    }
}
