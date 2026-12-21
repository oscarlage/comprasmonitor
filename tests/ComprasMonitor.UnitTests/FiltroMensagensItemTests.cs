using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class FiltroMensagensItemTests
{
    private static Message Mensagem(Guid processId, string? item, int minuto) => new()
    {
        Id = Guid.NewGuid(), ProcessId = processId, ChaveMensagemOrigem = Guid.NewGuid(), IdentificadorItem = item,
        Texto = $"msg {item ?? "certame"} {minuto}", DataHoraPortal = new DateTime(2026, 12, 18, 10, minuto, 0, DateTimeKind.Utc),
        CollectedAt = DateTimeOffset.UtcNow,
    };

    private static ProcessItem Item(Guid processId, int numero, string tipo, string identificador, string? descricao, Guid? pai = null) => new()
    {
        Id = Guid.NewGuid(), ProcessId = processId, Numero = numero, Tipo = tipo, Identificador = identificador,
        Descricao = descricao, ParentItemId = pai, ContentHash = "h", ParserVersion = "1", CollectedAt = DateTimeOffset.UtcNow,
    };

    private static async Task<Guid> Seed(TestDbContextFactory f)
    {
        var processId = Guid.NewGuid();
        f.Db.Companies.Add(new Company { Id = f.CompanyId, Name = "Teste", Document = "12345678000190" });
        f.Db.Processes.Add(new Process { Id = processId, CompanyId = f.CompanyId, ComprasGovId = "15812205004492026" });
        f.Db.Messages.AddRange(
            Mensagem(processId, "G1", 1), Mensagem(processId, "G1", 2), Mensagem(processId, "3", 3),
            Mensagem(processId, null, 4), Mensagem(processId, "", 5), Mensagem(processId, "19", 6));
        // Outro processo da mesma empresa: não pode entrar na contagem nem no filtro.
        var outro = Guid.NewGuid();
        f.Db.Processes.Add(new Process { Id = outro, CompanyId = f.CompanyId, ComprasGovId = "92791905000192026" });
        f.Db.Messages.Add(Mensagem(outro, "G1", 7));
        await f.Db.SaveChangesAsync();
        return processId;
    }

    [Theory]
    [InlineData(null, 6)]
    [InlineData("", 6)]
    [InlineData("G1", 2)]
    [InlineData("3", 1)]
    [InlineData(FiltroMensagensItem.SemItem, 2)]
    [InlineData("99", 0)]
    public async Task Aplicar_FiltraPeloIdentificadorExato(string? filtro, int esperado)
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var processId = await Seed(f);

        var mensagens = await FiltroMensagensItem.Aplicar(f.Db.Messages.Where(m => m.ProcessId == processId), filtro).ToListAsync();

        Assert.Equal(esperado, mensagens.Count);
        if (filtro is { Length: > 0 } and not FiltroMensagensItem.SemItem)
            Assert.All(mensagens, m => Assert.Equal(filtro, m.IdentificadorItem));
    }

    [Fact]
    public async Task Opcoes_SeguemOrdemDosItens_ComDescricaoEContagem()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var processId = await Seed(f);
        var grupo = Item(processId, -1, "G", "G1", "Switches de acesso");
        var itens = new List<ProcessItem>
        {
            grupo,
            Item(processId, 3, "S", "3", "Switch 48 portas PoE+ com uplinks 10G e fonte redundante hot-swap, gerenciável", grupo.Id),
            Item(processId, 4, "S", "4", "Sem mensagens", grupo.Id),
        };
        // Mesma consulta de contagem da página (Details.cshtml.cs).
        var quantidade = await f.Db.Messages.Where(m => m.ProcessId == processId)
            .GroupBy(m => m.IdentificadorItem ?? "").Select(g => new { g.Key, Quantidade = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Quantidade);

        var opcoes = FiltroMensagensItem.Opcoes(quantidade, itens);

        Assert.Collection(opcoes,
            o => Assert.Equal(new OpcaoFiltroMensagens("G1", "Grupo 1 — Switches de acesso", 2), o),
            o =>
            {
                Assert.Equal("3", o.Valor);
                Assert.Equal(1, o.Quantidade);
                Assert.StartsWith("Item 3 — Switch 48 portas", o.Rotulo);
                Assert.EndsWith("...", o.Rotulo);
            },
            // Item ainda não capturado na lista de itens: aparece só pelo identificador.
            o => Assert.Equal(new OpcaoFiltroMensagens("19", "Item 19", 1), o),
            o => Assert.Equal(new OpcaoFiltroMensagens(FiltroMensagensItem.SemItem, "Certame (sem item)", 2), o));
    }

    [Fact]
    public void Opcoes_SemMensagens_ListaVazia()
        => Assert.Empty(FiltroMensagensItem.Opcoes(new Dictionary<string, int>(), []));
}
