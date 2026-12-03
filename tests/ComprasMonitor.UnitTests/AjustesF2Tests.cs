using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
using ComprasMonitor.Collector.Opportunities;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Pages.Oportunidades;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static ComprasMonitor.UnitTests.AcompanhamentoNovidadesTests;

namespace ComprasMonitor.UnitTests;

/// <summary>Ajustes da revisão da F2: regressão com a chave desligada, Pendentes, log sem segredo, capacidades, lote e CNPJ.</summary>
public class AjustesF2Tests
{
    private sealed class ListaLogger : ILogger
    {
        public List<string> Linhas { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Linhas.Add(formatter(state, exception) + (exception is null ? "" : " | " + exception));
    }

    // ---- A3: URL ----

    [Fact]
    public void UrlHttp_EscapaEspacoEAcento_ERecusaInvalida()
    {
        var url = PayloadCertame.UrlHttp("https://portal.test/editais/ata final/ação.pdf?q=a b", 2000);
        Assert.NotNull(url);
        Assert.DoesNotContain(' ', url);
        Assert.Contains("%20", url);
        Assert.Contains("%C3%A7%C3%A3o", url);

        Assert.Null(PayloadCertame.UrlHttp("ftp://portal.test/a", 2000));
        Assert.Null(PayloadCertame.UrlHttp("javascript:alert(1)", 2000));
        Assert.Null(PayloadCertame.UrlHttp("https://exa mple.test/", 2000));
        Assert.Null(PayloadCertame.UrlHttp("  ", 2000));
        // O limite vale depois do escape: cada "ç" vira 6 caracteres.
        var longa = "https://portal.test/" + new string('ç', 20);
        Assert.True(longa.Length < 60);
        Assert.Null(PayloadCertame.UrlHttp(longa, 60));
        Assert.NotNull(PayloadCertame.UrlHttp(longa, 200));
    }

    [Fact]
    public void Email_ComNomeNaoVai()
    {
        Assert.Null(typeof(PayloadCertame).GetMethod("EmailValido", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, ["Ana <ana@seger.test>"]));
        Assert.Equal("ana@seger.test", typeof(PayloadCertame).GetMethod("EmailValido", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [" ana@seger.test "]));
    }

    // ---- A5.1: chave desligada mantém o fluxo antigo ----

    [Fact]
    public async Task ChaveDesligada_Participar_CriaProcesso_GravaDecisao_ERedirecionaParaProcesso()
    {
        using var c = ParticiparLicitaCoreTests.Montar(ativo: false);
        var page = ParticiparPaginasTests.Fortes(c, ativo: false);
        var r = await page.OnPostParticiparAsync(c.OppId, null, default);

        var redirect = Assert.IsType<RedirectToPageResult>(r);
        Assert.Equal("/Processos/Details", redirect.PageName);
        Assert.Equal(1, await c.F.Db.Processes.CountAsync());
        Assert.Equal(OpportunityDecisionType.Participar, (await c.F.Db.OpportunityDecisions.SingleAsync()).Decision);
        Assert.Empty(c.F.Db.AcompanhamentosLicitaCore);
        Assert.Empty(c.Http.Requests);
    }

    [Fact]
    public async Task ChaveDesligada_Lote_ECriaProcessos_EDesfazerRemoveADecisao()
    {
        using var c = ParticiparLicitaCoreTests.Montar(ativo: false);
        var page = ParticiparPaginasTests.Fortes(c, ativo: false);
        await page.OnPostLoteAsync([c.OppId], "participar", default);

        Assert.Equal(1, await c.F.Db.Processes.CountAsync());
        Assert.Contains("adicionada(s) aos processos", (string)page.TempData["Ok"]!);
        Assert.Empty(c.F.Db.AcompanhamentosLicitaCore);
        var decisao = await c.F.Db.OpportunityDecisions.AsNoTracking().SingleAsync();

        await page.OnPostDesfazerAsync(decisao.Id, default);
        Assert.Equal(0, await c.F.Db.OpportunityDecisions.CountAsync());
        Assert.Equal(1, await c.F.Db.Processes.CountAsync());
    }

