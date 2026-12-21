using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;

namespace ComprasMonitor.UnitTests;

public class ResumoFortesTests
{
    /// <summary>Hora de Brasília de hoje (08/10/2026) em UTC.</summary>
    private static DateTimeOffset Bsb(int hora, int minuto = 0, int dia = 8) =>
        BrasiliaTime.ToUtc(new DateTime(2026, 10, dia, hora, minuto, 0));

    private static readonly IReadOnlyList<TimeOnly> Padrao = ResumoFortes.HorariosPadrao;

    [Fact]
    public void AntesDas7_NadaAFazer() =>
        Assert.Null(ResumoFortes.Devido(Bsb(6, 59), ultimoUtc: Bsb(16, 0, dia: 7), Padrao));

    [Fact]
    public void As7_ListaCompleta()
    {
        var devido = ResumoFortes.Devido(Bsb(7, 1), ultimoUtc: Bsb(16, 0, dia: 7), Padrao);
        Assert.Equal((Bsb(7), true), devido);
    }

    [Fact]
    public void As12_SoNovas_DepoisDoEnvioDas7()
    {
        Assert.Null(ResumoFortes.Devido(Bsb(11, 59), ultimoUtc: Bsb(7), Padrao));
        Assert.Equal((Bsb(12), false), ResumoFortes.Devido(Bsb(12, 0), ultimoUtc: Bsb(7), Padrao));
        Assert.Equal((Bsb(16), false), ResumoFortes.Devido(Bsb(16, 30), ultimoUtc: Bsb(12), Padrao));
        Assert.Null(ResumoFortes.Devido(Bsb(23, 0), ultimoUtc: Bsb(16), Padrao));
    }

    [Fact]
    public void ServidorForaAte13h_PrimeiroDoDiaSaiCompletoNoHorarioDas12()
    {
        Assert.Equal((Bsb(12), true), ResumoFortes.Devido(Bsb(13, 0), ultimoUtc: Bsb(16, 0, dia: 7), Padrao));
        Assert.Equal((Bsb(12), true), ResumoFortes.Devido(Bsb(13, 0), ultimoUtc: null, Padrao));
    }

    [Fact]
    public void Link_ApontaParaOCartaoNaAbaFortes()
    {
        var id = Guid.NewGuid();
        Assert.Equal($"https://monitor.x.com.br/Oportunidades/Fortes#opp-{id}", ResumoFortes.Link("https://monitor.x.com.br/", id));
    }

    private static Opportunity Op(string id, int score = 80, string uf = "SP", string? orgao = "Prefeitura de Teste", string? externalId = null) => new()
    {
        Id = Guid.NewGuid(), Portal = "pncp", Connector = "pncp.api", ExternalId = externalId ?? id, Object = $"Switches {id}",
        BuyerEntity = orgao, Uf = uf, City = "Campinas", RelevanceScore = score, ProposalEndAt = DateTimeOffset.UtcNow.AddDays(5)
    };

    [Fact]
    public void Montar_MostraDataDePublicacao_OuInicioDasPropostas()
    {
        var now = DateTimeOffset.UtcNow;
        var publicada = Op("PUB");
        publicada.PublishedAt = new DateTimeOffset(2026, 12, 17, 12, 30, 0, TimeSpan.Zero); // 09:30 em Brasília
        var semData = Op("SEM");
        var soInicio = Op("INICIO");
        soInicio.ProposalStartAt = new DateTimeOffset(2026, 12, 15, 11, 0, 0, TimeSpan.Zero);
        var outra = Op("OUTRA", score: 40);
        outra.PublishedAt = new DateTimeOffset(2026, 12, 18, 2, 0, 0, TimeSpan.Zero); // 17/12 23:00 em Brasília

        var html = ResumoFortes.Montar([publicada, semData, soInicio], new HashSet<Guid>(), [outra], null, "https://m", completo: true, now)!.Html;

        Assert.Equal(2, html.Split("publicado em 17/12/2026").Length - 1);
        Assert.Equal(2, html.Split("publicado em").Length - 1);
        Assert.Equal(1, html.Split("propostas desde 15/12/2026").Length - 1); // sem publicação, vale o início das propostas
    }

    [Fact]
    public void Montar_LevaLinkDoPncpOuDoPortalDeOrigem()
    {
        var now = DateTimeOffset.UtcNow;
        var pncp = Op("PNCP");
        pncp.DetailUrl = "https://pncp.gov.br/app/editais/00394460000141/2026/1";
        var mural = Op("MURAL");
        mural.Portal = "fieb";
        mural.SourceUrl = "https://portal.exemplo.com.br/edital?id=1&x=2";
        var semUrl = Op("SEM");
        semUrl.DetailUrl = "javascript:alert(1)";

        var html = ResumoFortes.Montar([pncp, mural, semUrl], new HashSet<Guid>(), null, null, "https://m", completo: true, now)!.Html;

        Assert.Contains("<a href=\"https://pncp.gov.br/app/editais/00394460000141/2026/1\" style=\"color:#2563eb\">PNCP</a>", html);
        Assert.Contains("<a href=\"https://portal.exemplo.com.br/edital?id=1&amp;x=2\" style=\"color:#2563eb\">Portal</a>", html);
        Assert.DoesNotContain("javascript:", html);
    }

