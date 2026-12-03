using ComprasMonitor.Collector.Integracao.Cowork;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class CoworkAnaliseTests
{
    private static string Certame() => StubHttpHandler.ReadFixture("certame_925958-PE-52-2026.json");

    [Fact]
    public void Certame_ExemploReal()
    {
        var c = CertameAnalise.Parse(Certame());

        Assert.Equal("925958-PE-52-2026", c.Chave);
        Assert.Equal(1, c.VersaoAnalise);
        Assert.Equal(new DateTimeOffset(2026, 10, 5, 17, 30, 0, TimeSpan.FromHours(-3)), c.GeradoEm);
        Assert.Null(c.ComprasmonitorId);
        Assert.Equal(new DateTimeOffset(2026, 10, 22, 8, 30, 0, TimeSpan.FromHours(-3)), c.Sessao);
        Assert.Equal(new DateTimeOffset(2026, 10, 19, 0, 0, 0, TimeSpan.FromHours(-3)), c.LimiteImpugnacao);

        var item = Assert.Single(c.Itens);
        Assert.Equal("4", item.Numero);
        Assert.Equal(36m, item.Quantidade);
        Assert.Equal("sem_comprovacao", item.Status);
        Assert.Equal(["TP-Link", "Ruckus", "Extreme"], item.Opcoes.Select(o => o.Fabricante));
        Assert.Equal(new CertameAnalise.Contagem(42, 9, 15), item.Opcoes[1].Contagem);
        Assert.Equal(16, item.Opcoes[0].Pendencias.Count);
        Assert.Equal(new CertameAnalise.Oferta(null, null, false), item.Oferta);

        Assert.Equal(5, c.Riscos.Count);
        Assert.Single(c.PendenciasHabilitacao);
        Assert.Equal(3, c.Declaracoes.Count);
        Assert.Empty(c.DocumentosFaltantes);
        Assert.Equal(13m, Assert.Single(c.OportunidadesPortfolio).Quantidade);
    }

    [Fact]
    public void Certame_CamposDesconhecidosIgnorados_EDocumentosFaltantesEmDoisFormatos()
    {
        var c = CertameAnalise.Parse("""
            { "schema_version": "1.3", "campo_novo": {"x": 1}, "versao_analise": "2",
              "documentos_faltantes": [
                { "fabricante": "Ruckus", "tipo": "declaração de garantia", "clausulas": ["2.1", "2.2"], "onde_salvar": "RUCKUS/Garantia", "status": "pendente" },
                "Datasheet TP-Link com TACACS+" ] }
            """);
        Assert.Equal(2, c.VersaoAnalise);
        Assert.Equal(["2.1", "2.2"], c.DocumentosFaltantes[0].Clausulas);
        Assert.Equal("Datasheet TP-Link com TACACS+", c.DocumentosFaltantes[1].Descricao);
    }

    [Theory]
    [InlineData("{ nao é json")]
    [InlineData("""{ "schema_version": "2.0" }""")]
    [InlineData("""{ "chave": "x" }""")]
    [InlineData("[]")]
    public void Certame_InvalidoOuVersaoNaoSuportada(string json)
    {
        Assert.Throws<CoworkJsonException>(() => CertameAnalise.Parse(json));
    }

    [Theory]
    [InlineData("em_analise", AnaliseStatus.EmAnalise)]
    [InlineData("analisado", AnaliseStatus.Analisado)]
    [InlineData("pendente_documentos", AnaliseStatus.PendenteDocumentos)]
    [InlineData("fora_escopo", AnaliseStatus.ForaEscopo)]
    [InlineData("erro", AnaliseStatus.Erro)]
    public void Status_Mapeamento(string valor, AnaliseStatus esperado)
    {
        Assert.Equal(esperado, StatusAnalise.Mapear(valor));
    }

    [Fact]
    public void Status_ExemploDoContrato()
    {
        var s = StatusAnalise.Parse("""
            { "schema_version": "1.0", "comprasmonitor_id": "123", "chave": "925958-PE-52-2026",
              "pncp_id": "25053117000164-1-000207/2026", "versao_analise": 1, "status": "analisado",
              "atualizado_em": "2026-10-05T18:10:00-03:00", "mensagem": "Item 4: 3 opções avaliadas.",
              "arquivos": { "certame": "certame.json", "planilha": "Ponto_a_Ponto.xlsx" } }
            """);
        Assert.Equal(AnaliseStatus.Analisado, s.Status);
        Assert.True(s.TemCertame);
        Assert.Equal("Ponto_a_Ponto.xlsx", s.ArquivoPlanilha);
        Assert.Null(s.ArquivoRelatorio);
        Assert.Throws<CoworkJsonException>(() => StatusAnalise.Parse("""{ "schema_version": "1.0", "status": "pronto" }"""));
    }

    private static (TestDbContextFactory F, Guid ProcessId) Banco()
    {
        var f = new TestDbContextFactory(Guid.NewGuid());
        f.Db.Companies.Add(new Company { Id = f.CompanyId, Name = "T", Document = "1", CoworkSlug = "seger" });
        var p = new Process { Id = Guid.NewGuid(), CompanyId = f.CompanyId, Ano = 2026 };
        f.Db.Processes.Add(p);
        f.Db.SaveChanges();
        return (f, p.Id);
    }

    private static StatusAnalise Status(int versao, AnaliseStatus status) =>
        new(null, null, "925958-PE-52-2026", versao, status, null, $"v{versao}", null, null, null, null);

    [Fact]
    public async Task RegistrarStatus_NaoRegrideVersao()
    {
        var (f, id) = Banco();
        using var _ = f;
        var service = new AnaliseService(f.Db);
        var arquivos = new AnaliseService.ArquivosAnalise("c", "p", "r", null);

        Assert.True(await service.RegistrarStatusAsync(id, Status(2, AnaliseStatus.Analisado), "pasta_v2", arquivos, default));
        Assert.False(await service.RegistrarStatusAsync(id, Status(1, AnaliseStatus.EmAnalise), "pasta_v1", arquivos, default));

        var a = await f.Db.ProcessAnalyses.SingleAsync();
        Assert.Equal((AnaliseStatus.Analisado, 2, "pasta_v2"), (a.Status, a.VersaoAnalise, a.DriveAnaliseFolderId));
        Assert.Equal("r", a.DriveRelatorioFileId);
    }

    [Fact]
    public async Task ImportarCertame_GuardaBruto_EInvalidoViraErroSemExcecao()
    {
        var (f, id) = Banco();
        using var _ = f;
        var service = new AnaliseService(f.Db);
        await service.RegistrarStatusAsync(id, Status(1, AnaliseStatus.Analisado), "pasta", new(null, null, null, null), default);

        Assert.True(await service.ImportarCertameAsync(id, Certame(), default));
        var a = await f.Db.ProcessAnalyses.SingleAsync();
        Assert.Equal(Certame(), a.AnaliseJson);
        Assert.Equal(new DateTimeOffset(2026, 10, 5, 20, 30, 0, TimeSpan.Zero), a.AnaliseAtualizadaEm);

        Assert.False(await service.ImportarCertameAsync(id, "{ quebrado", default));
        a = await f.Db.ProcessAnalyses.SingleAsync();
        Assert.Equal(AnaliseStatus.Erro, a.Status);
        Assert.Contains("certame.json inválido", a.AnaliseErro);
        Assert.Equal(Certame(), a.AnaliseJson); // a última análise válida continua guardada
    }
}
