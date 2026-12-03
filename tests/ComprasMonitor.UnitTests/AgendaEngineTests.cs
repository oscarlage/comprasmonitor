using ComprasMonitor.Collector.Alerting;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class AgendaEngineTests
{
    private static async Task<Guid> SeedProcess(TestDbContextFactory factory)
    {
        var processId = Guid.NewGuid();
        factory.Db.Companies.Add(new Company { Id = factory.CompanyId, Name = "Teste", Document = "12345678000190" });
        factory.Db.Processes.Add(new Process { Id = processId, CompanyId = factory.CompanyId, ComprasGovId = "92791905000192026" });
        await factory.Db.SaveChangesAsync();
        return processId;
    }

    private static Message NovaMensagem(Guid processId, string texto, DateTime dataHoraPortalUtc) => new()
    {
        Id = Guid.NewGuid(),
        ProcessId = processId,
        ChaveMensagemOrigem = Guid.NewGuid(),
        Texto = texto,
        DataHoraPortal = dataHoraPortalUtc,
        CollectedAt = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task MensagemComReabertura_CriaEventoAgendado()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcess(f);
        var mensagem = NovaMensagem(processId, "Retomaremos a sessão amanhã às 13:30.", new DateTime(2026, 9, 14, 13, 0, 0, DateTimeKind.Utc));
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AgendaEngine.EvaluateNovasMensagensAsync(f.Db, processId, [mensagem]);

        var evento = await f.Db.AgendaEventos.SingleAsync();
        Assert.Equal(AgendaEventoStatus.Agendado, evento.Status);
        Assert.Equal(AgendaEventoTipos.SessionReopening, evento.Tipo);
        Assert.Equal(mensagem.Id, evento.OrigemMensagemId);
    }

    [Fact]
    public async Task NovoHorarioAnunciado_ReagendaOAnteriorEmVezDeDuplicar()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcess(f);
        var primeira = NovaMensagem(processId, "Retomaremos a sessão amanhã às 13:30.", new DateTime(2026, 9, 14, 13, 0, 0, DateTimeKind.Utc));
        f.Db.Messages.Add(primeira);
        await f.Db.SaveChangesAsync();
        await AgendaEngine.EvaluateNovasMensagensAsync(f.Db, processId, [primeira]);

        var segunda = NovaMensagem(processId, "A sessão será retomada às 15:00.", new DateTime(2026, 9, 14, 14, 0, 0, DateTimeKind.Utc));
        f.Db.Messages.Add(segunda);
        await f.Db.SaveChangesAsync();
        await AgendaEngine.EvaluateNovasMensagensAsync(f.Db, processId, [segunda]);

        Assert.Equal(2, await f.Db.AgendaEventos.CountAsync());
        var anterior = await f.Db.AgendaEventos.SingleAsync(e => e.OrigemMensagemId == primeira.Id);
        var novo = await f.Db.AgendaEventos.SingleAsync(e => e.OrigemMensagemId == segunda.Id);
        Assert.Equal(AgendaEventoStatus.Reagendado, anterior.Status);
        Assert.Equal(novo.Id, anterior.SubstituidoPorId);
        Assert.Equal(AgendaEventoStatus.Agendado, novo.Status);
    }

    [Fact]
    public async Task MesmoHorarioReconfirmado_NaoDuplica()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcess(f);
        var primeira = NovaMensagem(processId, "Retomaremos a sessão amanhã às 13:30.", new DateTime(2026, 9, 14, 13, 0, 0, DateTimeKind.Utc));
        f.Db.Messages.Add(primeira);
        await f.Db.SaveChangesAsync();
        await AgendaEngine.EvaluateNovasMensagensAsync(f.Db, processId, [primeira]);

        var segunda = NovaMensagem(processId, "Reforçando: retomaremos a sessão amanhã às 13:30.", new DateTime(2026, 9, 14, 14, 0, 0, DateTimeKind.Utc));
        f.Db.Messages.Add(segunda);
        await f.Db.SaveChangesAsync();
        await AgendaEngine.EvaluateNovasMensagensAsync(f.Db, processId, [segunda]);

        Assert.Single(await f.Db.AgendaEventos.ToListAsync());
    }

    [Fact]
    public async Task MensagemSemMencaoASessao_NaoCriaEvento()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var processId = await SeedProcess(f);
        var mensagem = NovaMensagem(processId, "A proposta vence em 10/09/2026 às 17:00.", new DateTime(2026, 9, 14, 13, 0, 0, DateTimeKind.Utc));
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AgendaEngine.EvaluateNovasMensagensAsync(f.Db, processId, [mensagem]);

        Assert.Empty(await f.Db.AgendaEventos.ToListAsync());
    }
}