    [Fact]
    public void Montar_CompletoTrazTodas_ForaDisso_SoAsNaoEnviadas()
    {
        var now = DateTimeOffset.UtcNow;
        var enviada = Op("A");
        var nova = Op("B");
        List<Opportunity> fortes = [enviada, nova];

        var completo = ResumoFortes.Montar(fortes, new HashSet<Guid> { enviada.Id }, null, null, "https://m", completo: true, now);
        Assert.Equal([enviada.Id, nova.Id], completo!.Oportunidades);
        Assert.Contains("Prefeitura de Teste", completo.Html);
        Assert.Contains("Campinas", completo.Html);
        Assert.Contains($"https://m/Oportunidades/Fortes#opp-{nova.Id}", completo.Html);
        Assert.Equal("Oportunidades fortes: 2 a decidir (1 nova(s))", completo.Assunto);

        var soNovas = ResumoFortes.Montar(fortes, new HashSet<Guid> { enviada.Id }, null, null, "https://m", completo: false, now);
        Assert.Equal([nova.Id], soNovas!.Oportunidades);

        Assert.Null(ResumoFortes.Montar(fortes, new HashSet<Guid> { enviada.Id, nova.Id }, null, null, "https://m", completo: false, now));
        Assert.Null(ResumoFortes.Montar([], new HashSet<Guid>(), null, null, "https://m", completo: true, now));
    }

    [Fact]
    public void Montar_AgrupaPorEsfera_FederalAntes_SemEsferaPorUltimo()
    {
        var now = DateTimeOffset.UtcNow;
        var mural = Op("MURAL", score: 95);
        var municipal = Op("MUNI", score: 90);
        municipal.Sphere = OpportunitySphere.Municipal;
        var federal = Op("FED", score: 70);
        federal.Sphere = OpportunitySphere.Federal;
        var outraEstadual = Op("OUTRA", score: 30);
        outraEstadual.Sphere = OpportunitySphere.Estadual;

        var html = ResumoFortes.Montar([mural, municipal, federal], new HashSet<Guid>(), [outraEstadual], null, "https://m", completo: true, now)!.Html;

        int Pos(string s) => html.IndexOf(s, StringComparison.Ordinal);
        Assert.True(Pos("Federal <span") < Pos("Switches FED"));
        Assert.True(Pos("Switches FED") < Pos("Municipal <span"));
        Assert.True(Pos("Municipal <span") < Pos("Switches MUNI"));
        Assert.True(Pos("Switches MUNI") < Pos("Sem esfera informada <span"));
        Assert.True(Pos("Sem esfera informada <span") < Pos("Switches MURAL"));
        Assert.DoesNotContain("Distrital <span", html);
        // As "outras" também vêm agrupadas.
        Assert.True(Pos("Outras oportunidades") < Pos("Estadual <span"));
    }

    [Fact]
    public void Montar_OutrasSaoSoInformativas()
    {
        var now = DateTimeOffset.UtcNow;
        var forte = Op("F");
        var outras = Enumerable.Range(1, ResumoFortes.MaxOutrasListadas + 3).Select(i => Op($"O{i}", score: 30)).ToList();

        var completo = ResumoFortes.Montar([forte], new HashSet<Guid>(), outras, null, "https://m", completo: true, now)!;
        Assert.Equal([forte.Id], completo.Oportunidades);
        Assert.Contains($"Outras oportunidades abertas: {outras.Count}", completo.Html);
        Assert.Contains("O15", completo.Html);
        Assert.DoesNotContain("O16", completo.Html);

        // Envio só de novas: a contagem vai, a lista não.
        var parcial = ResumoFortes.Montar([forte], new HashSet<Guid>(), outras, null, "https://m", completo: false, now)!;
        Assert.Contains($"Outras oportunidades abertas: {outras.Count}", parcial.Html);
        Assert.DoesNotContain("O1 ", parcial.Html);

        // Sem forte, as outras não disparam envio.
        Assert.Null(ResumoFortes.Montar([], new HashSet<Guid>(), outras, null, "https://m", completo: true, now));
    }

    [Fact]
    public void Horarios_ConfiguraveisQuantosPorDia()
    {
        TimeOnly[] umPorDia = [new(8, 30)];
        Assert.Null(ResumoFortes.Devido(Bsb(8, 29), ultimoUtc: Bsb(8, 30, dia: 7), umPorDia));
        Assert.Equal((Bsb(8, 30), true), ResumoFortes.Devido(Bsb(8, 30), ultimoUtc: Bsb(8, 30, dia: 7), umPorDia));
        Assert.Null(ResumoFortes.Devido(Bsb(18, 0), ultimoUtc: Bsb(8, 30), umPorDia));

        TimeOnly[] quatro = [new(6, 0), new(10, 0), new(14, 0), new(18, 0)];
        Assert.Equal((Bsb(10), false), ResumoFortes.Devido(Bsb(10, 5), ultimoUtc: Bsb(6), quatro));
        Assert.Equal((Bsb(18), false), ResumoFortes.Devido(Bsb(19), ultimoUtc: Bsb(14), quatro));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("07:00, 12:00, 16:00", "07:00, 12:00, 16:00")]
    [InlineData("16h30; 7h\n12", "07:00, 12:00, 16:30")]
    [InlineData("9:15 9:15", "09:15")]
    public void TryParseHorarios_AceitaFormatosComuns(string texto, string esperado)
    {
        Assert.True(ResumoFortes.TryParseHorarios(texto, out var horarios, out _));
        Assert.Equal(esperado, ResumoFortes.FormatarHorarios(horarios));
    }

