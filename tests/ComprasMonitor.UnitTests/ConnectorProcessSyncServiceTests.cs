using ComprasMonitor.Collector;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class ConnectorProcessSyncServiceTests
{
    private static (TestDbContextFactory Factory, Guid ProcessId) ProcessoFieb(string externalId)
    {
        var company = Guid.NewGuid();
        var factory = new TestDbContextFactory(company);
        var db = factory.Db;
        db.Companies.Add(new Company { Id = company, Name = "Minha Empresa", Document = "11111111000111" });
        var processo = new Process { Id = Guid.NewGuid(), CompanyId = company, Ano = 2026, Origin = ProcessOrigin.Conector, Title = externalId };
        db.Processes.Add(processo);
        db.ProcessSources.Add(new ProcessSource
        {
            Id = Guid.NewGuid(), ProcessId = processo.Id, CompanyId = company, Portal = PortalIds.Fieb, Connector = ConnectorIds.FiebProcessos,
            ExternalProcessId = externalId, ExternalUrl = $"https://sca.fieb.org.br/processos/{externalId}", CreatedAt = DateTimeOffset.UtcNow,
        });
        db.SaveChanges();
        db.ChangeTracker.Clear();
        return (factory, processo.Id);
    }

    private static ConnectorProcessSyncService Servico(string fixture) =>
        new(new HttpClient(new StubHttpHandler(_ => StubHttpHandler.Html(StubHttpHandler.ReadFixture(fixture)))));

    [Fact]
    public async Task PorLote_GravaLotesItensDatasValorDocumentosEStatus_EhIdempotente()
    {
        var (factory, pid) = ProcessoFieb("PRC260000891");
        using var _ = factory;
        var db = factory.Db;
        var service = Servico("fieb_detalhe_lotes.html");
        var status = new Dictionary<string, string?> { ["PRC260000891"] = "Em recebimento" };

        var r = await service.SyncAsync(db, pid, status);
        db.ChangeTracker.Clear();

        Assert.Equal(new ConnectorProcessSyncService.Resultado(2, 0, 3), r);
        var itens = await db.ProcessItems.Where(i => i.ProcessId == pid).ToListAsync();
        var lote = Assert.Single(itens, i => i.Tipo == "G");
        Assert.Equal("LOT00001", lote.Identificador);
        Assert.Equal("VALOR GLOBAL", lote.Descricao);
        Assert.True(lote.Numero < 0);
        Assert.Equal(2, lote.QtdeItensDoGrupo);
        var filhos = itens.Where(i => i.Tipo == "S").OrderBy(i => i.Identificador).ToList();
        Assert.Equal(["23888", "23889"], filhos.Select(i => i.Identificador));
        Assert.All(filhos, f => Assert.Equal(lote.Id, f.ParentItemId));
        Assert.Equal(14, filhos[0].QuantidadeSolicitada);
        Assert.Equal("Unidade (un)", filhos[0].UnidadeFornecimento);

        var processo = await db.Processes.Include(p => p.Sources).SingleAsync(p => p.Id == pid);
        Assert.Equal("24/09/2026 17:00", processo.PeriodoPropostaInicioTexto);
        Assert.Equal("02/10/2026 14:00", processo.PeriodoPropostaFimTexto);
        Assert.Equal("Por Lote", processo.CriterioJulgamento);
        Assert.Equal(122743m, processo.ValorEstimadoTotal);
        Assert.Equal("SESI · SESI ITAPAGIPE", processo.OrgaoNome);
        Assert.NotNull(processo.LastSyncAt);
        Assert.Equal("Em recebimento", processo.Sources.Single().StatusPortal);
        Assert.Equal(3, await db.ProcessDocuments.CountAsync(d => d.ProcessId == pid));
        var run = await db.SyncRuns.SingleAsync(s => s.ProcessId == pid);
        Assert.Equal(SyncRunOrigens.Conector, run.Origem);
        Assert.Equal(SyncRunStatus.Succeeded, run.Status);

        // Segunda leitura igual: mesmos registros, nada novo.
        var ids = itens.Select(i => i.Id).OrderBy(x => x).ToList();
        var r2 = await service.SyncAsync(db, pid, status);
        db.ChangeTracker.Clear();
        Assert.Equal(new ConnectorProcessSyncService.Resultado(2, 0, 0), r2);
        Assert.Equal(ids, await db.ProcessItems.Where(i => i.ProcessId == pid).Select(i => i.Id).OrderBy(x => x).ToListAsync());
        Assert.Equal(3, await db.ProcessDocuments.CountAsync(d => d.ProcessId == pid));
    }

    [Fact]
    public async Task Esclarecimentos_ViramInformativos_SemDuplicar()
    {
        var (factory, pid) = ProcessoFieb("PRC260000609");
        using var _ = factory;
        var db = factory.Db;
        var service = Servico("fieb_detalhe_esclarecimentos.html");

        var r = await service.SyncAsync(db, pid);
        await service.SyncAsync(db, pid);
        db.ChangeTracker.Clear();

        Assert.Equal(2, r!.EsclarecimentosNovos);
        var informativos = await db.Informativos.Where(i => i.ProcessId == pid).OrderBy(i => i.DataHoraInclusao).ToListAsync();
        Assert.Equal(2, informativos.Count);
        Assert.All(informativos, i => Assert.Equal(ConnectorProcessSyncService.TipoEsclarecimento, i.Tipo));
        var recente = informativos[^1];
        Assert.StartsWith("Prezados, boa tarde!", recente.Mensagem);
        Assert.Equal("Resposta da solicitação nos anexos conforme CIRCULAR 02/2026.", recente.Resposta);
        // Horário de parede do portal, exibido como veio.
        Assert.Equal(new DateTime(2026, 9, 11, 18, 6, 0), DateTime.SpecifyKind(recente.DataHoraInclusao, DateTimeKind.Unspecified));
    }

    [Fact]
    public async Task PaginaSemDados_RegistraFalhaENaoApagaItens()
    {
        var (factory, pid) = ProcessoFieb("PRC260000891");
        using var _ = factory;
        var db = factory.Db;
        await Servico("fieb_detalhe_lotes.html").SyncAsync(db, pid);
        db.ChangeTracker.Clear();

        var quebrada = new ConnectorProcessSyncService(new HttpClient(new StubHttpHandler(_ => StubHttpHandler.Html("<html><body>manutenção</body></html>"))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => quebrada.SyncAsync(db, pid));
        db.ChangeTracker.Clear();

        Assert.Equal(3, await db.ProcessItems.CountAsync(i => i.ProcessId == pid));
        Assert.Contains(await db.SyncRuns.Where(s => s.ProcessId == pid).ToListAsync(), s => s.Status == SyncRunStatus.Failed);
    }

    [Fact]
    public async Task ProcessoSemFonteSuportada_RetornaNull()
    {
        var company = Guid.NewGuid();
        using var factory = new TestDbContextFactory(company);
        factory.Db.Companies.Add(new Company { Id = company, Name = "X", Document = "22222222000122" });
        var processo = new Process { Id = Guid.NewGuid(), CompanyId = company, Ano = 2026, ComprasGovId = "15812205900332024" };
        factory.Db.Processes.Add(processo);
        await factory.Db.SaveChangesAsync();

        Assert.Null(await Servico("fieb_detalhe_lotes.html").SyncAsync(factory.Db, processo.Id));
    }

    [Theory]
    [InlineData("02/10/2026 14:00", "2026-10-02T17:00:00Z")]  // FIEB / Brasília
    [InlineData("2026-09-10T11:00:00", "2026-09-10T14:00:00Z")] // API oficial / PNCP, sem fuso
    [InlineData("2026-09-10T11:00:00Z", "2026-09-10T11:00:00Z")]
    [InlineData("texto qualquer", null)]
    public void DataCertame_LeFormatosDasFontes(string texto, string? esperadoUtc)
    {
        var lido = DataCertame.Ler(texto);
        Assert.Equal(esperadoUtc is null ? null : DateTimeOffset.Parse(esperadoUtc), lido);
    }

    [Fact]
    public void DataCertame_PrefereSessao_DepoisEncerramento_DepoisFimDasPropostas()
    {
        var p = new Process { PeriodoPropostaFimTexto = "02/10/2026 14:00" };
        Assert.Equal(DateTimeOffset.Parse("2026-10-02T17:00:00Z"), DataCertame.De(p));
        p.PncpEncerramentoProposta = "2026-10-01T09:00:00";
        Assert.Equal(DateTimeOffset.Parse("2026-10-01T12:00:00Z"), DataCertame.De(p));
        p.DataPrevistaAberturaSessaoTexto = "30/09/2026 10:00";
        Assert.Equal(DateTimeOffset.Parse("2026-09-30T13:00:00Z"), DataCertame.De(p));
        // O ajuste do usuário vence qualquer fonte, sem apagar o que o portal informou.
        p.DataCertameManual = DateTimeOffset.Parse("2026-10-09T12:30:00Z");
        Assert.Equal(p.DataCertameManual, DataCertame.De(p));
        Assert.Equal(DateTimeOffset.Parse("2026-09-30T13:00:00Z"), DataCertame.DoPortal(p));
    }
}