    [Fact]
    public async Task ChaveDesligada_IndexAdicionar_ERedirecionaParaProcesso()
    {
        using var c = ParticiparLicitaCoreTests.Montar(ativo: false);
        var page = new IndexModel(c.F.Db, new ParticiparLicitaCoreTests.AdicionadorFalso(c.F.Db), ParticiparLicitaCoreTests.ExtracaoDeTeste(), c.Participar, AcompanhamentoOptions.Desligado);
        ParticiparPaginasTests.Preparar(page, c.UserId);
        var r = await page.OnPostAdicionarAsync(c.OppId, default);

        Assert.Equal("/Processos/Details", Assert.IsType<RedirectToPageResult>(r).PageName);
        Assert.Equal(1, await c.F.Db.Processes.CountAsync());
        Assert.Empty(c.F.Db.AcompanhamentosLicitaCore);
    }

    // ---- A5.2: Pendentes ----

    [Fact]
    public async Task Pendentes_ProcessoSemAcompanhamentoFicaFora_CanceladoVoltaParaAFila()
    {
        var companyId = Guid.NewGuid();
        using var f = new TestDbContextFactory(companyId);
        f.Db.Companies.Add(new Company { Id = companyId, Name = "Seger", Document = "12345678000195" });
        Opportunity Opp(string ext) => new()
        {
            Id = Guid.NewGuid(), Portal = "comprasgov", Connector = "t", ExternalId = ext, Title = ext, RelevanceScore = 100,
            SessionAt = Agora.AddDays(5), CapturedAt = Agora, FirstSeenAt = Agora, LastSeenAt = Agora, UpdatedAt = Agora,
        };
        var livre = Opp("livre"); var comProcesso = Opp("processo"); var cancelada = Opp("cancelada"); var entregue = Opp("entregue");
        f.Db.Opportunities.AddRange(livre, comProcesso, cancelada, entregue);
        var numero = 0;
        foreach (var o in new[] { comProcesso, cancelada, entregue })
        {
            var p = new Process { Id = Guid.NewGuid(), CompanyId = companyId, Numero = ++numero, Title = o.Title };
            f.Db.Processes.Add(p);
            f.Db.ProcessSources.Add(new ProcessSource { Id = Guid.NewGuid(), ProcessId = p.Id, CompanyId = companyId, Portal = o.Portal, Connector = "t", ExternalProcessId = o.ExternalId, CreatedAt = Agora });
            if (o != comProcesso)
                f.Db.AcompanhamentosLicitaCore.Add(new AcompanhamentoLicitaCore
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, ProcessId = p.Id, LocalTenantId = "12", ResponsavelOrigem = "solicitante", OrgaoChave = "k" + o.ExternalId,
                    EnvioCriacao = o == cancelada ? SituacaoEnvioCriacao.Cancelado : SituacaoEnvioCriacao.Entregue, CriadoEm = Agora, AtualizadoEm = Agora,
                });
        }
        await f.Db.SaveChangesAsync();

        var ids = await f.Db.Opportunities.AsNoTracking().Pendentes(f.Db, Agora).Select(o => o.ExternalId).ToListAsync();
        Assert.Equal(["cancelada", "livre"], ids.Order().ToList());
    }

    // ---- A5.3: log sem texto, token nem segredo ----

