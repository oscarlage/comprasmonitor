using ClosedXML.Excel;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using ComprasMonitor.Web.Infrastructure.Relatorio;

namespace ComprasMonitor.UnitTests;

public class ProcessoRelatorioTests
{
    private static ProcessItem Item(Guid processId, int numero, string tipo, string identificador, Guid? pai = null) => new()
    {
        Id = Guid.NewGuid(), ProcessId = processId, Numero = numero, Tipo = tipo, Identificador = identificador,
        ParentItemId = pai, ContentHash = "h", ParserVersion = "t",
    };

    /// <summary>Grupos têm Numero negativo e o último é -1: ordenar por |Numero| invertia G1..Gn.</summary>
    [Fact]
    public void OrdemItens_GruposCrescentes_DepoisItensAvulsos_ComFilhosEmOrdem()
    {
        var pid = Guid.NewGuid();
        var g1 = Item(pid, -3, "G", "G1");
        var g2 = Item(pid, -2, "G", "G2");
        var g3 = Item(pid, -1, "G", "G3");
        var itens = new[]
        {
            Item(pid, 20, "I", "20"), g3, Item(pid, 5, "S", "2", g1.Id), g2, Item(pid, 19, "I", "19"),
            g1, Item(pid, 4, "S", "1", g1.Id),
        };

        var ordem = OrdemItens.Ordenar(itens).Select(i => i.ParentItemId == g1.Id ? $"G1.{i.Identificador}" : i.Identificador);

        Assert.Equal(["G1", "G1.1", "G1.2", "G2", "G3", "19", "20"], ordem);
    }

    [Theory]
    [InlineData("Manifesto intenção de recurso contra a decisão", true)]
    [InlineData("Prazo para CONTRARRAZÕES até 10/10", true)]
    [InlineData("A empresa pretende recorrer", true)]
    [InlineData("Proposta aceita. Convocação para anexos.", false)]
    public void MencionaRecurso_DetectaSemAcentoESemCaixa(string texto, bool esperado) =>
        Assert.Equal(esperado, ProcessoRelatorioBuilder.MencionaRecurso(texto));