    [Theory]
    [InlineData("25:00")]
    [InlineData("meio-dia")]
    [InlineData("1,2,3,4,5,6,7,8,9,10,11,12,13")]
    public void TryParseHorarios_RecusaInvalidos(string texto) =>
        Assert.False(ResumoFortes.TryParseHorarios(texto, out _, out _));

    [Fact]
    public void HorariosEfetivos_VazioEhOPadrao()
    {
        Assert.Equal(Padrao, ResumoFortes.HorariosEfetivos(null));
        Assert.Equal(Padrao, ResumoFortes.HorariosEfetivos(new CompanyNotificationSettings()));
        Assert.Equal([new TimeOnly(8, 0), new TimeOnly(15, 0)],
            ResumoFortes.HorariosEfetivos(new CompanyNotificationSettings { ResumoFortesHorarios = [new(15, 0), new(8, 0)] }));
    }

    [Fact]
    public void MontarPorDestinatario_GestorRecebeTudo_VendedorSoASuaArea()
    {
        var now = DateTimeOffset.UtcNow;
        var palavraSwitch = new FiltroResumo.Palavra(Guid.NewGuid(), "Switch", ["switch"]);
        var mgSwitch = Op("MG-SW", uf: "MG");
        var mgCamera = Op("MG-CAM", uf: "MG");
        var spSwitch = Op("SP-SW", uf: "SP");
        var mgOutra = Op("MG-OUTRA", score: 30, uf: "MG");
        var hits = new[]
        {
            new FiltroResumo.Hit(mgSwitch.Id, palavraSwitch.Id, "switch"),
            new FiltroResumo.Hit(mgCamera.Id, Guid.NewGuid(), "camera"),
            new FiltroResumo.Hit(spSwitch.Id, null, "switch"), // palavra recriada: bate pelo texto
            new FiltroResumo.Hit(mgOutra.Id, palavraSwitch.Id, "switch"),
        }.ToLookup(h => h.OpportunityId);

        var gestor = new ResumoDestinatario { Id = Guid.NewGuid(), Nome = "Gestor", Email = "g@x", IncluirOutras = false };
        var vendedor = new ResumoDestinatario { Id = Guid.NewGuid(), Nome = "Ana", Email = "a@x", Ufs = ["MG", "ES"], PalavrasChave = [palavraSwitch.Id] };
        var dados = new ResumoFortes.Dados([mgSwitch, mgCamera, spSwitch], [mgOutra], hits,
            new Dictionary<Guid, FiltroResumo.Palavra> { [palavraSwitch.Id] = palavraSwitch },
            new[] { (vendedor.Id, mgSwitch.Id) }.ToLookup(x => x.Item1, x => x.Item2));

        var doGestor = ResumoFortes.Montar(gestor, dados, "https://m", completo: true, now)!;
        Assert.Equal([mgSwitch.Id, mgCamera.Id, spSwitch.Id], doGestor.Oportunidades);
        Assert.DoesNotContain("Outras oportunidades", doGestor.Html);
        Assert.DoesNotContain("Seus filtros", doGestor.Html);

        var daVendedora = ResumoFortes.Montar(vendedor, dados, "https://m", completo: true, now)!;
        Assert.Equal([mgSwitch.Id], daVendedora.Oportunidades);
        Assert.Contains("Seus filtros — UF: ES, MG · palavras-chave: Switch", System.Net.WebUtility.HtmlDecode(daVendedora.Html));
        Assert.Contains("Outras oportunidades abertas: 1", daVendedora.Html);
        // O "já enviada" é da vendedora: o envio só de novas não tem nada para ela.
        Assert.Null(ResumoFortes.Montar(vendedor, dados, "https://m", completo: false, now));
        Assert.NotNull(ResumoFortes.Montar(gestor, dados, "https://m", completo: false, now));
    }

    [Fact]
    public void Filtro_PalavraExcluidaNaoViraReceberTudo()
    {
        var d = new ResumoDestinatario { PalavrasChave = [Guid.NewGuid()] };
        var filtro = ResumoFortes.Filtro(d, new Dictionary<Guid, FiltroResumo.Palavra>());
        Assert.False(filtro.Vazio);
        Assert.False(filtro.Atende(Op("X"), [new FiltroResumo.Hit(Guid.Empty, Guid.NewGuid(), "switch")]));
    }
}
