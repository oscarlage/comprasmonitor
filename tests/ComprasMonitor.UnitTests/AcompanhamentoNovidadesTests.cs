using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector;
using ComprasMonitor.Collector.IntegracaoLicitaCore;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComprasMonitor.UnitTests;

/// <summary>Detecção e entrega de novidades, encerramento e teto de dias do acompanhamento (F2), sem rede.</summary>
public class AcompanhamentoNovidadesTests
{
    internal static readonly DateTimeOffset Agora = new(2026, 12, 3, 15, 0, 0, TimeSpan.Zero);
    internal static readonly AcompanhamentoOptions Opcoes = AcompanhamentoOptions.Desligado with { Ativo = true };

    internal sealed class Cenario : IDisposable
    {
        public required TestDbContextFactory F { get; init; }
        public required Guid ProcessId { get; init; }
        public required Guid OppId { get; init; }
        public required Guid AcompId { get; init; }
        public void Dispose() => F.Dispose();
    }

    /// <summary>Acompanhamento já entregue, criado ontem; a oportunidade tem sessão daqui a 10 dias.</summary>
    internal static Cenario Montar(DateTimeOffset? sessao = null)
    {
        var companyId = Guid.NewGuid();
        var f = new TestDbContextFactory(companyId);
        f.Db.Companies.Add(new Company { Id = companyId, Name = "Seger", Document = "12345678000195" });
        var opp = new Opportunity
        {
            Id = Guid.NewGuid(), Portal = "comprasgov", Connector = "teste", ExternalId = "ext-" + Guid.NewGuid().ToString("N"),
            Title = "Pregão 1/2026", BuyerEntity = "ORGAO X", SessionAt = sessao ?? Agora.AddDays(10),
            CapturedAt = Agora, FirstSeenAt = Agora, LastSeenAt = Agora, UpdatedAt = Agora,
        };
        var processo = new Process { Id = Guid.NewGuid(), CompanyId = companyId, Title = "Pregão 1/2026", MonitoringEnabled = true };
        var acomp = new AcompanhamentoLicitaCore
        {
            Id = Guid.NewGuid(), CompanyId = companyId, ProcessId = processo.Id, OpportunityId = opp.Id, LocalTenantId = "12",
            Origem = OrigemAcompanhamento.Participar, ResponsavelEmail = "ana@seger.test", ResponsavelOrigem = "solicitante",
            OrgaoChave = "comprasgov|-|orgao x", OrgaoCnpj = "76970326000103", OrgaoCnpjFonte = "informado",
            EnvioCriacao = SituacaoEnvioCriacao.Entregue, RemotoOpportunityId = 900, CriadoEm = Agora.AddDays(-1), AtualizadoEm = Agora.AddDays(-1),
        };
        f.Db.Opportunities.Add(opp);
        f.Db.Processes.Add(processo);
        f.Db.AcompanhamentosLicitaCore.Add(acomp);
        f.Db.SaveChanges();
        return new Cenario { F = f, ProcessId = processo.Id, OppId = opp.Id, AcompId = acomp.Id };
    }

    internal static async Task<int> DetectarAsync(Cenario c, DateTimeOffset? agora = null, Microsoft.Extensions.Logging.ILogger? logger = null)
    {
        var a = await c.F.Db.AcompanhamentosLicitaCore.FirstAsync(x => x.Id == c.AcompId);
        return await new DetectorNovidades(Opcoes, logger ?? NullLogger.Instance).DetectarAsync(c.F.Db, a, agora ?? Agora, default);
    }

    internal static Task<List<NovidadeLicitaCore>> Novidades(Cenario c, string? tipo = null) =>
        c.F.Db.NovidadesLicitaCore.AsNoTracking().Where(n => tipo == null || n.Tipo == tipo).OrderBy(n => n.CriadaEm).ToListAsync();

    internal static Informativo Esclarecimento(Guid processId, string? resposta = null) => new()
    {
        Id = Guid.NewGuid(), ProcessId = processId, Tipo = ConnectorProcessSyncService.TipoEsclarecimento, Mensagem = "Qual o prazo de entrega?",
        Resposta = resposta, ContentHash = Guid.NewGuid().ToString("N"), DataHoraInclusao = Agora.UtcDateTime, CollectedAt = Agora,
    };