    [Fact]
    public async Task BuildAsync_MontaRankingVencedorDesclassificacaoESuaEmpresa_EGeraExcel()
    {
        var company = Guid.NewGuid();
        using var factory = new TestDbContextFactory(company);
        var db = factory.Db;
        db.Companies.Add(new Company { Id = company, Name = "Minha Empresa", Document = "11.111.111/0001-11" });
        var pid = Guid.NewGuid();
        db.Processes.Add(new Process { Id = pid, CompanyId = company, Uasg = 158122, ModalidadeCodigo = 5, Numero = 90033, Ano = 2024, ComprasGovId = "15812205900332024" });
        var item = Item(pid, 1, "I", "1");
        item.Homologado = true;
        item.ValorEstimadoTotal = 1000m;
        db.ProcessItems.Add(item);
        var nos = new Participant { Id = Guid.NewGuid(), ProcessId = pid, Identificacao = "11111111000111", Nome = "Minha Empresa" };
        var rival = new Participant { Id = Guid.NewGuid(), ProcessId = pid, Identificacao = "22222222000122", Nome = "Rival" };
        var fora = new Participant { Id = Guid.NewGuid(), ProcessId = pid, Identificacao = "33333333000133", Nome = "Desclassificada SA" };
        db.Participants.AddRange(nos, rival, fora);
        Proposal Proposta(Participant p, int? classificacao, string? situacao, decimal inicial, decimal final, string? motivo = null) => new()
        {
            Id = Guid.NewGuid(), ProcessId = pid, ProcessItemId = item.Id, ParticipantId = p.Id, Classificacao = classificacao,
            Situacao = situacao, ValorInicialTotal = inicial, ValorFinalTotal = final, MotivoDesclassificacao = motivo,
            ContentHash = "h", ParserVersion = "t",
        };
        db.Proposals.AddRange(
            Proposta(nos, 2, null, 1000m, 900m),
            Proposta(rival, 1, "6", 1000m, 800m),
            Proposta(fora, null, "2", 950m, 950m, "Não atendeu especificação"));
        db.Messages.Add(new Message
        {
            Id = Guid.NewGuid(), ProcessId = pid, ChaveMensagemOrigem = Guid.NewGuid(), Texto = "Aberto prazo para intenção de recurso.",
            DataHoraPortal = new DateTime(2024, 11, 1, 15, 0, 0, DateTimeKind.Utc),
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var r = await ProcessoRelatorioBuilder.BuildAsync(db, pid, company);

        Assert.NotNull(r);
        Assert.Equal("Pregão Eletrônico", r!.ModalidadeNome);
        var linha = Assert.Single(r.Itens);
        Assert.Equal(["Rival", "Minha Empresa", "Desclassificada SA"], linha.Ranking.Select(p => p.Licitante.Nome));
        Assert.Equal("Rival", linha.Vencedor!.Licitante.Nome);
        Assert.True(linha.Vencedor.Vencedora);
        Assert.Equal(2, linha.SuaEmpresa!.Proposta.Classificacao);
        Assert.Equal(0.2m, ResumoValores.Economia(1000m, linha.Vencedor.Proposta.ValorFinalTotal));

        // Referência = proposta homologada (0%); as demais comparadas ao valor final dela.
        Assert.True(linha.ReferenciaHomologada);
        Assert.Equal([0m, 0.125m, 0.1875m], linha.Ranking.Select(p => linha.DiferencaParaReferencia(p)!.Value));

        var desc = Assert.Single(r.Desclassificacoes);
        Assert.Equal("Não atendeu especificação", desc.Motivo);
        Assert.True(r.Licitantes[0].SuaEmpresa); // sua empresa sempre primeiro no quadro
        Assert.Equal(800m, r.Valores.FinalVencedoresPortal);
        Assert.Single(r.MencoesRecurso);

        using var wb = new XLWorkbook(new MemoryStream(ProcessoRelatorioExcel.Gerar(r)));
        Assert.Contains(wb.Worksheets, ws => ws.Name == "Ranking por item");
        Assert.Equal("Rival", wb.Worksheet("Ranking por item").Cell(2, 3).GetString());
    }

    [Fact]
    public async Task BuildAsync_DesclassificadaNoGrupo_FicaDesclassificadaNosItensDoGrupo()
    {
        var company = Guid.NewGuid();
        using var factory = new TestDbContextFactory(company);
        var db = factory.Db;
        db.Companies.Add(new Company { Id = company, Name = "Minha Empresa", Document = "11.111.111/0001-11" });
        var pid = Guid.NewGuid();
        db.Processes.Add(new Process { Id = pid, CompanyId = company, Uasg = 158122, ModalidadeCodigo = 5, Numero = 90034, Ano = 2024, ComprasGovId = "15812205900342024" });
        var grupo = Item(pid, 1, "G", "G1");
        var filho = Item(pid, 2, "S", "1");
        filho.ParentItemId = grupo.Id;
        filho.Homologado = true;
        db.ProcessItems.AddRange(grupo, filho);
        var fora = new Participant { Id = Guid.NewGuid(), ProcessId = pid, Identificacao = "33333333000133", Nome = "Fora" };
        var rival = new Participant { Id = Guid.NewGuid(), ProcessId = pid, Identificacao = "22222222000122", Nome = "Rival" };
        db.Participants.AddRange(fora, rival);
        Proposal Proposta(ProcessItem i, Participant p, int? classificacao, string? situacao) => new()
        {
            Id = Guid.NewGuid(), ProcessId = pid, ProcessItemId = i.Id, ParticipantId = p.Id, Classificacao = classificacao,
            Situacao = situacao, ValorFinalTotal = 100m, ContentHash = "h", ParserVersion = "t",
        };
        db.Proposals.AddRange(
            Proposta(grupo, fora, null, "2"), Proposta(grupo, rival, 1, null),
            // No item, o portal ainda mostra "Fora" em 1º e com situação 6.
            Proposta(filho, fora, 1, "6"), Proposta(filho, rival, 2, null));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var r = await ProcessoRelatorioBuilder.BuildAsync(db, pid, company);

        var linha = r!.Itens.Single(i => i.Item.Id == filho.Id);
        var posFora = linha.Ranking.Single(p => p.Licitante.Id == fora.Id);
        Assert.True(posFora.Desclassificada);
        Assert.False(posFora.Vencedora);
        Assert.Equal("Desclassificada no grupo", posFora.Situacao);
        Assert.Equal(["Rival", "Fora"], linha.Ranking.Select(p => p.Licitante.Nome));
        Assert.Equal("Rival", linha.Vencedor!.Licitante.Nome);
        // Evento contado uma vez (no grupo), não repetido por item.
        Assert.Single(r.Desclassificacoes);
    }

    [Theory]
    [InlineData(null, false, "Ativa")]
    [InlineData("3", false, "Aceita")]
    [InlineData("3", true, "Desclassificada no grupo")]
    [InlineData("99", false, "Situação 99")] // código ainda não confirmado continua à vista
    public void SituacaoProposta_Rotulo(string? situacao, bool desclassificadaNoGrupo, string esperado) =>
        Assert.Equal(esperado, SituacaoProposta.Rotulo(new Proposal { Situacao = situacao, ContentHash = "h", ParserVersion = "t" }, null, desclassificadaNoGrupo));

    /// <summary>Grupo por valor total crescente; itens do grupo repetem a posição do grupo (não o
    /// preço do item); desclassificadas no fim por valor decrescente e as demais renumeradas.</summary>
    [Fact]
    public void RankingPropostas_OrdemDoGrupo_DesclassificadasNoFimDecrescente_Renumera()
    {
        var pid = Guid.NewGuid();
        var grupo = Item(pid, -1, "G", "G1");
        var filho = Item(pid, 1, "S", "1", grupo.Id);
        var avulso = Item(pid, 2, "I", "2");
        Participant L(string nome) => new() { Id = Guid.NewGuid(), ProcessId = pid, Identificacao = nome, Nome = nome };
        var (a, b, c, d) = (L("A"), L("B"), L("C"), L("D"));
        Proposal P(ProcessItem i, Participant l, decimal valor, string? situacao = null, int? classificacao = null) => new()
        {
            Id = Guid.NewGuid(), ProcessId = pid, ProcessItemId = i.Id, ParticipantId = l.Id, Participant = l,
            ValorFinalTotal = valor, Situacao = situacao, Classificacao = classificacao, ContentHash = "h", ParserVersion = "t",
        };
        var propostas = new[]
        {
            // Grupo: A (1000) foi desclassificada, depois B (1100). Restam C e D, renumeradas 1º e 2º.
            P(grupo, a, 1000m, "2", 1), P(grupo, b, 1100m, "1", 2), P(grupo, c, 1200m, null, 3), P(grupo, d, 1300m, null, 4),
            // No item, D tem o menor preço, mas a posição segue a do grupo.
            P(filho, a, 100m), P(filho, b, 110m), P(filho, c, 90m), P(filho, d, 50m),
            // Item avulso: ordem pelo próprio valor; desclassificada no fim.
            P(avulso, a, 30m, "2"), P(avulso, b, 20m), P(avulso, c, 10m),
        };

        var r = RankingPropostas.PorItem(propostas, [grupo, filho, avulso]);

        string Linha(Guid item) => string.Join(" ", r[item].Select(x => $"{x.Proposta.Participant!.Nome}{x.Posicao?.ToString() ?? "x"}"));
        Assert.Equal("C1 D2 Bx Ax", Linha(grupo.Id));
        Assert.Equal("C1 D2 Bx Ax", Linha(filho.Id));
        Assert.True(r[filho.Id].Single(x => x.Proposta.ParticipantId == a.Id).DesclassificadaNoGrupo);
        Assert.Equal("C1 B2 Ax", Linha(avulso.Id));

        // B negociou abaixo do 1º colocado: o valor final muda, a posição não.
        var negociada = propostas.Single(p => p.ProcessItemId == avulso.Id && p.ParticipantId == b.Id);
        negociada.ValorInicialTotal = 40m;
        negociada.ValorNegociadoTotal = 8m;
        r = RankingPropostas.PorItem(propostas, [grupo, filho, avulso]);
        Assert.Equal("C1 B2 Ax", Linha(avulso.Id));
        var posicao = new PosicaoRelatorio(negociada, b, false, Posicao: 2);
        Assert.Equal(8m, posicao.ValorFinal);
        Assert.Equal(0.8m, posicao.Reducao);
    }
}