    [Fact]
    public async Task Logs_NaoTrazemTextoDaNovidade_TokenNemSegredo()
    {
        using var c = Montar();
        var logger = new ListaLogger();
        var info = Esclarecimento(c.ProcessId);
        info.Mensagem = "TEXTO-SECRETO-DA-PERGUNTA";
        info.Resposta = "TEXTO-SECRETO-DA-RESPOSTA";
        c.F.Db.Informativos.Add(info);
        c.F.Db.ProcessDocuments.Add(new ProcessDocument { Id = Guid.NewGuid(), ProcessId = c.ProcessId, Nome = "Anexo", Url = "https://portal.test/a.pdf", FirstSeenAt = Agora, LastSeenAt = Agora });
        await c.F.Db.SaveChangesAsync();
        await DetectarAsync(c, null, logger);

        var clientes = ClientesLicitaCore.Criar(new HttpClient(new StubHttpHandler(req =>
        {
            var corpo = req.Content!.ReadAsStringAsync().Result;
            if (corpo.Contains("\"tipo\":\"esclarecimento\"")) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (corpo.Contains("\"tipo\":\"documento\"")) return Erro(HttpStatusCode.UnprocessableEntity, "VALIDATION_ERROR");
            if (corpo.Contains("\"tipo\":\"estado\"")) throw new InvalidOperationException("falha inesperada");
            return Ok();
        })), "https://licitacore.test", "TOKEN-XYZ-123", "SEGREDO-HMAC-XYZ-456");
        await new EnvioCertames(Opcoes, logger).EnviarNovidadesAsync(c.F.Db, clientes.Novidades, 100, Agora, default);

        Assert.NotEmpty(logger.Linhas);
        foreach (var linha in logger.Linhas)
        {
            Assert.DoesNotContain("TEXTO-SECRETO", linha);
            Assert.DoesNotContain("TOKEN-XYZ-123", linha);
            Assert.DoesNotContain("SEGREDO-HMAC-XYZ-456", linha);
        }
    }

    // ---- A5.4 / A5.5 ----

    [Fact]
    public async Task AnaliseConcluida_GeraNovidadeAnaliseTecnica_ComPastaUrl()
    {
        using var c = Montar();
        c.F.Db.ProcessAnalyses.Add(new ProcessAnalysis
        {
            ProcessId = c.ProcessId, Status = AnaliseStatus.Analisado, VersaoAnalise = 2, DriveAnaliseFolderId = "pasta-123",
            AnaliseAtualizadaEm = Agora, AtualizadoEm = Agora,
        });
        await c.F.Db.SaveChangesAsync();
        await DetectarAsync(c);

        var n = Assert.Single(await Novidades(c, "analise_tecnica"));
        var dados = JsonNode.Parse(n.PayloadJson)!["novidade"]!["dados"]!;
        Assert.Equal(2, dados["versao"]!.GetValue<int>());
        Assert.Equal("https://drive.google.com/drive/folders/pasta-123", dados["pasta_url"]!.GetValue<string>());
        Assert.Contains("analise_tecnica", JsonNode.Parse(n.PayloadJson)!["acompanhamento"]!["capacidades"]!.AsArray().Select(x => x!.GetValue<string>()));
    }

    [Fact]
    public void Capacidades_Fieb_NaoIncluiResultado()
    {
        var processo = new Process { Id = Guid.NewGuid() };
        var fonte = new ProcessSource { Id = Guid.NewGuid(), ProcessId = processo.Id, Portal = PortalIds.Fieb, Connector = ConnectorIds.FiebProcessos, ExternalProcessId = "1" };
        var capacidades = CapacidadesAcompanhamento.Para(processo, [fonte], false, false);

        Assert.DoesNotContain("resultado", capacidades);
        Assert.Contains("documentos", capacidades);
        Assert.Contains("esclarecimentos", capacidades);
        Assert.DoesNotContain("mensagens_dirigidas", capacidades);
    }

    // ---- A5.6: lote 201 / 503 / 422 ----