    internal static ClientesLicitaCore Clientes(Func<HttpRequestMessage, string, HttpResponseMessage> responder) =>
        ClientesLicitaCore.Criar(new HttpClient(new StubHttpHandler(req => responder(req, req.Content!.ReadAsStringAsync().Result))),
            "https://licitacore.test", "tok", "seg");

    internal static HttpResponseMessage Ok() => StubHttpHandler.Json("""{"status":"ok","evento":{"id":1}}""");

    internal static HttpResponseMessage Erro(HttpStatusCode status, string codigo) =>
        new(status) { Content = new StringContent($$$"""{"error":{"code":"{{{codigo}}}","message":"x"}}""", Encoding.UTF8, "application/json") };

    // ---- detector ----

    [Fact]
    public async Task Detector_RodarDuasVezes_NaoDuplicaNovidade()
    {
        using var c = Montar();
        c.F.Db.Informativos.Add(Esclarecimento(c.ProcessId));
        c.F.Db.ProcessDocuments.Add(new ProcessDocument { Id = Guid.NewGuid(), ProcessId = c.ProcessId, Nome = "Edital.pdf", Url = "https://portal.test/edital.pdf", FirstSeenAt = Agora, LastSeenAt = Agora });
        await c.F.Db.SaveChangesAsync();

        Assert.True(await DetectarAsync(c) > 0);
        var primeira = await Novidades(c);
        Assert.Equal(0, await DetectarAsync(c));
        var segunda = await Novidades(c);

        Assert.Equal(primeira.Count, segunda.Count);
        Assert.Equal(primeira.Select(n => n.EventoId).OrderBy(x => x), segunda.Select(n => n.EventoId).OrderBy(x => x));
        Assert.Contains(segunda, n => n.Tipo == "esclarecimento" && n.Revisao == 1);
        Assert.Contains(segunda, n => n.Tipo == "documento");
        Assert.Contains(segunda, n => n.Tipo == "estado");
    }

    [Fact]
    public async Task Detector_RespostaDoEsclarecimento_ViraRevisao2_DoMesmoEvento()
    {
        using var c = Montar();
        var info = Esclarecimento(c.ProcessId);
        c.F.Db.Informativos.Add(info);
        await c.F.Db.SaveChangesAsync();
        await DetectarAsync(c);
        var antes = Assert.Single(await Novidades(c, "esclarecimento"));
        c.F.Db.NovidadesLicitaCore.Where(n => n.Id == antes.Id).ExecuteUpdate(u => u.SetProperty(n => n.Situacao, SituacaoNovidade.Entregue));

        info.Resposta = "Em 30 dias.";
        await c.F.Db.SaveChangesAsync();
        c.F.Db.ChangeTracker.Clear();
        Assert.True(await DetectarAsync(c) > 0);

        var depois = Assert.Single(await Novidades(c, "esclarecimento"));
        Assert.Equal(antes.EventoId, depois.EventoId);
        Assert.Equal(2, depois.Revisao);
        Assert.Equal(SituacaoNovidade.Pendente, depois.Situacao);
        Assert.Contains("Em 30 dias.", depois.PayloadJson);
    }

    [Fact]
    public async Task Detector_DocumentoNovo_GeraNovidadeSoDele()
    {
        using var c = Montar();
        await DetectarAsync(c);
        var antes = (await Novidades(c)).Count;

        c.F.Db.ProcessDocuments.Add(new ProcessDocument { Id = Guid.NewGuid(), ProcessId = c.ProcessId, Nome = "Anexo I", Url = "https://portal.test/anexo1.pdf", FirstSeenAt = Agora.AddHours(1), LastSeenAt = Agora.AddHours(1) });
        await c.F.Db.SaveChangesAsync();
        c.F.Db.ChangeTracker.Clear();
        Assert.Equal(1, await DetectarAsync(c, Agora.AddHours(1)));

        var docs = await Novidades(c, "documento");
        var doc = Assert.Single(docs);
        Assert.False(doc.Importada);
        Assert.Equal(antes + 1, (await Novidades(c)).Count);
    }

