using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector.Integracao3ip;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure.Integracao3ip;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace ComprasMonitor.UnitTests;

/// <summary>
/// Protocolo 3ip-integracao/1 do lado do Compras Monitor: pacote Ed25519 do BillingCore,
/// eventos de provisionamento com HMAC (mesmo formato do ProvisioningDispatcherService) e
/// entitlements. Chaves geradas no teste; nada de rede.
/// </summary>
public partial class Integracao3ipTests
{
    private static readonly DateTimeOffset Agora = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
    private readonly Ed25519PrivateKeyParameters _privada;
    private readonly Ed25519PublicKeyParameters _publica;
    private readonly IDataProtectionProvider _dp = new EphemeralDataProtectionProvider();

    private const string TokenServico = "token-servico-0123456789abcdef";
    private const string Hmac = "segredo-hmac-0123456789abcdef";
    private const string TokenWebhook = "token-webhook-0123456789abcdef";

    public Integracao3ipTests()
    {
        var gerador = new Ed25519KeyPairGenerator();
        gerador.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var par = gerador.GenerateKeyPair();
        _privada = (Ed25519PrivateKeyParameters)par.Private;
        _publica = (Ed25519PublicKeyParameters)par.Public;
    }

    [Fact] // produção: chave colada sem o "=" final derrubava a aplicação na subida
    public void ChavePublica_ToleraCopiaManual_EInvalidaNaoLanca()
    {
        var b64 = Convert.ToBase64String(_publica.GetEncoded());
        foreach (var colada in new[] { b64, b64.TrimEnd('='), $" {b64}\r", $"\"{b64}\"", $"BILLINGCORE_CHAVE_PUBLICA={b64}" })
            Assert.Equal(_publica.GetEncoded(), Protocolo3ip.ChavePublica(colada)!.GetEncoded());
        Assert.Null(Protocolo3ip.ChavePublica("não é base64!"));
        Assert.Null(Protocolo3ip.ChavePublica(Convert.ToBase64String(new byte[16])));
        Assert.Null(Protocolo3ip.ChavePublica(""));
    }

    private Integracao3ipService Servico(TestDbContextFactory f, bool comChave = true) => new(f.Db, _dp, comChave ? _publica : null,
        companyId => f.NovoContexto(companyId));

    private (string Ts, string Nonce, string Assinatura) Assinar(byte[] corpo, DateTimeOffset? quando = null)
    {
        var ts = (quando ?? Agora).ToUnixTimeSeconds().ToString();
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        var msg = Encoding.UTF8.GetBytes($"{ts}\n{nonce}\n{Convert.ToHexStringLower(SHA256.HashData(corpo))}");
        var s = new Ed25519Signer();
        s.Init(true, _privada);
        s.BlockUpdate(msg, 0, msg.Length);
        return (ts, nonce, Convert.ToBase64String(s.GenerateSignature()));
    }

    private static byte[] Json(object o) => JsonSerializer.SerializeToUtf8Bytes(o);

    private static readonly object PacoteCompleto = new
    {
        operacao = "configurar", sistema = "comprasmonitor", emitido_em = "2026-10-31T12:00:00Z",
        billingcore = new { url = "https://billingcore.test", token_api = "token-api-0123456789abcdef", token_webhook = TokenWebhook, hmac_segredo = Hmac, token_servico = TokenServico },
        supportcore = new { url = "https://suporte.test/api/v1", api_key = "chave-suporte-0123456789abcdef" },
    };

    private async Task ConfigurarAsync(TestDbContextFactory f)
    {
        var corpo = Json(PacoteCompleto);
        var (ts, nonce, sig) = Assinar(corpo);
        var r = await Servico(f).ConfigurarAsync(Protocolo3ip.Versao, ts, nonce, sig, corpo, Agora, default);
        Assert.Equal(200, r.Status);
    }

    [Fact]
    public async Task Pacote_Valido_GravaProtegido_ERejeitaReplayEAssinaturaErrada()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        var corpo = Json(PacoteCompleto);
        var (ts, nonce, sig) = Assinar(corpo);