    [Fact]
    public async Task Lote_ComRespostasAlternadas_ResumoBateComOsResultados()
    {
        var chamadas = 0;
        using var c = ParticiparLicitaCoreTests.Montar(resposta: _ => (++chamadas) switch
        {
            1 => new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent("""{"status":"created","oportunidade":{"id":1,"public_id":"01JAAAAAAAAAAAAAAAAAAAAAAA"}}""", Encoding.UTF8, "application/json"),
            },
            2 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            _ => Erro(HttpStatusCode.UnprocessableEntity, "VALIDATION_ERROR"),
        });
        var ids = new List<Guid> { c.OppId };
        foreach (var n in new[] { "000124", "000125" })
        {
            var o = new Opportunity
            {
                Id = Guid.NewGuid(), Portal = PortalIds.Pncp, Connector = "t", ExternalId = $"76970326000103-1-{n}/2026", Title = n, BuyerEntity = "MUNICIPIO DE COLORADO", Uf = "PR",
                CapturedAt = Agora, FirstSeenAt = Agora, LastSeenAt = Agora, UpdatedAt = Agora,
            };
            c.F.Db.Opportunities.Add(o);
            ids.Add(o.Id);
        }
        await c.F.Db.SaveChangesAsync();

        var page = ParticiparPaginasTests.Fortes(c);
        var r = await page.OnPostLoteAsync([.. ids], "participar", default);