    [Fact]
    public async Task Detector_DocumentoAnteriorAoAcompanhamento_EntraComoImportado()
    {
        using var c = Montar();
        c.F.Db.ProcessDocuments.Add(new ProcessDocument { Id = Guid.NewGuid(), ProcessId = c.ProcessId, Nome = "Velho", Url = "https://portal.test/velho.pdf", FirstSeenAt = Agora.AddDays(-5), LastSeenAt = Agora });
        await c.F.Db.SaveChangesAsync();
        await DetectarAsync(c);
        Assert.True(Assert.Single(await Novidades(c, "documento")).Importada);
    }

    private static async Task MudarSessaoAsync(Cenario c, DateTimeOffset valor)
    {
        c.F.Db.Opportunities.Where(o => o.Id == c.OppId).ExecuteUpdate(u => u.SetProperty(o => o.SessionAt, (DateTimeOffset?)valor));
        c.F.Db.ChangeTracker.Clear();
        await Task.CompletedTask;
    }

    private static async Task<List<(int Revisao, string? Anterior, string Novo)>> SessoesAsync(Cenario c) =>
        (await Novidades(c, "mudanca_data")).Where(n => n.ChaveOrigem == "data:sessao")
            .Select(n => (n.Revisao, (JsonNode.Parse(n.PayloadJson)!["novidade"]!["dados"]!["anterior"])?.GetValue<string>(),
                JsonNode.Parse(n.PayloadJson)!["novidade"]!["dados"]!["novo"]!.GetValue<string>())).ToList();

    [Fact]
    public async Task Detector_DataQueVoltaAoValorAnterior_ReenviaACadaMudanca()
    {
        using var c = Montar();
        var a = Agora.AddDays(10);
        var b = Agora.AddDays(12);
        await DetectarAsync(c);
        Assert.Single(await SessoesAsync(c));

        // A -> B -> A: cada mudança é um envio, e o último "novo" é o valor atual.
        await MudarSessaoAsync(c, b);
        Assert.Equal(1, await DetectarAsync(c, Agora.AddHours(1)));
        await MudarSessaoAsync(c, a);
        Assert.Equal(1, await DetectarAsync(c, Agora.AddHours(2)));
        var sessoes = await SessoesAsync(c);
        Assert.Equal(3, sessoes.Single().Revisao);
        Assert.Equal(DatasCertame.Iso(a), sessoes.Single().Novo);
        Assert.Equal(DatasCertame.Iso(b), sessoes.Single().Anterior);

        // A -> B -> C -> B
        await MudarSessaoAsync(c, b);
        await DetectarAsync(c, Agora.AddHours(3));
        await MudarSessaoAsync(c, Agora.AddDays(15));
        await DetectarAsync(c, Agora.AddHours(4));
        await MudarSessaoAsync(c, b);
        Assert.Equal(1, await DetectarAsync(c, Agora.AddHours(5)));
        var ultima = (await SessoesAsync(c)).Single();
        Assert.Equal(DatasCertame.Iso(b), ultima.Novo);
        Assert.Equal(DatasCertame.Iso(Agora.AddDays(15)), ultima.Anterior);
        Assert.Equal(6, ultima.Revisao);

        // Sem mudança: nada novo.
        Assert.Equal(0, await DetectarAsync(c, Agora.AddHours(6)));
    }

    [Fact]
    public async Task Detector_EsclarecimentoDeHorarioDeParede_VaiEmUtcCorreto()
    {
        using var c = Montar();
        var info = Esclarecimento(c.ProcessId);
        info.DataHoraInclusao = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc); // 10:00 em Brasília, marcado como UTC
        c.F.Db.Informativos.Add(info);
        await c.F.Db.SaveChangesAsync();
        await DetectarAsync(c);

