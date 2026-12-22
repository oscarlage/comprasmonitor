using ClosedXML.Excel;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using ComprasMonitor.Web.Infrastructure.Relatorio;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class ItensFavoritosTests
{
    private const string Cnpj = "11111111000111";

    private static ProcessItem Item(Guid pid, int numero, string tipo, string identificador, Guid? pai = null, int? qtd = null) => new()
    {
        Id = Guid.NewGuid(), ProcessId = pid, Numero = numero, Tipo = tipo, Identificador = identificador,
        ParentItemId = pai, QuantidadeSolicitada = qtd, ContentHash = "h", ParserVersion = "t",
    };

    private static ItemOficial Oficial(Guid pid, int numero, decimal? qtd = null, int? grupo = null, string? vencedor = null) => new()
    {
        Id = Guid.NewGuid(), ProcessId = pid, IdCompraItem = $"of{numero}", NumeroItemCompra = numero, Quantidade = qtd, NumeroGrupo = grupo,
        TemResultado = vencedor is not null, FornecedorCodigo = vencedor, ValorTotalEstimado = 100m, ValorTotalResultado = vencedor is null ? null : 80m,
    };

    private static ItensFavoritos De(Process p) => ItensFavoritos.De(p, "11.111.111/0001-11", []);

    /// <summary>G1 = itens 1 e 2; avulsos 3, 4 e 5. A empresa tem proposta no 4.</summary>
    private static async Task<Process> Seed(TestDbContextFactory f, string? meusItens)
    {
        var db = f.Db;
        var pid = Guid.NewGuid();
        db.Companies.Add(new Company { Id = f.CompanyId, Name = "Minha Empresa", Document = "11.111.111/0001-11" });
        var processo = new Process { Id = pid, CompanyId = f.CompanyId, ComprasGovId = "15812205900332024", MeusItens = meusItens };
        db.Processes.Add(processo);
        var g1 = Item(pid, -1, "G", "G1");
        ProcessItem[] itens = [g1, Item(pid, 1, "S", "1", g1.Id), Item(pid, 2, "S", "2", g1.Id), Item(pid, 3, "I", "3"), Item(pid, 4, "I", "4", qtd: 10), Item(pid, 5, "I", "5")];
        foreach (var i in itens.Where(i => i.Tipo != "G")) i.ValorEstimadoTotal = 100m;
        db.ProcessItems.AddRange(itens);
        Participant Licitante(string doc, string nome) => new() { Id = Guid.NewGuid(), ProcessId = pid, Identificacao = doc, Nome = nome };
        var nos = Licitante(Cnpj, "Minha Empresa");
        var rivalGrupo = Licitante("22222222000122", "Rival do grupo");
        var rivalItem = Licitante("33333333000133", "Rival do 4");
        var alheio = Licitante("44444444000144", "Só no 3");
        db.Participants.AddRange(nos, rivalGrupo, rivalItem, alheio);
        Proposal Proposta(ProcessItem i, Participant p, decimal valor) => new()
        {
            Id = Guid.NewGuid(), ProcessId = pid, ProcessItemId = i.Id, ParticipantId = p.Id, ValorFinalTotal = valor, ContentHash = "h", ParserVersion = "t",
        };
        db.Proposals.AddRange(Proposta(g1, rivalGrupo, 150m), Proposta(itens[4], nos, 90m), Proposta(itens[4], rivalItem, 80m), Proposta(itens[3], alheio, 70m));
        var minuto = 0;
        Message Mensagem(string? item, string texto, string? destinatario = null) => new()
        {
            Id = Guid.NewGuid(), ProcessId = pid, ChaveMensagemOrigem = Guid.NewGuid(), IdentificadorItem = item, Texto = texto,
            IdentificadorDestinatario = destinatario, DataHoraPortal = new DateTime(2026, 12, 1, 10, minuto++, 0, DateTimeKind.Utc),
        };
        db.Messages.AddRange(Mensagem(null, "geral"), Mensagem("", "geral 2"), Mensagem("G1", "do grupo"), Mensagem("4", "do 4"),
            Mensagem("3", "do 3"), Mensagem("5", "para nós", Cnpj), Mensagem("5", "para outro", "44444444000144"));
        db.ItensOficiais.AddRange(Oficial(pid, 1, grupo: 1), Oficial(pid, 2, grupo: 1), Oficial(pid, 3, vencedor: "44444444000144"), Oficial(pid, 4, 10m, vencedor: "33333333000133"));
        await db.SaveChangesAsync();
        return processo;
    }

    [Fact]
    public async Task De_UnePropostaDoCnpjEIndicados_ComGrupoInteiro()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var p = await Seed(f, "2, 20");
        var favoritos = ItensFavoritos.De(p, "11.111.111/0001-11", await f.Db.Proposals.ToListAsync());

        Assert.Equal(["G1", "1", "2", "4"], OrdemItens.Ordenar(p.Items).Where(favoritos.Contem).Select(i => i.Identificador));
        Assert.Equal(3, favoritos.Quantidade); // G1, 4 e o 20, ainda não capturado
        Assert.True(favoritos.TemPropostaDaEmpresa(p.Items.Single(i => i.Identificador == "4")));
        Assert.False(favoritos.TemPropostaDaEmpresa(p.Items.Single(i => i.Identificador == "G1")));
    }

    [Fact]
    public async Task Mensagens_FicamFavoritosAvisosGeraisEDirigidasAEmpresa()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var p = await Seed(f, null);
        var favoritos = ItensFavoritos.De(p, Cnpj, await f.Db.Proposals.ToListAsync());

        var textos = await favoritos.Filtrar(f.Db.Messages.Where(m => m.ProcessId == p.Id)).OrderBy(m => m.DataHoraPortal).Select(m => m.Texto).ToListAsync();

        Assert.Equal(["geral", "geral 2", "do 4", "para nós"], textos);
    }

    [Fact]
    public void Oficiais_NumeroIgualNaoBasta_SeGrupoOuQuantidadeDesmentem()
    {
        var pid = Guid.NewGuid();
        var g1 = Item(pid, -2, "G", "G1");
        var p = new Process { Id = pid, MeusItens = "1-4, 9", Items = [g1, Item(pid, 1, "S", "1", g1.Id), Item(pid, 2, "S", "2", g1.Id), Item(pid, 3, "I", "3", qtd: 5), Item(pid, 4, "I", "4")] };
        ItemOficial[] oficiais =
        [
            Oficial(pid, 1, grupo: 1), Oficial(pid, 2, grupo: 2), Oficial(pid, 3, 50m), Oficial(pid, 4, grupo: 3),
            Oficial(pid, 8, vencedor: Cnpj), Oficial(pid, 9), Oficial(pid, 10),
        ];

        var favoritos = De(p);

        Assert.Equal([1, 8, 9], favoritos.Filtrar(oficiais).Select(o => o.NumeroItemCompra!.Value));
        Assert.Equal(3, favoritos.SemCorrespondenciaOficial(oficiais)); // 2, 3 e 4
        Assert.Equal(0, favoritos.SemCorrespondenciaOficial([]));
    }

    [Fact]
    public void Alternar_GrupoGravaTodosOsItens_EPreservaOsDemais()
    {
        var pid = Guid.NewGuid();
        var g1 = Item(pid, -2, "G", "G1");
        var vazio = Item(pid, -1, "G", "G2");
        ProcessItem[] itens = [g1, Item(pid, 1, "S", "1", g1.Id), Item(pid, 2, "S", "2", g1.Id), vazio, Item(pid, 3, "I", "3")];

        Assert.True(ItensFavoritos.TentarAlternar("7, 20", g1, itens, true, out var marcado));
        Assert.Equal("1-2, 7, 20", marcado);
        Assert.True(ItensFavoritos.TentarAlternar(marcado, g1, itens, false, out var desmarcado));
        Assert.Equal("7, 20", desmarcado);
        Assert.True(ItensFavoritos.TentarAlternar("3", itens[4], itens, false, out var limpo));
        Assert.Null(limpo);
        Assert.False(ItensFavoritos.TentarAlternar("7", vazio, itens, true, out var intacto));
        Assert.Equal("7", intacto);
    }

    [Fact]
    public async Task Relatorio_SoFavoritos_RestringeListasETotais()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var pid = (await Seed(f, "1")).Id;
        f.Db.ChangeTracker.Clear();

        var completo = (await ProcessoRelatorioBuilder.BuildAsync(f.Db, pid, f.CompanyId))!;
        var r = (await ProcessoRelatorioBuilder.BuildAsync(f.Db, pid, f.CompanyId, soFavoritos: true))!;

        Assert.Null(completo.Favoritos);
        Assert.Equal(6, completo.Itens.Count);
        Assert.Equal(4, completo.Licitantes.Count);
        Assert.Equal(7, completo.LinhaDoTempo.Count);

        Assert.Equal(["G1", "1", "2", "4"], r.Itens.Select(i => i.Item.Identificador));
        Assert.DoesNotContain(r.Licitantes, l => l.Licitante.Nome == "Só no 3");
        Assert.Equal(3, r.Licitantes.Count);
        Assert.Equal([1, 2, 4], r.ResultadoOficial.Select(o => o.NumeroItemCompra!.Value).Order());
        Assert.Equal(300m, r.Valores.EstimadoPortal);
        Assert.Equal(300m, r.Valores.EstimadoOficial);
        Assert.Equal(80m, r.Valores.HomologadoOficial);
        Assert.Equal(3, r.Valores.Propostas);
        Assert.Equal(["geral", "geral 2", "do grupo", "do 4", "para nós"], r.LinhaDoTempo.Select(e => e.Texto));

        using var wb = new XLWorkbook(new MemoryStream(ProcessoRelatorioExcel.Gerar(r)));
        Assert.Contains(wb.Worksheet("Resumo").Column(2).CellsUsed(), c => c.GetString() == "Somente favoritos (2)");
        Assert.DoesNotContain(wb.Worksheet("Licitantes").Column(1).CellsUsed(), c => c.GetString() == "Só no 3");
    }

    [Fact]
    public async Task Relatorio_SoFavoritos_SemNenhumFavorito_FicaVazioSemQuebrar()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var pid = (await Seed(f, null)).Id;
        await f.Db.Companies.ExecuteUpdateAsync(s => s.SetProperty(c => c.Document, "99999999000199"));
        f.Db.ChangeTracker.Clear();

        var r = (await ProcessoRelatorioBuilder.BuildAsync(f.Db, pid, f.CompanyId, soFavoritos: true))!;

        Assert.Empty(r.Itens);
        Assert.Empty(r.Licitantes);
        Assert.Empty(r.ResultadoOficial);
        Assert.Equal(["geral", "geral 2"], r.LinhaDoTempo.Select(e => e.Texto));
        Assert.NotEmpty(ProcessoRelatorioExcel.Gerar(r));
    }
}
