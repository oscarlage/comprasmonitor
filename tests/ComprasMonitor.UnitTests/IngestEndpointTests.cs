using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class IngestEndpointTests
{
    private const string Compra = "92791905000192026";
    private static async Task<Guid> Seed(TestDbContextFactory factory)
    {
        var id = Guid.NewGuid();
        factory.Db.Companies.Add(new Company { Id = factory.CompanyId, Name = "Teste", Document = "12345678000190" });
        factory.Db.Processes.Add(new Process { Id = id, CompanyId = factory.CompanyId, ComprasGovId = Compra });
        await factory.Db.SaveChangesAsync();
        return id;
    }
    private static IngestCaptura Capture(string path, string body, int status = 200) => new(path, status, body, DateTimeOffset.UtcNow);

    [Fact]
    public async Task RelativeChat206_PersistsUtc_AndReplayDoesNotDuplicate()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var capture = Capture($"/comprasnet-mensagem/v2/chat/{Compra}?size=10&page=3&captcha=secret",
            """[{"chaveMensagemNaOrigem":"7e54824b-6d8e-4385-97db-bcb78b34232a","texto":"Retomaremos amanhã","categoria":"9","dataHora":"2026-09-14 12:44:11.075"}]""", 206);
        var result = Assert.IsType<Ok<IngestResponse>>(await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [capture]), default));
        Assert.DoesNotContain("secret", result.Value!.Resultados[0].Url);
        var message = await f.Db.Messages.SingleAsync();
        Assert.Equal(DateTimeKind.Utc, message.DataHoraPortal.Kind);
        Assert.Equal(new DateTime(2026, 9, 14, 15, 44, 11, 75, DateTimeKind.Utc), message.DataHoraPortal);
        Assert.Equal("chat?page=3", (await f.Db.ApiRequests.SingleAsync()).Endpoint);
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [capture]), default);
        Assert.Single(await f.Db.Messages.ToListAsync());
        Assert.NotNull((await f.Db.Processes.SingleAsync()).LastMessageAt);
    }

    [Fact]
    public async Task GroupAndParticipantProposals_CreateMissingItemsAndParent()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var group = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/itens/-1/propostas",
            """{"numero":-1,"tipo":"G","identificador":"G1","propostasItem":[{"participante":{"identificacao":"12345678000190","nome":"Fornecedor"},"valores":{"valorPropostaInicialOuLances":{"valorCalculado":{"valorTotal":481600}}}}]}""");
        var child = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/em-selecao-fornecedores/participacoes/12345678000190/itens/-1/itens-grupo/propostas",
            """[{"numero":1,"tipo":"S","identificador":"1","descricao":"Wireless","propostaItem":{"participante":{"identificacao":"12345678000190","nome":"Fornecedor"},"marcaFabricante":"Marca","valores":{"valorPropostaInicialOuLances":{"valorCalculado":{"valorUnitario":1600,"valorTotal":480000}}}}}]""");
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [child, group]), default);
        var parent = await f.Db.ProcessItems.SingleAsync(i => i.Numero == -1);
        Assert.Equal(parent.Id, (await f.Db.ProcessItems.SingleAsync(i => i.Numero == 1)).ParentItemId);
        Assert.Equal(2, await f.Db.Proposals.CountAsync());
        Assert.Single(await f.Db.Participants.ToListAsync());
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [child, group]), default);
        Assert.Equal(2, await f.Db.ProcessItems.CountAsync());
        Assert.Equal(2, await f.Db.Proposals.CountAsync());
    }

    [Fact]
    public async Task CertamePorGrupo_ReabrirItemMantemGrupo_ECoberturaIncluiPaginaDoGrupo()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        const string rota = $"/comprasnet-fase-externa/api/public/v1/compras/{Compra}/itens";
        var lista = Capture(rota, """[{"numero":-1,"tipo":"G","identificador":"G1","itensGrupo":[{"numero":1,"tipo":"S","identificador":"1"},{"numero":2,"tipo":"S","identificador":"2"}]}]""");
        // A página do item não informa o grupo.
        var item = Capture($"{rota}/1/propostas", """{"numero":1,"tipo":"S","identificador":"1","propostasItem":[]}""");
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [lista]), default);
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [item]), default);

        var grupo = await f.Db.ProcessItems.SingleAsync(i => i.Tipo == "G");
        Assert.Equal(grupo.Id, (await f.Db.ProcessItems.SingleAsync(i => i.Numero == 1)).ParentItemId);

        await ComprasGovIngestEndpoint.HandleMeusItensAsync(f.Db, Compra, new("1"), default);
        var c = Assert.IsType<Ok<CoberturaResponse>>(await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.Equal([-1], c.ItensPendentes.Where(i => i.FaltaPropostas).Select(i => i.Numero));
        Assert.False(c.ItensPendentes.Single(i => i.Numero == -1).FaltaDetalhamento);
        Assert.Equal([-1], c.MeusItens.Select(i => i.Numero)); // a página a abrir é a do grupo
        Assert.Equal(2, c.ItensConhecidos); // o grupo não conta: a comparação é com os itens oficiais

        var paginaGrupo = Capture($"{rota}/-1/propostas", """{"numero":-1,"tipo":"G","identificador":"G1","propostasItem":[]}""");
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [paginaGrupo]), default);
        c = Assert.IsType<Ok<CoberturaResponse>>(await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.DoesNotContain(c.ItensPendentes, i => i.Numero == -1);
    }

    /// <summary>Respostas reais do certame 15640305000272026 (22/12/2026): G1 com 5 itens, G2 com 2 e o item 8.</summary>
    [Fact]
    public async Task CertamePorGrupo_ListaSoTrazGrupos_ELePropostasDaAreaDoFornecedor()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        static string Fixture(string nome) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", nome));
        const string publica = $"/comprasnet-fase-externa/api/public/v1/compras/{Compra}";
        const string logada = $"/comprasnet-fase-externa/api/v1/compras/{Compra}";
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [Capture($"{publica}/itens", Fixture("itens_lista_por_grupo.json"))]), default);

        async Task<CoberturaResponse> Cobertura() =>
            Assert.IsType<Ok<CoberturaResponse>>(await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        var c = await Cobertura();
        Assert.Equal(8, c.ItensConhecidos);
        Assert.Equal([("G1", 0, 5), ("G2", 0, 2)], c.GruposIncompletos.Select(g => (g.Identificador, g.Capturados, g.Total)));
        Assert.Equal([-2, -1, 8], c.ItensPendentes.Where(i => i.FaltaPropostas).Select(i => i.Numero));

        const string cnpj = "04287754000125";
        var resposta = Assert.IsType<Ok<IngestResponse>>(await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra,
        [
            Capture($"{logada}/em-selecao-fornecedores/participacoes/{cnpj}/itens/propostas", Fixture("fornecedor_proposta_g1.json"), 206),
            Capture($"{logada}/em-selecao-fornecedores/participacoes/{cnpj}/itens/-1/propostas", Fixture("fornecedor_proposta_g2.json"), 206),
            Capture($"{logada}/itens/em-selecao-fornecedores", "[]"),
        ]), default)).Value!;
        Assert.All(resposta.Resultados, r => Assert.Equal("PropostasFornecedor", r.ClassificadoComo));

        var propostas = await f.Db.Proposals.Include(p => p.ProcessItem).Include(p => p.Participant).ToListAsync();
        Assert.Equal([("G1", 1, 1767920m), ("G2", 2, 1094148m)],
            propostas.OrderBy(p => p.ProcessItem!.Identificador).Select(p => (p.ProcessItem!.Identificador, p.Classificacao!.Value, p.ValorFinalTotal!.Value)));
        Assert.All(propostas, p => Assert.Equal(cnpj, p.Participant!.Identificacao));
        // Só o G1 foi negociado. O valor vale como final e não se perde numa captura sem ele.
        Assert.Equal([1698480m, null], propostas.OrderBy(p => p.ProcessItem!.Identificador).Select(p => p.ValorNegociadoTotal));
        Assert.Equal([1698480m, 1094148m], propostas.OrderBy(p => p.ProcessItem!.Identificador).Select(p => p.TotalVigente));
        var semNegociado = System.Text.RegularExpressions.Regex.Replace(Fixture("fornecedor_proposta_g1.json"),
            "\"valorNegociado\":\\{\"valorCalculado\":\\{[^}]*\\}\\},", "");
        Assert.DoesNotContain("valorNegociado", semNegociado);
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra,
            [Capture($"{logada}/em-selecao-fornecedores/participacoes/{cnpj}/itens/propostas", semNegociado, 206)]), default);
        Assert.Equal(1698480m, (await f.Db.Proposals.AsNoTracking().SingleAsync(p => p.ProcessItem!.Identificador == "G1")).ValorNegociadoTotal);
        Assert.All(await f.Db.ProcessItems.ToListAsync(), i => Assert.Null(i.ParentItemId));
        // A página pública do grupo, com todos os licitantes, continua por abrir.
        Assert.Contains((await Cobertura()).ItensPendentes, i => i.Numero == -2 && i.FaltaPropostas);

        // Sem os itens dos grupos, o estimado do relatório usa o total do grupo.
        var pid = (await f.Db.Processes.SingleAsync()).Id;
        f.Db.ChangeTracker.Clear();
        var r = (await ComprasMonitor.Web.Infrastructure.Relatorio.ProcessoRelatorioBuilder.BuildAsync(f.Db, pid, f.CompanyId))!;
        Assert.Equal(1888503.28m + 1271444.04m + 16259.78m, r.Valores.EstimadoPortal);
    }

    [Fact]
    public async Task Anexos_GravaPorItemEFornecedor_SemDuplicar_EGuardaBrutoSeOFormatoMudar()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        const string rota = $"/comprasnet-fase-externa/api/public/v1/compras/{Compra}/itens/11/participacoes/12345678000190";
        const string um = """{"dataHora":"2026-12-24T13:00:47","localizacao":"x/1","nome":"a1","nomeOriginal":"HABILITACAO.rar","permitidoExcluir":false}""";
        const string dois = """{"dataHora":"2026-12-24T13:06:55","localizacao":"x/2","nome":"a2","nomeOriginal":"CNDT.pdf","permitidoExcluir":false}""";
        async Task<IngestResultado> Enviar(string caminho, string corpo) => Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [Capture(caminho, corpo)]), default)).Value!.Resultados.Single();

        Assert.Equal(1, (await Enviar($"{rota}/anexos", $"[{um}]")).Novos);
        var segundo = await Enviar($"{rota}/anexos?captcha=secret", $"[{um},{dois},{dois}]");
        Assert.Equal(("Anexos", true, 1), (segundo.ClassificadoComo, segundo.Processado, segundo.Novos));

        var anexos = (await f.Db.ParticipacaoAnexos.ToListAsync()).OrderBy(a => a.EnviadoEm).ToList();
        Assert.Equal(["HABILITACAO.rar", "CNDT.pdf"], anexos.Select(a => a.Nome));
        Assert.All(anexos, a => Assert.Equal((11, "12345678000190"), (a.ItemNumero, a.ParticipanteIdentificacao)));
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 16, 0, 47, TimeSpan.Zero), anexos[0].EnviadoEm);

        Assert.False((await Enviar($"{rota}/anexos", """[{"arquivo":"novo.pdf"}]""")).Processado);
        Assert.Equal(2, await f.Db.ParticipacaoAnexos.CountAsync());
        Assert.Equal([$"nao-classificado:{rota}/anexos"],
            await f.Db.ApiRequests.Where(r => r.Endpoint.StartsWith("nao-classificado:")).Select(r => r.Endpoint).ToListAsync());
    }

    /// <summary>Respostas reais do certame 20010905004262026 (28/12/2026), fornecedor anonimizado.</summary>
    [Fact]
    public async Task Diligencias_ListaDetalheEMensagens_SemDuplicar()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        static string Fixture(string nome) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", nome));
        const string rota = $"/comprasnet-fase-externa/api/public/v1/compras/{Compra}/itens/11/participacoes/12345678000190/diligencias";
        const string chat = $"/comprasnet-mensagem/api/v1/chat/{Compra}/itens/11/participantes/12345678000190/diligencias";
        async Task<IReadOnlyList<IngestResultado>> Enviar(params IngestCaptura[] capturas) => Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [.. capturas]), default)).Value!.Resultados;
        IngestCaptura[] lote = [Capture(rota, "[]"), Capture(rota, Fixture("diligencias_lista.json")),
            Capture($"{rota}/245774", Fixture("diligencia_detalhe.json")), Capture(chat, Fixture("chat_diligencias_api_v1.json"))];

        var r = await Enviar(lote);
        Assert.All(r, x => Assert.True(x.Processado));
        Assert.Equal([0, 1, 0, 3], r.Select(x => x.Novos!.Value));
        Assert.All(await Enviar(lote), x => Assert.Equal(0, x.Novos));

        var d = await f.Db.Diligencias.SingleAsync();
        Assert.Equal((245774L, 11, "12345678000190", "A"), (d.IdOrigem, d.ItemNumero, d.ParticipanteIdentificacao, d.Situacao));
        Assert.StartsWith("Solicitamos à empresa", d.Motivo);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 14, 44, 5, TimeSpan.Zero), d.CriadaEm!.Value.AddTicks(-(d.CriadaEm.Value.Ticks % TimeSpan.TicksPerSecond)));
        var anexo = await f.Db.ParticipacaoAnexos.SingleAsync();
        Assert.Equal(("Proposta ajustada - item 8 e 11 - Modelo e Garantia.pdf", 245774L, false), (anexo.Nome, anexo.DiligenciaIdOrigem!.Value, anexo.DoOrgao));
        Assert.Equal(3, await f.Db.Messages.CountAsync());

        Assert.False(Assert.Single(await Enviar(Capture(rota, """[{"codigo":1}]"""))).Processado);
    }

    [Theory]
    [InlineData("api/v1/compras/1/itens/em-selecao-fornecedores", "PropostasFornecedor")]
    [InlineData("api/v1/compras/1/em-selecao-fornecedores/itens/-2/propostas", "PropostasFornecedor")]
    [InlineData("api/v1/compras/1/em-selecao-fornecedores/participacoes/2/itens/-2/itens-grupo/propostas", "PropostasParticipante")]
    [InlineData("api/public/v1/compras/1/itens/-2/propostas", "Propostas")]
    public void ClassifyUrl_AreaDoFornecedor(string rota, string esperado) =>
        Assert.Equal(esperado, ComprasMonitor.Collector.ComprasGovIngestion.ClassifyUrl("/comprasnet-fase-externa/" + rota)?.Kind);

    [Fact]
    public async Task HandleCoberturaAsync_ListaItensPendentesEUltimaCapturaDeChatEInformativos()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var itens = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}",
            """{"grupos":[],"itens":[{"numero":1,"tipo":"I","identificador":"1","descricao":"Item avulso"}]}""");
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [itens]), default);

        var coberturaInicial = Assert.IsType<Ok<CoberturaResponse>>(
            await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.Null(coberturaInicial.ChatUltimaCapturaEm);
        Assert.Null(coberturaInicial.InformativosUltimaCapturaEm);
        var pendente = Assert.Single(coberturaInicial.ItensPendentes);
        Assert.True(pendente.FaltaDetalhamento);
        Assert.True(pendente.FaltaPropostas);

        var detalhamento = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/itens/1/detalhamento",
            """{"numero":1,"tipo":"I","identificador":"1","descricao":"Item avulso","unidadeFornecimento":"UN"}""");
        var propostas = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/itens/1/propostas", "[]");
        var chat = Capture($"/comprasnet-mensagem/v2/chat/{Compra}?page=0", "[]");
        var informativos = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/informativos", "[]");
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [detalhamento, propostas, chat, informativos]), default);

        var coberturaFinal = Assert.IsType<Ok<CoberturaResponse>>(
            await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.Empty(coberturaFinal.ItensPendentes);
        Assert.NotNull(coberturaFinal.ChatUltimaCapturaEm);
        Assert.NotNull(coberturaFinal.InformativosUltimaCapturaEm);
    }

    [Fact]
    public async Task OtherProcess_IsRejectedWithoutWrites()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var result = await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId,
            new(Compra, [Capture("/comprasnet-mensagem/v2/chat/12345605000012026", "[]")]), default);
        Assert.Equal(400, ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode);
        Assert.Empty(await f.Db.ApiRequests.ToListAsync());
    }

    /// <summary>
    /// Uma captura com corpo inválido (ex.: resposta parcial 206 de um endpoint ainda não
    /// mapeado, capturado junto por engano) é reportada individualmente, nunca derruba o
    /// lote inteiro — outras capturas boas do mesmo envio continuam sendo processadas.
    /// </summary>
    [Fact]
    public async Task InvalidJsonBody_IsSkippedIndividually_OtherCapturasStillProcess()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var invalida = Capture($"/comprasnet-mensagem/v2/chat/{Compra}", "<html>");
        var valida = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}/informativos",
            """[{"tipo":"A","dataHoraInclusao":"2026-09-15T12:00:00.000000","mensagem":"Aviso"}]""");

        var result = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [invalida, valida]), default));

        var invalidoResultado = Assert.Single(result.Value!.Resultados, r => r.ClassificadoComo == "CorpoInvalido");
        Assert.False(invalidoResultado.Processado);
        var validoResultado = Assert.Single(result.Value.Resultados, r => r.ClassificadoComo == "Informativos");
        Assert.True(validoResultado.Processado);
        Assert.Single(await f.Db.Informativos.ToListAsync());
    }

    /// <summary>
    /// A raiz da compra (endpoint "itens" sem parâmetro de item, reclassificada como "Compra"
    /// quando o corpo tem numeroUasg) precisa ficar auditada em ApiRequests igual às demais —
    /// era a única sem registro, dificultando depurar o que o portal realmente devolve ali.
    /// </summary>
    [Fact]
    public async Task CompraRoot_IsRecordedInApiRequests()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        await Seed(f);
        var raiz = Capture($"/comprasnet-fase-externa/public/v1/compras/{Compra}",
            """{"numeroUasg":155009,"nomeUasg":"HOSPITAL X","objeto":"Objeto teste","modoDisputa":"A","criterioJulgamento":"1"}""");

        var result = Assert.IsType<Ok<IngestResponse>>(
            await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [raiz]), default));

        Assert.Equal("Compra", Assert.Single(result.Value!.Resultados).ClassificadoComo);
        var registrado = Assert.Single(await f.Db.ApiRequests.ToListAsync());
        Assert.Equal("compra", registrado.Endpoint);
        Assert.Contains("HOSPITAL X", registrado.ResponseBody);
        Assert.Equal("HOSPITAL X", (await f.Db.Processes.SingleAsync()).OrgaoNome);
    }
}