        var n = Assert.Single(await Novidades(c, "esclarecimento"));
        Assert.Equal("2026-12-03T13:00:00Z", JsonNode.Parse(n.PayloadJson)!["novidade"]!["ocorrida_em"]!.GetValue<string>());
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 13, 0, 0, TimeSpan.Zero), DatasCertame.DeBrasilia(info.DataHoraInclusao));
    }

    [Fact]
    public async Task Detector_ConvocacaoEntra_ChatComumNao()
    {
        using var c = Montar();
        c.F.Db.Alerts.Add(new Alert { Id = Guid.NewGuid(), CompanyId = c.F.CompanyId, ProcessId = c.ProcessId, OrigemTipo = "message", OrigemId = Guid.NewGuid(), DedupKey = "conv:1", Evento = "convocacao_dirigida", Titulo = "Convocação", Corpo = "Envie a proposta", CreatedAt = Agora });
        c.F.Db.Alerts.Add(new Alert { Id = Guid.NewGuid(), CompanyId = c.F.CompanyId, ProcessId = c.ProcessId, OrigemTipo = "message", OrigemId = Guid.NewGuid(), DedupKey = "chat:1", Evento = "mensagem_chat", Titulo = "Chat", Corpo = "bom dia", CreatedAt = Agora });
        await c.F.Db.SaveChangesAsync();
        await DetectarAsync(c);
        Assert.Single(await Novidades(c, "convocacao"));
        Assert.DoesNotContain(await Novidades(c), n => n.PayloadJson.Contains("bom dia"));
    }

    // ---- encerramento ----

    [Fact]
    public void Encerramento_SoQuandoTodosOsItensTemResultado()
    {
        ItemOficial Item(string id, bool resultado) => new() { Id = Guid.NewGuid(), ProcessId = Guid.NewGuid(), IdCompraItem = id, TemResultado = resultado, FornecedorNome = "F", DataResultado = Agora };
        Assert.Null(EncerramentoCertame.Avaliar([]));
        Assert.Null(EncerramentoCertame.Avaliar([Item("1", true), Item("2", false)]));
        var r = EncerramentoCertame.Avaliar([Item("1", true), Item("2", true)]);
        Assert.Equal("encerrado", r!.Situacao);
        Assert.Equal(2, r.Itens.Count);
    }

    [Fact]
    public async Task CertameEncerrado_VirNovidade_EAcompanhamentoContinua()
    {
        using var c = Montar();
        c.F.Db.ItensOficiais.Add(new ItemOficial { Id = Guid.NewGuid(), ProcessId = c.ProcessId, IdCompraItem = "1", NumeroItemCompra = 1, TemResultado = true, FornecedorNome = "ACME", ValorUnitarioResultado = 10m, ValorTotalResultado = 100m, DataResultado = Agora.AddHours(-1) });
        await c.F.Db.SaveChangesAsync();
        await DetectarAsync(c);
        Assert.Single(await Novidades(c, "certame_encerrado"));

        var envio = new EnvioCertames(Opcoes, NullLogger.Instance);
        await envio.EnviarNovidadesAsync(c.F.Db, Clientes((_, _) => Ok()).Novidades, 100, Agora, default);

        c.F.Db.ChangeTracker.Clear();
        var a = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync();
        Assert.Equal(EstadoAcompanhamento.Ativo, a.Estado);
        Assert.NotNull(a.CertameEncerradoEm);
        Assert.True((await c.F.Db.Processes.AsNoTracking().SingleAsync()).MonitoringEnabled);
    }

    [Fact]
    public async Task Teto90Dias_AposEncerramentoDoCertame_EncerraOAcompanhamento()
    {
        using var c = Montar();
        c.F.Db.AcompanhamentosLicitaCore.Where(a => a.Id == c.AcompId).ExecuteUpdate(u => u.SetProperty(a => a.CertameEncerradoEm, (DateTimeOffset?)Agora.AddDays(-91)));
        c.F.Db.ChangeTracker.Clear();
        await DetectarAsync(c);
        Assert.Single(await Novidades(c, "acompanhamento_encerrado"));

        await new EnvioCertames(Opcoes, NullLogger.Instance).EnviarNovidadesAsync(c.F.Db, Clientes((_, _) => Ok()).Novidades, 100, Agora, default);
        c.F.Db.ChangeTracker.Clear();
        var a = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync();
        Assert.Equal((EstadoAcompanhamento.Encerrado, "prazo"), (a.Estado, a.MotivoEncerramento));
        Assert.False((await c.F.Db.Processes.AsNoTracking().SingleAsync()).MonitoringEnabled);
    }

    [Fact]
    public async Task Teto_DentroDosNoventaDias_NaoEncerra()
    {
        using var c = Montar();
        c.F.Db.AcompanhamentosLicitaCore.Where(a => a.Id == c.AcompId).ExecuteUpdate(u => u.SetProperty(a => a.CertameEncerradoEm, (DateTimeOffset?)Agora.AddDays(-89)));
        c.F.Db.ChangeTracker.Clear();
        await DetectarAsync(c);
        Assert.Empty(await Novidades(c, "acompanhamento_encerrado"));
    }

    [Fact]
    public async Task Teto_SemEncerramentoDetectado_ContaDaSessao()
    {
        using var c = Montar(sessao: Agora.AddDays(-91));
        await DetectarAsync(c);
        Assert.Single(await Novidades(c, "acompanhamento_encerrado"));

        using var d = Montar(sessao: Agora.AddDays(-30));
        await DetectarAsync(d);
        Assert.Empty(await Novidades(d, "acompanhamento_encerrado"));
    }

    [Theory]
    [InlineData("estado", "OPPORTUNITY_CLOSED", "oportunidade_encerrada")]
    [InlineData("estado", "OPPORTUNITY_DELETED", "oportunidade_excluida")]
    [InlineData("documento", "OPPORTUNITY_CLOSED", "oportunidade_encerrada")]
    public async Task Gone410_NaNovidade_EncerraOAcompanhamento_EDescartaOResto(string tipoQueRecebe410, string codigo, string motivo)
    {
        using var c = Montar();
        c.F.Db.ProcessDocuments.Add(new ProcessDocument { Id = Guid.NewGuid(), ProcessId = c.ProcessId, Nome = "Anexo", Url = "https://portal.test/a.pdf", FirstSeenAt = Agora, LastSeenAt = Agora });
        await c.F.Db.SaveChangesAsync();
        await DetectarAsync(c);

        var cliente = Clientes((_, corpo) => corpo.Contains($"\"tipo\":\"{tipoQueRecebe410}\"") ? Erro(HttpStatusCode.Gone, codigo) : Ok());
        await new EnvioCertames(Opcoes, NullLogger.Instance).EnviarNovidadesAsync(c.F.Db, cliente.Novidades, 100, Agora, default);

        c.F.Db.ChangeTracker.Clear();
        var a = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync();
        Assert.Equal((EstadoAcompanhamento.Encerrado, motivo), (a.Estado, a.MotivoEncerramento));
        Assert.DoesNotContain(await Novidades(c), n => n.Situacao is SituacaoNovidade.Pendente or SituacaoNovidade.Falha);
        Assert.False((await c.F.Db.Processes.AsNoTracking().SingleAsync()).MonitoringEnabled);
    }

    // ---- ciclo: falha isolada ----

    [Fact]
    public async Task Ciclo_AcompanhamentoComErro_NaoImpedeOsDemais()
    {
        using var c = Montar();
        // Segundo acompanhamento pendente, mesma empresa; o envio do primeiro explode fora do tratamento.
        var p2 = new Process { Id = Guid.NewGuid(), CompanyId = c.F.CompanyId, Title = "Outro", Numero = 2, MonitoringEnabled = true };
        c.F.Db.Processes.Add(p2);
        c.F.Db.AcompanhamentosLicitaCore.AddRange(
            new AcompanhamentoLicitaCore
            {
                Id = Guid.NewGuid(), CompanyId = c.F.CompanyId, ProcessId = p2.Id, LocalTenantId = "12", Origem = OrigemAcompanhamento.Participar,
                ResponsavelOrigem = "solicitante", OrgaoChave = "k2", OrgaoCnpj = "34028316000103", EnvioCriacao = SituacaoEnvioCriacao.Pendente,
                CriadoEm = Agora.AddHours(-2), AtualizadoEm = Agora.AddHours(-2),
            });
        // O acompanhamento "Montar" vira pendente e é o primeiro da fila (mais antigo).
        c.F.Db.AcompanhamentosLicitaCore.Where(a => a.Id == c.AcompId)
            .ExecuteUpdate(u => u.SetProperty(a => a.EnvioCriacao, SituacaoEnvioCriacao.Pendente).SetProperty(a => a.CriadoEm, Agora.AddHours(-5)));
        await c.F.Db.SaveChangesAsync();

        var primeiro = c.ProcessId.ToString();
        var clientes = ClientesLicitaCore.Criar(new HttpClient(new StubHttpHandler(req =>
        {
            var corpo = req.Content!.ReadAsStringAsync().Result;
            if (corpo.Contains(primeiro, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("falha inesperada");
            return StubHttpHandler.Json("""{"status":"created","oportunidade":{"id":77,"public_id":"01JAAAAAAAAAAAAAAAAAAAAAAA"}}""");
        })), "https://licitacore.test", "tok", "seg");

        var resumo = await new CicloAcompanhamento(Opcoes, NullLogger.Instance).ExecutarAsync(c.F.Db, clientes, Agora, default);

        c.F.Db.ChangeTracker.Clear();
        var segundo = await c.F.Db.AcompanhamentosLicitaCore.AsNoTracking().SingleAsync(a => a.ProcessId == p2.Id);
        Assert.Equal(SituacaoEnvioCriacao.Entregue, segundo.EnvioCriacao);
        Assert.Equal(1, resumo.CriacoesEntregues);
    }

    // ---- resolução de CNPJ ----

    private const string CnpjPncp = "76970326000103", CnpjInformado = "11222333000181", CnpjExtraido = "34028316000103", CnpjCadastro = "45000000000120";

    private static Opportunity Opp(string portal, string externalId) => new()
    {
        Id = Guid.NewGuid(), Portal = portal, Connector = "t", ExternalId = externalId, BuyerEntity = "ORGAO " + externalId, Uf = "PR",
        CapturedAt = Agora, FirstSeenAt = Agora, LastSeenAt = Agora, UpdatedAt = Agora,
    };

    [Fact]
    public async Task ResolucaoCnpj_Precedencia_Pncp_Informado_Extracao_Cadastro()
    {
        var companyId = Guid.NewGuid();
        using var f = new TestDbContextFactory(companyId);
        var pncp = Opp("pncp", CnpjPncp + "-1-000123/2026");
        var informado = Opp("comprasgov", "inf");
        var extraido = Opp("comprasgov", "ext");
        var cadastro = Opp("comprasgov", "cad");
        var nenhum = Opp("comprasgov", "nada");
        f.Db.Opportunities.AddRange(pncp, informado, extraido, cadastro, nenhum);
        f.Db.AddEmpresa(companyId);
        await f.Db.SaveChangesAsync();

        // Todas as fontes existem para a oportunidade do PNCP: ele vence mesmo assim.
        var entradaPncp = ResolucaoCnpjOrgao.EntradaDeOportunidade(pncp);
        f.Db.CnpjsOrgaosInformados.AddRange(
            new CnpjOrgaoInformado { Id = Guid.NewGuid(), CompanyId = companyId, OrgaoChave = entradaPncp.OrgaoChave, OrgaoNome = "x", Cnpj = CnpjInformado, InformadoEm = Agora, AtualizadoEm = Agora },
            new CnpjOrgaoInformado { Id = Guid.NewGuid(), CompanyId = companyId, OrgaoChave = ResolucaoCnpjOrgao.EntradaDeOportunidade(informado).OrgaoChave, OrgaoNome = "x", Cnpj = CnpjInformado, InformadoEm = Agora, AtualizadoEm = Agora });
        // Para a "informado" também há extração e cadastro: o informado pela empresa vence.
        foreach (var o in new[] { informado, extraido })
            f.Db.ExtracoesEditais.Add(new ExtracaoEdital { Id = Guid.NewGuid(), OpportunityId = o.Id, Situacao = SituacaoExtracao.DadosEncontrados, ConcluidaEm = Agora, CriadaEm = Agora, OrgaoCnpj = CnpjExtraido });
        var orgao = new OrgaoColetado
        {
            Id = Guid.NewGuid(), Cnpj = CnpjCadastro, Nome = "ORGAO CAD", Uf = "PR", Municipio = "X", Esfera = EsferaAdministrativa.Municipal,
            Natureza = NaturezaJuridica.AdministracaoDireta, QtdEditais = 1, PrimeiraColetaEm = Agora, UltimaColetaEm = Agora,
        };
        var contato = new ContatoOrgao { Id = Guid.NewGuid(), OrgaoId = orgao.Id, Tipo = TipoContatoOrgao.Email, Chave = "a@b.gov.br", Valor = "a@b.gov.br", ConfiancaMaxima = 90, QtdEditais = 1, PrimeiraVezEm = Agora, UltimaVezEm = Agora };
        foreach (var o in new[] { informado, extraido, cadastro })
            contato.Origens.Add(new OrigemContatoOrgao { Id = Guid.NewGuid(), ContatoId = contato.Id, ExtracaoId = Guid.NewGuid(), OportunidadeId = o.Id, DocumentoNome = "Edital", Confianca = 90, Metodo = "m", ColetadoEm = Agora });
        orgao.Contatos.Add(contato);
        f.Db.OrgaosColetados.Add(orgao);
        await f.Db.SaveChangesAsync();

        var entradas = new[] { pncp, informado, extraido, cadastro, nenhum }.Select(ResolucaoCnpjOrgao.EntradaDeOportunidade).ToList();
        var r = await ResolucaoCnpjOrgao.ResolverAsync(f.Db, entradas, default);

        Assert.Equal((CnpjPncp, ResolucaoCnpjOrgao.FontePncp), (r[pncp.Id].Cnpj, r[pncp.Id].Fonte));
        Assert.Equal((CnpjInformado, ResolucaoCnpjOrgao.FonteInformado), (r[informado.Id].Cnpj, r[informado.Id].Fonte));
        Assert.Equal((CnpjExtraido, ResolucaoCnpjOrgao.FonteExtracao), (r[extraido.Id].Cnpj, r[extraido.Id].Fonte));
        Assert.Equal((CnpjCadastro, ResolucaoCnpjOrgao.FonteOrgaoColetado), (r[cadastro.Id].Cnpj, r[cadastro.Id].Fonte));
        Assert.False(r.ContainsKey(nenhum.Id));
    }

    [Fact]
    public async Task ResolucaoCnpj_InformadoPorUmaEmpresa_NaoValeParaOutra()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        using var f = new TestDbContextFactory(a);
        var opp = Opp("comprasgov", "mesmo-orgao");
        f.Db.Opportunities.Add(opp);
        await f.Db.SaveChangesAsync();
        var entrada = ResolucaoCnpjOrgao.EntradaDeOportunidade(opp);

        var (ok, _, _) = await ResolucaoCnpjOrgao.InformarAsync(f.Db, a, null, entrada.OrgaoChave, "ORGAO", "11.222.333/0001-81", Agora, default);
        Assert.True(ok);
        Assert.Contains(entrada.Chave, (await ResolucaoCnpjOrgao.ResolverAsync(f.Db, [entrada], default)).Keys);

        using var daOutra = f.NovoContexto(b);
        Assert.Empty(await ResolucaoCnpjOrgao.ResolverAsync(daOutra, [entrada], default));
        Assert.False((await ResolucaoCnpjOrgao.InformarAsync(f.Db, a, null, entrada.OrgaoChave, "ORGAO", "11222333000182", Agora, default)).Ok);
    }
}

internal static class CompanyTestExtensions
{
    public static void AddEmpresa(this ComprasMonitorDbContext db, Guid id) =>
        db.Companies.Add(new Company { Id = id, Name = "Seger", Document = "12345678000195" });
}