        var r = await Servico(f).ConfigurarAsync(Protocolo3ip.Versao, ts, nonce, sig, corpo, Agora, default);
        Assert.Equal(200, r.Status);
        var cfg = await Servico(f).LerAsync<ConfigBillingcore>("billingcore", default);
        Assert.Equal(Hmac, cfg!.HmacSegredo);
        Assert.DoesNotContain(Hmac, (await f.Db.IntegracoesConfig.SingleAsync(c => c.Codigo == "billingcore")).ConfigProtegida);
        Assert.NotNull(await Servico(f).LerAsync<ConfigSupportcore>("supportcore", default));

        Assert.Equal(401, (await Servico(f).ConfigurarAsync(Protocolo3ip.Versao, ts, nonce, sig, corpo, Agora, default)).Status);

        var (ts2, nonce2, _) = Assinar(corpo);
        var adulterado = Json(new { operacao = "configurar", sistema = "comprasmonitor" });
        Assert.Equal(401, (await Servico(f).ConfigurarAsync(Protocolo3ip.Versao, ts2, nonce2, sig, adulterado, Agora, default)).Status);

        var (ts3, nonce3, sig3) = Assinar(corpo, Agora.AddMinutes(-10));
        Assert.Equal(401, (await Servico(f).ConfigurarAsync(Protocolo3ip.Versao, ts3, nonce3, sig3, corpo, Agora, default)).Status);

