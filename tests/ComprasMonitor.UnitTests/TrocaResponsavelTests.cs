using System.Text.Json;
using System.Text.Json.Nodes;
using ComprasMonitor.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using ComprasMonitor.Web.Infrastructure.Integracao3ip;

namespace ComprasMonitor.UnitTests;

public partial class Integracao3ipTests
{
    private const string GlobalResponsavel = "01ARZ3NDEKTSV4RRFFQ69G5FAV";
    private const string TenantResponsavel = "01ARZ3NDEKTSV4RRFFQ69G5FAW";
    private const string IdentidadeResponsavel = "01ARZ3NDEKTSV4RRFFQ69G5FAX";

    private async Task PrepararResponsavelAsync(TestDbContextFactory f)
    {
        await ConfigurarAsync(f);
        var provisionamento = JsonSerializer.SerializeToNode(Provisao("provisao-responsavel", status: "suspended"))!;
        provisionamento["global_tenant_id"] = GlobalResponsavel;
        provisionamento["authcore"]!["tenant_id"] = TenantResponsavel;
        Assert.Equal(200, (await EnviarEventoAsync(f, "provisao-responsavel", provisionamento)).Status);
        f.Db.ChangeTracker.Clear();
    }

    private static JsonNode EventoResponsavel(string eventId = "troca-1", long versao = 1) => JsonSerializer.SerializeToNode(new
    {
        event_id = eventId, event_type = "tenant.admin_changed", product_code = "comprasmonitor", global_tenant_id = GlobalResponsavel,
        authcore = new { tenant_id = TenantResponsavel },
        admin_user = new { identity_id = IdentidadeResponsavel, name = "Novo responsavel", email = "novo@example.test" },
        owner_change = new { operation_id = "01ARZ3NDEKTSV4RRFFQ69G5FAY", version = versao },
        subscription = new { status = "active" }, // A troca não pode aplicar o snapshot comercial.
    })!;

