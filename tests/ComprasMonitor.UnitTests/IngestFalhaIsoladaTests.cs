using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

/// <summary>
/// Incidente de 23/12/2026: o quadro informativo trouxe o mesmo texto duas vezes na mesma
/// resposta, a gravação violou IX_Informativos_ProcessId_ContentHash e o lote inteiro da
/// extensão voltou HTTP 500 — os detalhamentos dos itens 11 a 18, no mesmo lote, nunca
/// entraram, e a extensão reenviava o lote sem fim.
/// </summary>
public class IngestFalhaIsoladaTests
{
    private const string Compra = "15812205004492026";

    private static async Task<Guid> Seed(TestDbContextFactory f)
    {
        var id = Guid.NewGuid();
        f.Db.Companies.Add(new Company { Id = f.CompanyId, Name = "Teste", Document = "12345678000190" });
        f.Db.Processes.Add(new Process { Id = id, CompanyId = f.CompanyId, ComprasGovId = Compra });
        await f.Db.SaveChangesAsync();
        return id;
    }

    private static IngestCaptura Capture(string url, string body, int status = 200) => new(url, status, body, DateTimeOffset.UtcNow);

    private const string ChatUmaMensagem = """
        {"content":[{"chaveMensagemNaOrigem":"0b6f1c3e-2222-4a2b-9c3d-000000000001","texto":"Sessão agendada.","categoria":"9","dataHora":"2026-12-22 10:00:00.000","tipoRemetente":"0"}],
         "totalElements":1,"totalPages":1,"number":0,"size":10}
        """;

    [Fact]
    public async Task InformativoRepetidoNaMesmaResposta_GravaUmSo_ECompletaAResposta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var processId = await Seed(f);
        var corpo = """
            [{"tipo":"E","dataHoraInclusao":"2026-12-20T10:00:00","mensagem":"Qual o prazo de entrega?"},
             {"tipo":"E","dataHoraInclusao":"2026-12-20T10:00:00","mensagem":"Qual o prazo de entrega?","resposta":"30 dias."},
             {"tipo":"A","dataHoraInclusao":"2026-12-21T09:00:00","mensagem":"Sessão remarcada."}]
            """;

        var result = Assert.IsType<Ok<IngestResponse>>(await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId,
            new(Compra, [Capture($"/comprasnet-fase-externa/api/public/v1/compras/{Compra}/quadro-informativo/esclarecimentos", corpo)]), default));

        var r = Assert.Single(result.Value!.Resultados);
        Assert.True(r.Processado);
        Assert.Equal(2, r.Novos);
        var informativos = await f.Db.Informativos.Where(i => i.ProcessId == processId).ToListAsync();
        Assert.Equal(2, informativos.Count);
        Assert.Equal("30 dias.", informativos.Single(i => i.Mensagem == "Qual o prazo de entrega?").Resposta);
    }

    [Fact]
    public async Task CapturaQueFalha_NaoDerrubaAsDemaisDoLote()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var processId = await Seed(f);
        var lista = """[{"numero":1,"tipo":"I","identificador":"1","descricao":"Switch 24 portas"}]""";
        // Número fora de int: int.Parse lança dentro do processamento da captura.
        var falha = Capture($"/comprasnet-fase-externa/api/public/v1/compras/{Compra}/itens/99999999999/detalhamento", "{}");

        var result = Assert.IsType<Ok<IngestResponse>>(await ComprasGovIngestEndpoint.HandleAsync(f.Db, f.CompanyId, new(Compra, [
            Capture($"/comprasnet-fase-externa/api/public/v1/compras/{Compra}/itens", lista),
            falha,
            Capture($"/comprasnet-mensagem/api/v2/chat/{Compra}?page=0", ChatUmaMensagem, 206),
        ]), default));

        var resultados = result.Value!.Resultados;
        Assert.Equal(ComprasGovIngestEndpoint.ErroAoProcessar, resultados.Single(r => r.Url.Contains("99999999999")).ClassificadoComo);
        Assert.False(resultados.Single(r => r.Url.Contains("99999999999")).Processado);
        Assert.Equal(2, resultados.Count(r => r.Processado));

        Assert.Equal(1, await f.Db.ProcessItems.CountAsync(i => i.ProcessId == processId));
        Assert.Equal(1, await f.Db.Messages.CountAsync(m => m.ProcessId == processId));
        var sync = await f.Db.SyncRuns.SingleAsync(s => s.ProcessId == processId);
        Assert.Equal(1, sync.ItemsFound);
        Assert.Equal(1, sync.MessagesNew);
        var process = await f.Db.Processes.AsNoTracking().SingleAsync(p => p.Id == processId);
        Assert.NotNull(process.LastSyncAt);
        Assert.NotNull(process.LastMessageAt);
    }
}
