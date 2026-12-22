using System.Net;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.Integracao.Cowork;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComprasMonitor.UnitTests;

public class AtualizacaoProcessoTests
{
    private const string PncpId = "00394460000141-1-000123/2026";
    private const string Compra = """
        {"numeroControlePNCP":"00394460000141-1-000123/2026","objetoCompra":"Computadores","numeroCompra":"PE-0042","anoCompra":2026,
         "sequencialCompra":123,"modalidadeNome":"Pregão eletrônico","dataEncerramentoProposta":"2026-12-30T10:00:00",
         "orgaoEntidade":{"cnpj":"00394460000141","razaoSocial":"Ministério Teste"},
         "unidadeOrgao":{"codigoUnidade":"U","nomeUnidade":"Administração","ufSigla":"ES"}}
        """;
    private const string Arquivos = """
        [{"url":"https://pncp.gov.br/pncp-api/v1/orgaos/00394460000141/compras/2026/123/arquivos/2","titulo":"edital.pdf","statusAtivo":true}]
        """;

    private static async Task<(TestDbContextFactory F, Guid Id)> Seed(string? comprasGovId, string? pncpId, bool analiseEnviada = false)
    {
        var empresa = Guid.NewGuid();
        var f = new TestDbContextFactory(empresa);
        var id = Guid.NewGuid();
        f.Db.Companies.Add(new Company { Id = empresa, Name = "Teste", Document = "12345678000190", CoworkSlug = "teste" });
        f.Db.Processes.Add(new Process { Id = id, CompanyId = empresa, ComprasGovId = comprasGovId, PncpId = pncpId, Title = "Meu título" });
        if (analiseEnviada)
            f.Db.ProcessAnalyses.Add(new ProcessAnalysis { ProcessId = id, Status = AnaliseStatus.Analisado, EnviadoEm = DateTimeOffset.UtcNow });
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        return (f, id);
    }

    private static AtualizacaoProcesso Servico(TestDbContextFactory f, Guid empresa, StubHttpHandler handler, CoworkOptions cowork)
    {
        var http = new HttpClient(handler);
        return new(f.Db, new ComprasApiSyncService(new ComprasApiClient(http)),
            new PncpImportService(f.Db, new FixedCurrentCompanyAccessor(empresa), new PncpClient(http, new MemoryCache(new MemoryCacheOptions()))),
            new ConnectorProcessSyncService(http), cowork, NullLogger<AtualizacaoProcesso>.Instance);
    }

    /// <summary>API oficial fora do ar não impede o PNCP; documento novo reenvia a análise, como no ciclo automático.</summary>
    [Fact]
    public async Task FalhaDeUmaFonteNaoImpedeAsDemais_EDocumentoNovoReenviaAnalise()
    {
        var (f, id) = await Seed("92791906000192026", PncpId, analiseEnviada: true);
        using var _ = f;
        var empresa = (await f.Db.Processes.AsNoTracking().SingleAsync()).CompanyId;
        var handler = new StubHttpHandler(r => r.RequestUri!.Host != "pncp.gov.br" ? new HttpResponseMessage(HttpStatusCode.BadRequest)
            : StubHttpHandler.Json(r.RequestUri.AbsolutePath.EndsWith("/arquivos") ? Arquivos : Compra));

        var fontes = await Servico(f, empresa, handler, new CoworkOptions(true, null, null, null, null, TimeSpan.Zero)).ExecutarAsync(id);

        Assert.Equal([true, false], fontes!.Select(x => x.Falhou));
        Assert.Contains("1 arquivo(s) novo(s)", fontes![1].Mensagem);
        f.Db.ChangeTracker.Clear();
        var processo = await f.Db.Processes.SingleAsync();
        Assert.Equal("Meu título", processo.Title);
        Assert.Equal("2026-12-30T10:00:00", processo.PncpEncerramentoProposta);
        Assert.Equal(AnaliseStatus.AguardandoEnvio, (await f.Db.ProcessAnalyses.SingleAsync()).Status);
        Assert.Equal(SyncRunStatus.Failed, (await f.Db.SyncRuns.SingleAsync()).Status);
    }

    [Fact]
    public async Task ProcessoSemFonteNaoChamaRede_EDeOutraEmpresaNaoExiste()
    {
        var (f, id) = await Seed(null, null);
        using var _ = f;
        var handler = new StubHttpHandler(_ => throw new InvalidOperationException("não deveria chamar a rede"));
        var servico = Servico(f, Guid.NewGuid(), handler, new CoworkOptions(false, null, null, null, null, TimeSpan.Zero));

        Assert.Empty((await servico.ExecutarAsync(id))!);
        Assert.Empty(handler.Requests);
        Assert.Null(await servico.ExecutarAsync(Guid.NewGuid()));
    }
}
