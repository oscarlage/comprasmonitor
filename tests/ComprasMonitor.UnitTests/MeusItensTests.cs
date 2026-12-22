using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class MeusItensTests
{
    private const string Compra = "15812205004492026";

    [Theory]
    [InlineData("1-10, 15, 22", "1-10, 15, 22")]
    [InlineData(" 3;1 - 2 , 7,7", "1-3, 7")]
    [InlineData("5", "5")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Selecao_Normaliza(string? texto, string? esperado) =>
        Assert.Equal(esperado, SelecaoItens.Escrever(SelecaoItens.Ler(texto)!));

    [Theory]
    [InlineData("0")]
    [InlineData("10-1")]
    [InlineData("1 2")]
    [InlineData("1-2-3")]
    [InlineData("G1")]
    [InlineData("12345")]
    public void Selecao_RecusaTextoAmbiguo(string texto) => Assert.Null(SelecaoItens.Ler(texto));

    [Fact]
    public async Task Cobertura_UneIndicadosEItensComPropostaDoCnpj()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        f.Db.Companies.Add(new Company { Id = f.CompanyId, Name = "Teste", Document = "12.345.678/0001-90" });
        f.Db.Processes.Add(new Process { Id = Guid.NewGuid(), CompanyId = f.CompanyId, ComprasGovId = Compra });
        await f.Db.SaveChangesAsync();
        IngestCaptura Propostas(int numero, string cnpj) => new(
            $"/comprasnet-fase-externa/api/public/v1/compras/{Compra}/itens/{numero}/propostas", 200,
            $$$"""{"numero":{{{numero}}},"tipo":"I","identificador":"{{{numero}}}","propostasItem":[{"participante":{"identificacao":"{{{cnpj}}}","nome":"Fornecedor"},"valores":{}}]}""",
            DateTimeOffset.UtcNow);
        await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId,
            new(Compra, [Propostas(4, "12345678000190"), Propostas(8, "99999999000199")]), default);

        await ComprasGovIngestEndpoint.HandleMeusItensAsync(f.Db, Compra, new("8, 20"), default);

        var cobertura = Assert.IsType<Ok<CoberturaResponse>>(
            await ComprasGovIngestEndpoint.HandleCoberturaAsync(f.Db, Compra, default)).Value!;
        Assert.Equal("8, 20", cobertura.MeusItensTexto);
        Assert.Equal([(4, true), (8, true), (20, false)], cobertura.MeusItens.Select(i => (i.Numero, i.PropostasCapturadasEm is not null)));

        // Texto inválido não apaga a indicação; vazio limpa, e o item do CNPJ continua.
        var invalido = await ComprasGovIngestEndpoint.HandleMeusItensAsync(f.Db, Compra, new("abc"), default);
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(invalido).StatusCode);
        Assert.Equal("8, 20", (await f.Db.Processes.SingleAsync()).MeusItens);
        await ComprasGovIngestEndpoint.HandleMeusItensAsync(f.Db, Compra, new(""), default);
        Assert.Null((await f.Db.Processes.SingleAsync()).MeusItens);
        Assert.IsType<NotFound>(await ComprasGovIngestEndpoint.HandleMeusItensAsync(f.Db, "99999999999999999", new("1"), default));
    }
}