        Assert.Equal("/Oportunidades/Envios", Assert.IsType<RedirectToPageResult>(r).PageName);
        Assert.Equal(3, chamadas);
        Assert.Equal("1 enviada(s) ao LicitaCore, 1 aguardando envio, 0 requerem o CNPJ do órgão, 1 com falha. Acompanhe em Envios.", (string)page.TempData["Ok"]!);
        var situacoes = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().Select(a => a.EnvioCriacao).ToListAsync();
        Assert.Equal(3, situacoes.Count);
        Assert.Equal(1, situacoes.Count(x => x == SituacaoEnvioCriacao.Entregue));
        Assert.Equal(2, situacoes.Count(x => x == SituacaoEnvioCriacao.Falha));
    }

    // ---- A5.7: espera da extração ----

    private static async Task<Cenario> RequerCnpjAsync(DateTimeOffset solicitadaEm)
    {
        var c = Montar();
        c.F.Db.AcompanhamentosLicitaCore.Where(a => a.Id == c.AcompId).ExecuteUpdate(u => u
            .SetProperty(a => a.EnvioCriacao, SituacaoEnvioCriacao.RequerCnpj).SetProperty(a => a.OrgaoCnpj, (string?)null)
            .SetProperty(a => a.RemotoOpportunityId, (long?)null).SetProperty(a => a.ExtracaoSolicitadaEm, (DateTimeOffset?)solicitadaEm));
        c.F.Db.ChangeTracker.Clear();
        await Task.CompletedTask;
        return c;
    }

    [Fact]
    public async Task RequerCnpj_DepoisDaEspera_NaoChamaOLicitaCore_EmVariosCiclos()
    {
        using var c = await RequerCnpjAsync(Agora.AddMinutes(-60));
        var chamadas = 0;
        var clientes = ClientesLicitaCore.Criar(new HttpClient(new StubHttpHandler(_ => { chamadas++; return Ok(); })), "https://licitacore.test", "tok", "seg");
        var ciclo = new CicloAcompanhamento(Opcoes, NullLogger.Instance);

        for (var i = 0; i < 3; i++)
        {
            await ciclo.ExecutarAsync(c.F.Db, clientes, Agora.AddMinutes(i * 5), default);
            c.F.Db.ChangeTracker.Clear();
        }

        Assert.Equal(0, chamadas);
        Assert.Equal(SituacaoEnvioCriacao.RequerCnpj, (await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync()).EnvioCriacao);
    }

    [Fact]
    public async Task RequerCnpj_ExtracaoConcluidaDentroDaEspera_LiberaEEnvia()
    {
        using var c = await RequerCnpjAsync(Agora.AddMinutes(-5));
        c.F.Db.ExtracoesEditais.Add(new ExtracaoEdital
        {
            Id = Guid.NewGuid(), OpportunityId = c.OppId, Situacao = SituacaoExtracao.DadosEncontrados, ConcluidaEm = Agora, CriadaEm = Agora, OrgaoCnpj = "34028316000103",
        });
        await c.F.Db.SaveChangesAsync();
        var clientes = ClientesLicitaCore.Criar(new HttpClient(new StubHttpHandler(_ => StubHttpHandler.Json(
            """{"status":"created","oportunidade":{"id":50,"public_id":"01JAAAAAAAAAAAAAAAAAAAAAAA"}}"""))), "https://licitacore.test", "tok", "seg");

        var resumo = await new CicloAcompanhamento(Opcoes, NullLogger.Instance).ExecutarAsync(c.F.Db, clientes, Agora, default);

        Assert.Equal(1, resumo.Liberados);
        var a = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync();
        Assert.Equal((SituacaoEnvioCriacao.Entregue, "34028316000103", "extracao"), (a.EnvioCriacao, a.OrgaoCnpj, a.OrgaoCnpjFonte));
    }

    // ---- A5.8: informar CNPJ ----

    [Fact]
    public async Task InformarCnpj_LiberaSoOsDaMesmaChaveDaEmpresa_ENaoMexeNoCadastroDeOrgaos()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        using var f = new TestDbContextFactory(a);
        f.Db.Companies.Add(new Company { Id = a, Name = "A", Document = "12345678000195" });
        using var outra = f.NovoContexto(b);
        outra.Companies.Add(new Company { Id = b, Name = "B", Document = "98765432000198" });
        await outra.SaveChangesAsync();
        var orgao = new OrgaoColetado
        {
            Id = Guid.NewGuid(), Cnpj = "45000000000120", Nome = "ORGAO CAD", Uf = "PR", Municipio = "X", Esfera = EsferaAdministrativa.Municipal,
            Natureza = NaturezaJuridica.AdministracaoDireta, QtdEditais = 1, PrimeiraColetaEm = Agora, UltimaColetaEm = Agora,
        };
        f.Db.OrgaosColetados.Add(orgao);

        int n = 0;
        AcompanhamentoLicitaCore Acomp(ComprasMonitor.Persistence.ComprasMonitorDbContext db, Guid company, string chave)
        {
            var p = new Process { Id = Guid.NewGuid(), CompanyId = company, Numero = ++n };
            db.Processes.Add(p);
            var x = new AcompanhamentoLicitaCore
            {
                Id = Guid.NewGuid(), CompanyId = company, ProcessId = p.Id, LocalTenantId = "12", ResponsavelOrigem = "solicitante", OrgaoChave = chave,
                EnvioCriacao = SituacaoEnvioCriacao.RequerCnpj, CriadoEm = Agora, AtualizadoEm = Agora,
            };
            db.AcompanhamentosLicitaCore.Add(x);
            return x;
        }
        var um = Acomp(f.Db, a, "k1"); var dois = Acomp(f.Db, a, "k1"); var outro = Acomp(f.Db, a, "k2"); var deOutra = Acomp(outra, b, "k1");
        await f.Db.SaveChangesAsync();
        await outra.SaveChangesAsync();

        var (ok, _, liberados) = await ResolucaoCnpjOrgao.InformarAsync(f.Db, a, null, "k1", "ORGAO", "11.222.333/0001-81", Agora, default);

        Assert.True(ok);
        Assert.Equal(2, liberados);
        var situacoes = await f.Db.AcompanhamentosLicitaCore.AsNoTracking().ToDictionaryAsync(x => x.Id, x => (x.EnvioCriacao, x.OrgaoCnpj));
        Assert.Equal((SituacaoEnvioCriacao.Pendente, "11222333000181"), situacoes[um.Id]);
        Assert.Equal((SituacaoEnvioCriacao.Pendente, "11222333000181"), situacoes[dois.Id]);
        Assert.Equal(SituacaoEnvioCriacao.RequerCnpj, situacoes[outro.Id].EnvioCriacao);
        Assert.Equal(SituacaoEnvioCriacao.RequerCnpj, (await outra.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync(x => x.Id == deOutra.Id)).EnvioCriacao);
        var cadastro = await f.Db.OrgaosColetados.AsNoTracking().SingleAsync();
        Assert.Equal(("45000000000120", "ORGAO CAD", 1), (cadastro.Cnpj, cadastro.Nome, cadastro.QtdEditais));
    }
}
