using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace ComprasMonitor.UnitTests;

public class AlertasEndpointTests
{
    private static async Task<(Guid ProcessId, Guid VendedorId, Guid OutroUsuarioId, Guid DeliveryId)> SeedAsync(TestDbContextFactory factory)
    {
        var companyId = factory.CompanyId;
        var processId = Guid.NewGuid();
        var vendedorId = Guid.NewGuid();
        var outroUsuarioId = Guid.NewGuid();

        factory.Db.Companies.Add(new Company { Id = companyId, Name = "Teste", Document = "12345678000190" });
        factory.Db.Users.AddRange(
            new User { Id = vendedorId, CompanyId = companyId, Name = "Vendedor", Email = "vendedor@teste.com", PasswordHash = "x" },
            new User { Id = outroUsuarioId, CompanyId = companyId, Name = "Outro", Email = "outro@teste.com", PasswordHash = "x" });
        factory.Db.Processes.Add(new Process { Id = processId, CompanyId = companyId, ComprasGovId = "92791905000192026" });

        var canal = new NotificationChannel { Id = Guid.NewGuid(), UserId = vendedorId, Tipo = NotificationChannelType.Sistema, Endereco = "", Verificado = true, Ativo = true };
        factory.Db.NotificationChannels.Add(canal);

        var alert = new Alert
        {
            Id = Guid.NewGuid(), CompanyId = companyId, ProcessId = processId, Evento = "mencao_empresa",
            Severidade = AlertSeverity.Critico, Titulo = "Empresa mencionada", Corpo = "texto",
            OrigemTipo = "message", OrigemId = Guid.NewGuid(), DedupKey = "mencao_empresa:x:y", CreatedAt = DateTimeOffset.UtcNow,
        };
        factory.Db.Alerts.Add(alert);

        var deliveryId = Guid.NewGuid();
        factory.Db.AlertDeliveries.Add(new AlertDelivery
        {
            Id = deliveryId, AlertId = alert.Id, UserId = vendedorId, ChannelId = canal.Id,
            TipoCanal = NotificationChannelType.Sistema, EnderecoMascarado = "", Status = AlertDeliveryStatus.Pendente,
            TokenReconhecimento = Guid.NewGuid().ToString("N"),
        });
        await factory.Db.SaveChangesAsync();

        return (processId, vendedorId, outroUsuarioId, deliveryId);
    }

    [Fact]
    public async Task Pendentes_RetornaSoAsDoUsuarioAtual()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (processId, vendedorId, outroUsuarioId, _) = await SeedAsync(f);

        var doVendedor = Assert.IsType<Ok<List<AlertasEndpoint.PendenteView>>>(await AlertasEndpoint.HandlePendentesAsync(f.Db, vendedorId, default));
        Assert.Single(doVendedor.Value!);
        Assert.Equal(processId, doVendedor.Value![0].ProcessId);

        var doOutro = Assert.IsType<Ok<List<AlertasEndpoint.PendenteView>>>(await AlertasEndpoint.HandlePendentesAsync(f.Db, outroUsuarioId, default));
        Assert.Empty(doOutro.Value!);
    }

    [Fact]
    public async Task Reconhecer_MarcaStatusEData()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (_, vendedorId, _, deliveryId) = await SeedAsync(f);

        await AlertasEndpoint.HandleReconhecerAsync(f.Db, vendedorId, deliveryId, default);

        var entrega = await f.Db.AlertDeliveries.SingleAsync();
        Assert.Equal(AlertDeliveryStatus.Reconhecido, entrega.Status);
        Assert.NotNull(entrega.ReconhecidoEm);

        var pendentesDepois = Assert.IsType<Ok<List<AlertasEndpoint.PendenteView>>>(await AlertasEndpoint.HandlePendentesAsync(f.Db, vendedorId, default));
        Assert.Empty(pendentesDepois.Value!);
    }

    [Fact]
    public async Task Reconhecer_NegaSeNaoForDoUsuario()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (_, _, outroUsuarioId, deliveryId) = await SeedAsync(f);

        var resultado = await AlertasEndpoint.HandleReconhecerAsync(f.Db, outroUsuarioId, deliveryId, default);

        Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(resultado);
        Assert.Equal(403, ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)resultado).StatusCode);
        var entrega = await f.Db.AlertDeliveries.SingleAsync();
        Assert.Equal(AlertDeliveryStatus.Pendente, entrega.Status);
    }
}
