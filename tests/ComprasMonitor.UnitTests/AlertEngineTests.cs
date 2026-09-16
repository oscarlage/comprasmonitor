using ComprasMonitor.Collector.Alerting;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class AlertEngineTests
{
    private static async Task<(Guid ProcessId, Guid VendedorId)> SeedAsync(TestDbContextFactory factory, bool comRegraMencao = true)
    {
        var companyId = factory.CompanyId;
        var processId = Guid.NewGuid();
        var vendedorId = Guid.NewGuid();

        factory.Db.Companies.Add(new Company
        {
            Id = companyId, Name = "SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A.", Document = "04287754000125",
        });
        factory.Db.Users.Add(new User { Id = vendedorId, CompanyId = companyId, Name = "Vendedor", Email = "vendedor@teste.com", PasswordHash = "x" });
        factory.Db.Processes.Add(new Process { Id = processId, CompanyId = companyId, ComprasGovId = "92791905000192026" });
        factory.Db.ProcessAssignments.Add(new ProcessAssignment { Id = Guid.NewGuid(), ProcessId = processId, UserId = vendedorId, Papel = AssignmentRole.Vendedor });
        factory.Db.NotificationChannels.Add(new NotificationChannel
        {
            Id = Guid.NewGuid(), UserId = vendedorId, Tipo = NotificationChannelType.Sistema,
            Endereco = "", Verificado = true, Ativo = true,
        });
        if (comRegraMencao)
        {
            factory.Db.AlertRules.Add(new AlertRule
            {
                Id = Guid.NewGuid(), CompanyId = companyId, Evento = "mencao_empresa", Severidade = AlertSeverity.Critico,
                NotificarVendedor = true, NotificarGerente = true, Canais = ["sistema"], IgnoraSilencio = true, Ativo = true,
            });
        }
        await factory.Db.SaveChangesAsync();
        return (processId, vendedorId);
    }

    private static Message NovaMensagem(Guid processId, string texto) => new()
    {
        Id = Guid.NewGuid(), ProcessId = processId, ChaveMensagemOrigem = Guid.NewGuid(),
        Texto = texto, DataHoraPortal = DateTime.UtcNow, CollectedAt = DateTimeOffset.UtcNow,
    };

    [Fact]
    public async Task MencaoNoTexto_CriaAlertaCriticoEEntregaNoCanalSistema()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, vendedorId) = await SeedAsync(f);
        var mensagem = NovaMensagem(processId, "Solicitamos manifestação da empresa SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A.");
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);

        var alert = await f.Db.Alerts.SingleAsync();
        Assert.Equal("mencao_empresa", alert.Evento);
        Assert.Equal(AlertSeverity.Critico, alert.Severidade);
        var entrega = await f.Db.AlertDeliveries.SingleAsync();
        Assert.Equal(vendedorId, entrega.UserId);
        Assert.Equal(NotificationChannelType.Sistema, entrega.TipoCanal);
        Assert.Equal(AlertDeliveryStatus.Pendente, entrega.Status);
    }

    [Fact]
    public async Task MesmaMensagemProcessadaDeNovo_NaoDuplicaAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, _) = await SeedAsync(f);
        var mensagem = NovaMensagem(processId, "A empresa SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A. foi convocada.");
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);
        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);

        Assert.Single(await f.Db.Alerts.ToListAsync());
    }

    [Fact]
    public async Task SemRegraAtiva_NaoCriaAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, _) = await SeedAsync(f, comRegraMencao: false);
        var mensagem = NovaMensagem(processId, "A empresa SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A. foi convocada.");
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);

        Assert.Empty(await f.Db.Alerts.ToListAsync());
    }

    [Fact]
    public async Task MensagemSemMencao_NaoCriaAlerta()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, _) = await SeedAsync(f);
        var mensagem = NovaMensagem(processId, "A sessão foi encerrada às 18h.");
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();

        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);

        Assert.Empty(await f.Db.Alerts.ToListAsync());
    }
}