    [Fact]
    public async Task TrocaResponsavel_HttpRealConfirmaPersistenciaEProtecao()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        await PrepararResponsavelAsync(f);
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton<IDataProtectionProvider>(_dp);
        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        Integracao3ipEndpoints.Map(app, companyId => f.NovoContexto(companyId));
        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            var corpo = Json(EventoResponsavel());
            using var semAssinatura = await client.PostAsync("/v1/integracao/billingcore/eventos", new ByteArrayContent(corpo));
            Assert.Equal(401, (int)semAssinatura.StatusCode);
            var (ts, nonce, sig) = AssinarEvento("troca-1", corpo);
            // A janela HMAC usa o relógio real do endpoint, não a data fixa das fixtures.
            ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            var mac = System.Security.Cryptography.HMACSHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Hmac),
                System.Text.Encoding.UTF8.GetBytes($"{ts}\n{nonce}\ntroca-1\n").Concat(corpo).ToArray());
            sig = "sha256=" + Convert.ToHexStringLower(mac);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/integracao/billingcore/eventos") { Content = new ByteArrayContent(corpo) };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TokenServico);
            foreach (var (key, value) in new[] { ("X-Event-Id", "troca-1"), ("X-Timestamp", ts), ("X-Nonce", nonce), ("X-Signature", sig) })
                request.Headers.Add(key, value);
            using var response = await client.SendAsync(request);
            Assert.Equal(200, (int)response.StatusCode);
            var receipt = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            Assert.Equal("synchronized", receipt["status"]!.GetValue<string>());
            f.Db.ChangeTracker.Clear();
            Assert.Equal(IdentidadeResponsavel, (await f.Db.AssinaturasEmpresas.IgnoreQueryFilters().SingleAsync()).ResponsavelIdentidadeId);
        }
        finally { await app.StopAsync(); }
    }

    [Fact]
    public async Task TrocaResponsavel_PreservaSuspensaoEAdministradorAnterior_EConfirmaReplay()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        await PrepararResponsavelAsync(f);
        var anterior = await f.Db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        var evento = EventoResponsavel();
        var resposta = await EnviarEventoAsync(f, "troca-1", evento);
        Assert.Equal(200, resposta.Status);
        var recibo = JsonSerializer.SerializeToNode(resposta.Corpo)!;
        Assert.Equal("synchronized", recibo["status"]!.GetValue<string>());
        Assert.Equal(IdentidadeResponsavel, recibo["identity_id"]!.GetValue<string>());
        Assert.Equal(anterior.CompanyId.ToString(), recibo["local_tenant_id"]!.GetValue<string>());
        var replay = await EnviarEventoAsync(f, "troca-1", evento);
        Assert.Equal(200, replay.Status);
        Assert.Equal(JsonSerializer.Serialize(resposta.Corpo), JsonSerializer.Serialize(replay.Corpo));
        await using var empresa = f.NovoContexto(anterior.CompanyId);
        var novo = await empresa.Users.SingleAsync(u => u.Email == "novo@example.test");
        Assert.Equal(UserRole.Admin, novo.Role);
        Assert.Equal(IdentidadeResponsavel, novo.AuthcoreIdentityId);
        Assert.Equal(anterior.PasswordHash, (await empresa.Users.SingleAsync(u => u.Id == anterior.Id)).PasswordHash);
        Assert.Equal(anterior.Role, (await empresa.Users.SingleAsync(u => u.Id == anterior.Id)).Role);
        var assinatura = await empresa.AssinaturasEmpresas.SingleAsync();
        Assert.Equal("suspended", assinatura.Status);
        Assert.Equal(1, assinatura.ResponsavelVersao);
        Assert.Equal(2, await empresa.Users.CountAsync());
        Assert.Equal(1, await empresa.IntegracoesEventos.CountAsync(e => e.Tipo == "tenant.admin_changed"));
        evento["admin_user"]!["email"] = "divergente@example.test";
        Assert.Equal(409, (await EnviarEventoAsync(f, "troca-1", evento)).Status);
        Assert.Equal(409, (await EnviarEventoAsync(f, "troca-2", EventoResponsavel("troca-2"))).Status);
    }

    [Theory]
    [InlineData("outra-empresa")]
    [InlineData("inativo")]
    [InlineData("identidade-divergente")]
    [InlineData("demo")]
    public async Task TrocaResponsavel_RecusaContaIndisponivelSemMutacao(string caso)
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        await PrepararResponsavelAsync(f);
        var assinatura = await f.Db.AssinaturasEmpresas.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        var companyId = assinatura.CompanyId;
        if (caso == "outra-empresa")
        {
            companyId = Guid.NewGuid();
            f.Db.Companies.Add(new Company { Id = companyId, Name = "Outra empresa", Document = "outro" });
            await f.Db.SaveChangesAsync();
        }
        await using (var empresa = f.NovoContexto(companyId))
        {
            empresa.Users.Add(new User { Id = Guid.NewGuid(), CompanyId = companyId, Email = "novo@example.test", Name = "Existente",
                PasswordHash = "hash-preservado", Active = caso != "inativo", AuthcoreIdentityId = caso == "identidade-divergente" ? "outra-identidade" : null,
                ExpiresAt = caso == "demo" ? Agora.AddDays(10) : null });
            await empresa.SaveChangesAsync();
        }
        Assert.Equal(409, (await EnviarEventoAsync(f, "troca-1", EventoResponsavel())).Status);
        await using var alvo = f.NovoContexto(assinatura.CompanyId);
        Assert.Equal(0, (await alvo.AssinaturasEmpresas.SingleAsync()).ResponsavelVersao);
        Assert.False(await alvo.IntegracoesEventos.AnyAsync(e => e.Tipo == "tenant.admin_changed"));
    }

    [Fact]
    public async Task TrocaResponsavel_ValidaAutenticacaoTenantEPayload()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        await PrepararResponsavelAsync(f);
        Assert.Equal(401, (await EnviarEventoAsync(f, "troca-1", EventoResponsavel(), "incorreto")).Status);
        var evento = EventoResponsavel();
        evento["authcore"]!["tenant_id"] = GlobalResponsavel;
        Assert.Equal(409, (await EnviarEventoAsync(f, "troca-1", evento)).Status);
        evento = EventoResponsavel();
        evento["global_tenant_id"] = TenantResponsavel;
        Assert.Equal(404, (await EnviarEventoAsync(f, "troca-1", evento)).Status);
        evento = EventoResponsavel();
        evento["owner_change"]!["version"] = "1";
        Assert.Equal(422, (await EnviarEventoAsync(f, "troca-1", evento)).Status);
        Assert.False(await f.Db.IntegracoesEventos.AnyAsync(e => e.Tipo == "tenant.admin_changed"));
    }
}
