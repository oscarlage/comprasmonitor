using System.Text.Json;
using ComprasMonitor.Collector;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ComprasMonitor.UnitTests;

/// <summary>
/// O chat simulado é uma sequência de mensagens numeradas (1 = mais antiga, uma por minuto);
/// <see cref="Pagina"/> devolve o que o portal responderia com aquele total de mensagens.
/// </summary>
public class CoberturaChatTests
{
    private static readonly DateTimeOffset Visita = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset HoraDa(int mensagem) =>
        new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero).AddMinutes(mensagem);

    private static string Corpo(int pagina, int total) => JsonSerializer.Serialize(
        Enumerable.Range(1, total).Reverse().Skip(pagina * 10).Take(10).Select(n => new
        {
            chaveMensagemNaOrigem = new Guid(n, 0, 0, new byte[8]).ToString(),
            texto = $"m{n}",
            dataHora = new DateTime(2026, 12, 1).AddMinutes(n).ToString("yyyy-MM-dd HH:mm:ss.fff"),
        }));

    private static PaginaChatCapturada Pagina(int pagina, int total, double minutos = 0) =>
        new(pagina, Visita.AddMinutes(minutos), Corpo(pagina, total));

    [Fact]
    public void SemCaptura_NaoInventaLacuna() => Assert.Empty(CoberturaChat.Lacunas([]));

    [Fact]
    public void TodasAsPaginasSeguidas_SemLacuna() =>
        Assert.Empty(CoberturaChat.Lacunas([Pagina(0, 25), Pagina(1, 25, 1), Pagina(2, 25, 2)]));

    [Fact]
    public void UltimaPaginaCheia_SoConfirmaInicioComPaginaVazia()
    {
        var lacuna = Assert.Single(CoberturaChat.Lacunas([Pagina(0, 20), Pagina(1, 20, 1)]));
        Assert.Equal(new LacunaChat(null, HoraDa(1), 3), lacuna);
        Assert.Empty(CoberturaChat.Lacunas([Pagina(0, 20), Pagina(1, 20, 1), Pagina(2, 20, 2)]));
    }

    [Fact]
    public void PaginaPulada_IndicaIntervaloEPagina()
    {
        var lacuna = Assert.Single(CoberturaChat.Lacunas([Pagina(0, 35), Pagina(1, 35, 1), Pagina(3, 35, 2)]));
        Assert.Equal(new LacunaChat(HoraDa(5), HoraDa(16), 3), lacuna);
    }

    [Fact]
    public void SemAPaginaMaisRecente_AcusaMensagensNovas()
    {
        var lacuna = Assert.Single(CoberturaChat.Lacunas([Pagina(1, 25), Pagina(2, 25, 1)]));
        Assert.Equal(new LacunaChat(HoraDa(15), null, 1), lacuna);
    }

    [Fact]
    public void VisitaPosterior_ComMensagensNovas_ComparaConteudoENaoNumeroDePagina()
    {
        PaginaChatCapturada[] ontem = [Pagina(0, 25), Pagina(1, 25, 1), Pagina(2, 25, 2)];

        // 5 mensagens novas: a página 0 de hoje ainda alcança a de ontem.
        Assert.Empty(CoberturaChat.Lacunas([.. ontem, Pagina(0, 30, 1440)]));

        // 30 novas: a página 0 cobre só as 10 últimas, embora "0, 1 e 2" já constem capturadas.
        var lacuna = Assert.Single(CoberturaChat.Lacunas([.. ontem, Pagina(0, 55, 1440)]));
        Assert.Equal(new LacunaChat(HoraDa(25), HoraDa(46), 2), lacuna);
    }

    [Fact]
    public void PaginacaoDeTrasParaFrente_SemMensagemEmComum_NaoUne() =>
        Assert.Single(CoberturaChat.Lacunas([Pagina(1, 15), Pagina(0, 15, 1)]));

    [Fact]
    public async Task Cobertura_TrazLacunasEContagemDeItens()
    {
        const string compra = "15812205004492026";
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var id = Guid.NewGuid();
        f.Db.Companies.Add(new Company { Id = f.CompanyId, Name = "Teste", Document = "12345678000190" });
        f.Db.Processes.Add(new Process { Id = id, CompanyId = f.CompanyId, ComprasGovId = compra });
        for (var n = 1; n <= 3; n++)
            f.Db.ItensOficiais.Add(new ItemOficial { Id = Guid.NewGuid(), ProcessId = id, IdCompraItem = $"{compra}{n}" });
        await f.Db.SaveChangesAsync();
        IngestCaptura Chat(int pagina) =>
            new($"/comprasnet-mensagem/api/v2/chat/{compra}?page={pagina}", 206, Corpo(pagina, 35), DateTimeOffset.UtcNow);
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(compra, [Chat(0), Chat(1), Chat(3)]), default);

        var cobertura = Assert.IsType<Ok<CoberturaResponse>>(
            await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, compra, default)).Value!;

        Assert.Equal(new LacunaChat(HoraDa(5), HoraDa(16), 3), Assert.Single(cobertura.ChatLacunas));
        Assert.Equal(0, cobertura.ItensConhecidos);
        Assert.Equal(3, cobertura.ItensOficiais);
    }
}
