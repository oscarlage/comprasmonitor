using System.Net;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector.Integracao3ip;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure.Integracao3ip;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ComprasMonitor.UnitTests;

/// <summary>Incidentes automáticos e chamados de usuário enviados ao SupportCore.</summary>
public class SupportCoreTests
{
    private static readonly DateTimeOffset Agora = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
    private static readonly ConfigSupportcore Cfg = new("https://suporte.test/api/v1", "chave-0123456789abcdef");

    private static Exception Lancada()
    {
        try { throw new InvalidOperationException("falhou para fulano@cliente.com.br CNPJ 12.345.678/0001-95"); }
        catch (Exception ex) { return ex; }
    }

    [Fact]
    public void Incidente_SemMensagemDaExcecao_EHashEstavel()
    {
        var ex = Lancada();
        var i = new SupportCore.Incidente("ExtracaoBackgroundService", ex.GetType().FullName!, SupportCore.PrimeiroFrame(ex), null, null, null, null);
        var payload = SupportCore.PayloadIncidente(i, "production", "1.0", Agora);

        var json = payload.ToJsonString();
        Assert.DoesNotContain("fulano", json);
        Assert.DoesNotContain("12.345.678", json);
        Assert.Equal("job_failed", payload["error_type"]!.GetValue<string>());
        Assert.StartsWith("comprasmonitor:error:", payload["external_reference"]!.GetValue<string>());
        Assert.Contains("SupportCoreTests.Lancada", payload["description"]!.GetValue<string>());
        Assert.Equal(SupportCore.TraceHash(i), SupportCore.TraceHash(i with { }));
    }

    [Fact]
    public void LoggerProvider_RegistraErroComExcecao_UmaVezPorHora()
    {
        var fila = new IncidentesSupportCore();
        var logger = new SupportCoreLoggerProvider(fila, new HttpContextAccessor()).CreateLogger("ComprasMonitor.Web.Infrastructure.ExtracaoBackgroundService");

        logger.LogError(Lancada(), "Falha no ciclo");
        logger.LogError(Lancada(), "Falha no ciclo de novo");
        logger.LogWarning(Lancada(), "aviso não vira incidente");
        logger.LogError("erro sem exceção não vira incidente");

        Assert.True(fila.Leitor.TryRead(out var incidente));
        Assert.Equal("ExtracaoBackgroundService", incidente!.Categoria);
        Assert.False(fila.Leitor.TryRead(out _));

        var ef = new SupportCoreLoggerProvider(fila, new HttpContextAccessor()).CreateLogger("Microsoft.EntityFrameworkCore.Database.Command");
        ef.LogError(new TimeoutException(), "repetido pelo EF");
        Assert.False(fila.Leitor.TryRead(out _));
    }

    [Fact]
    public async Task Chamado_EnviadoComSolicitante_EFalhaFicaPendente()
    {
        var companyId = Guid.NewGuid();
        using var f = new TestDbContextFactory(companyId);
        var usuario = new User { Id = Guid.NewGuid(), CompanyId = companyId, Name = "Ana", Email = "ana@seger.test", PasswordHash = "x" };
        f.Db.Companies.Add(new Company { Id = companyId, Name = "Seger", Document = "12345678000195" });
        f.Db.Users.Add(usuario);
        var chamado = new ChamadoSuporte
        {
            Id = Guid.NewGuid(), CompanyId = companyId, UsuarioId = usuario.Id, Categoria = "sugestao",
            Titulo = "Filtro por UF", Descricao = "Gostaria de filtrar órgãos por UF e esfera.", CriadoEm = Agora,
        };
        f.Db.ChamadosSuporte.Add(chamado);
        await f.Db.SaveChangesAsync();

        var status = HttpStatusCode.ServiceUnavailable;
        JsonNode? enviado = null;
        var http = new HttpClient(new StubHttpHandler(req =>
        {
            enviado = JsonNode.Parse(req.Content!.ReadAsStringAsync().Result);
            return new HttpResponseMessage(status) { Content = new StringContent("""{"ticket_id":"T-881"}""") };
        }));

        Assert.False(await SuporteChamados.EnviarAsync(f.Db, http, Cfg, chamado.Id, "production", Agora, default));
        Assert.Equal(SituacaoChamado.Falha, (await f.Db.ChamadosSuporte.SingleAsync()).Situacao);

        status = HttpStatusCode.Created;
        Assert.True(await SuporteChamados.EnviarAsync(f.Db, http, Cfg, chamado.Id, "production", Agora, default));
        var c = await f.Db.ChamadosSuporte.SingleAsync();
        Assert.Equal((SituacaoChamado.Enviado, "T-881", 2), (c.Situacao, c.TicketExterno, c.Tentativas));
        Assert.Equal("unknown", enviado!["error_type"]!.GetValue<string>());
        Assert.Equal("ana@seger.test", enviado["requester_email"]!.GetValue<string>());
        Assert.Equal("sugestao", enviado["metadata"]!["category"]!.GetValue<string>());
        Assert.Equal($"comprasmonitor:ticket:{chamado.Id:N}", enviado["external_reference"]!.GetValue<string>());
    }
}