        Assert.Equal(503, (await Servico(f, comChave: false).ConfigurarAsync(Protocolo3ip.Versao, ts, nonce, sig, corpo, Agora, default)).Status);
    }

    [Fact]
    public async Task Pacote_DeOutroSistema_422()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        var corpo = Json(new { operacao = "configurar", sistema = "ouvivet", emitido_em = "2026-10-31T12:00:00Z" });
        var (ts, nonce, sig) = Assinar(corpo);
        Assert.Equal(422, (await Servico(f).ConfigurarAsync(Protocolo3ip.Versao, ts, nonce, sig, corpo, Agora, default)).Status);
    }

    private static (string Ts, string Nonce, string Sig) AssinarEvento(string eventId, byte[] corpo)
    {
        var ts = Agora.ToUnixTimeSeconds().ToString();
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Hmac), Encoding.UTF8.GetBytes($"{ts}\n{nonce}\n{eventId}\n").Concat(corpo).ToArray());
        return (ts, nonce, "sha256=" + Convert.ToHexStringLower(mac));
    }

    private static object Provisao(string eventId, string tipo = "tenant.provision_requested", string status = "active", string cnpj = "12.345.678/0001-95") => new
    {
        event_type = tipo, event_id = eventId, global_tenant_id = "01GLOBAL", product_code = "comprasmonitor",
        authcore = new { tenant_id = "auth-9" },
        customer = new { name = "Seger Comércio", document_number = cnpj, email = "contato@seger.test" },
        plan = new { code = "cm-addon" },
        subscription = new { id = 5, status },
        features = new[] { new { code = "extracao_orgaos", enabled = true }, new { code = "monitoramento", enabled = true } },
        admin_user = new { name = "Ana Admin", email = "ana@seger.test" },
        produtos_vinculados = new[] { new { sistema = "licitacore", local_tenant_id = "12", url = "https://licitacore.test", origem = "assinatura" } },
        contratado_como_addon_de = new { sistema = "licitacore", local_tenant_id = "12" },
    };

    private async Task<Integracao3ipService.Resposta> EnviarEventoAsync(TestDbContextFactory f, string eventId, object evento, string bearer = TokenServico)
    {
        var corpo = Json(evento);
        var (ts, nonce, sig) = AssinarEvento(eventId, corpo);
        return await Servico(f).AplicarEventoAsync(bearer, eventId, ts, nonce, sig, corpo, Agora, default);
    }

    [Fact]
    public async Task Provisionamento_CriaEmpresaEAdmin_Idempotente_EPlanChangedAtualiza()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        await ConfigurarAsync(f);

        Assert.Equal(401, (await EnviarEventoAsync(f, "ev-1", Provisao("ev-1"), bearer: "errado")).Status);

        var r = await EnviarEventoAsync(f, "ev-1", Provisao("ev-1"));
        Assert.Equal(200, r.Status);
        var localId = JsonSerializer.SerializeToNode(r.Corpo)!["local_tenant_id"]!.GetValue<string>();

        var r2 = await EnviarEventoAsync(f, "ev-1", Provisao("ev-1"));
        Assert.Equal(localId, JsonSerializer.SerializeToNode(r2.Corpo)!["local_tenant_id"]!.GetValue<string>());

        f.Db.ChangeTracker.Clear();
        var empresa = await f.Db.Companies.SingleAsync();
        Assert.Equal(localId, empresa.Id.ToString());
        Assert.Equal("12345678000195", empresa.Document);
        var admin = await f.Db.Users.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(UserRole.Admin, admin.Role);
        Assert.Equal("ana@seger.test", admin.Email);
        Assert.NotEmpty(await f.Db.AlertRules.IgnoreQueryFilters().ToListAsync());

        var a = await f.Db.AssinaturasEmpresas.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("active", a.Status);
        Assert.Equal(["extracao_orgaos", "monitoramento"], a.Recursos);
        Assert.Equal("licitacore", a.ContratadoComoAddonDe);
        Assert.Equal("12", JsonNode.Parse(a.ProdutosVinculadosJson)![0]!["local_tenant_id"]!.GetValue<string>());

        Assert.Equal(200, (await EnviarEventoAsync(f, "ev-2", Provisao("ev-2", "plan.changed", "suspended"))).Status);
        f.Db.ChangeTracker.Clear();
        Assert.Equal("suspended", (await f.Db.AssinaturasEmpresas.IgnoreQueryFilters().SingleAsync()).Status);
        Assert.Equal(1, await f.Db.Companies.CountAsync());
    }

    [Fact]
    public async Task Provisionamento_AdotaEmpresaExistenteDoMesmoCnpj()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        await ConfigurarAsync(f);
        var existente = new Company { Id = Guid.NewGuid(), Name = "Seger (antiga)", Document = "12345678000195" };
        f.Db.Companies.Add(existente);
        await f.Db.SaveChangesAsync();

        var r = await EnviarEventoAsync(f, "ev-1", Provisao("ev-1"));

        Assert.Equal(200, r.Status);
        Assert.Equal(existente.Id.ToString(), JsonSerializer.SerializeToNode(r.Corpo)!["local_tenant_id"]!.GetValue<string>());
        f.Db.ChangeTracker.Clear();
        Assert.Equal("Seger (antiga)", (await f.Db.Companies.SingleAsync()).Name);
    }

    [Fact]
    public async Task Entitlement_AtualizaStatusEPrazos()
    {
        using var f = new TestDbContextFactory(Guid.Empty);
        await ConfigurarAsync(f);
        await EnviarEventoAsync(f, "ev-1", Provisao("ev-1"));

        var corpo = Json(new { tenant_id = "01GLOBAL", plan_code = "cm-addon", status = "overdue", paid_until = "2026-10-30", grace_until = "2026-11-10",
            features = new Dictionary<string, object> { ["monitoramento"] = new { included = true, limit = (int?)null } } });
        Assert.Equal(401, (await Servico(f).AplicarEntitlementAsync("errado", corpo, Agora, default)).Status);
        Assert.Equal(200, (await Servico(f).AplicarEntitlementAsync(TokenWebhook, corpo, Agora, default)).Status);

        f.Db.ChangeTracker.Clear();
        var a = await f.Db.AssinaturasEmpresas.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("overdue", a.Status);
        Assert.Equal(new DateOnly(2026, 11, 10), a.CarenciaAte);
        Assert.Equal(["monitoramento"], a.Recursos);
    }

    [Fact]
    public void CodigosAtivos_FormatosDoBillingCore()
    {
        Assert.Equal(["a", "b"], Protocolo3ip.CodigosAtivos(JsonNode.Parse("""["b","a"]""")));
        Assert.Equal(["a"], Protocolo3ip.CodigosAtivos(JsonNode.Parse("""[{"code":"a","enabled":true},{"code":"b","enabled":false}]""")));
        Assert.Equal(["a", "c"], Protocolo3ip.CodigosAtivos(JsonNode.Parse("""{"a":{"included":true,"limit":null},"b":false,"c":3}""")));
    }
}
