using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using ComprasMonitor.Collector.Alerting;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComprasMonitor.UnitTests;

public class WebPushTests
{
    /// <summary>Faz o papel do navegador: decifra com a chave privada do aparelho (RFC 8291 §3.4).</summary>
    private static byte[] Decifrar(byte[] corpo, ECDiffieHellman ua, byte[] uaPublic, byte[] authSecret)
    {
        var salt = corpo[..16];
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32BigEndian(corpo.AsSpan(16, 4)));
        int idLen = corpo[20];
        var asPublic = corpo[21..(21 + idLen)];
        var cifrado = corpo[(21 + idLen)..];

        using var asKey = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..65] },
        });
        var segredo = ua.DeriveRawSecretAgreement(asKey.PublicKey);
        var (cek, nonce) = WebPushSender.DerivarChaves(segredo, authSecret, salt, uaPublic, asPublic);

        var plain = new byte[cifrado.Length - 16];
        using var aes = new AesGcm(cek, 16);
        aes.Decrypt(nonce, cifrado[..^16], cifrado[^16..], plain);
        Assert.Equal(0x02, plain[^1]);
        return plain[..^1];
    }

    private static (ECDiffieHellman Ua, PushInscricao Inscricao, byte[] UaPublic, byte[] Auth) NovoAparelho(string endpoint = "https://fcm.googleapis.com/fcm/send/abc")
    {
        var ua = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var p = ua.ExportParameters(false);
        byte[] uaPublic = [0x04, .. p.Q.X!, .. p.Q.Y!];
        var auth = RandomNumberGenerator.GetBytes(16);
        return (ua, new PushInscricao(endpoint, Base64Url.EncodeToString(uaPublic), Base64Url.EncodeToString(auth)), uaPublic, auth);
    }

    private static WebPushOptions Opcoes()
    {
        var (pub, priv) = WebPushOptions.GerarChaves();
        return new WebPushOptions(pub, priv, "mailto:teste@teste.com");
    }

    [Fact]
    public void Criptografar_AparelhoConsegueDecifrar()
    {
        var (ua, _, uaPublic, auth) = NovoAparelho();
        using (ua)
        {
            var corpo = WebPushSender.Criptografar("""{"titulo":"Licitação"}"""u8.ToArray(), uaPublic, auth);
            Assert.Equal("""{"titulo":"Licitação"}""", Encoding.UTF8.GetString(Decifrar(corpo, ua, uaPublic, auth)));
        }
    }

    [Fact]
    public async Task Enviar_MandaCabecalhosVapidComJwtValido()
    {
        var opcoes = Opcoes();
        var (ua, inscricao, uaPublic, auth) = NovoAparelho();
        using var _ = ua;
        byte[]? corpo = null;
        var stub = new StubHttpHandler(r =>
        {
            corpo = r.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.Created);
        });

        var (resultado, _) = await new WebPushSender(new HttpClient(stub), opcoes).EnviarAsync(inscricao, new { titulo = "x" }, urgente: true, default);

        Assert.Equal(PushResultado.Enviado, resultado);
        var req = Assert.Single(stub.Requests);
        Assert.Equal("aes128gcm", Assert.Single(req.Content!.Headers.ContentEncoding));
        Assert.Equal("high", req.Headers.GetValues("Urgency").Single());

        var authHeader = req.Headers.GetValues("Authorization").Single();
        Assert.StartsWith("vapid t=", authHeader);
        Assert.EndsWith($", k={opcoes.PublicKey}", authHeader);
        var jwt = authHeader["vapid t=".Length..authHeader.IndexOf(',')].Split('.');
        var claims = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(jwt[1]));
        Assert.Contains("\"aud\":\"https://fcm.googleapis.com\"", claims);

        var pub = Base64Url.DecodeFromChars(opcoes.PublicKey);
        using var verificador = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = pub[1..33], Y = pub[33..65] },
        });
        Assert.True(verificador.VerifyData(Encoding.ASCII.GetBytes($"{jwt[0]}.{jwt[1]}"), Base64Url.DecodeFromChars(jwt[2]), HashAlgorithmName.SHA256));

        Assert.Contains("\"titulo\":\"x\"", Encoding.UTF8.GetString(Decifrar(corpo!, ua, uaPublic, auth)));
    }

    private static async Task<(Guid UserId, Guid ProcessId, NotificationChannel Canal)> SeedPushAsync(TestDbContextFactory f, string[] canaisDaRegra)
    {
        var userId = Guid.NewGuid();
        var processId = Guid.NewGuid();
        f.Db.Companies.Add(new Company { Id = f.CompanyId, Name = "SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A.", Document = "04287754000125" });
        f.Db.Users.Add(new User { Id = userId, CompanyId = f.CompanyId, Name = "Vendedor", Email = "v@teste.com", PasswordHash = "x" });
        f.Db.Processes.Add(new Process { Id = processId, CompanyId = f.CompanyId, ComprasGovId = "92791905000192026" });
        f.Db.ProcessAssignments.Add(new ProcessAssignment { Id = Guid.NewGuid(), ProcessId = processId, UserId = userId, Papel = AssignmentRole.Vendedor });
        var (ua, inscricao, _, _) = NovoAparelho();
        ua.Dispose();
        var canal = new NotificationChannel
        {
            Id = Guid.NewGuid(), UserId = userId, Tipo = NotificationChannelType.Push,
            Endereco = inscricao.ToJson(), Verificado = true, Ativo = true,
        };
        f.Db.NotificationChannels.Add(canal);
        f.Db.AlertRules.Add(new AlertRule
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId, Evento = "mencao_empresa", Severidade = AlertSeverity.Critico,
            NotificarVendedor = true, NotificarGerente = true, Canais = canaisDaRegra, IgnoraSilencio = true, Ativo = true,
        });
        await f.Db.SaveChangesAsync();
        return (userId, processId, canal);
    }

    private static async Task MencionarAsync(TestDbContextFactory f, Guid processId)
    {
        var mensagem = new Message
        {
            Id = Guid.NewGuid(), ProcessId = processId, ChaveMensagemOrigem = Guid.NewGuid(),
            Texto = "Solicitamos manifestação da empresa SEGER COMERCIAL IMPORTADORA E EXPORTADORA S.A.",
            DataHoraPortal = DateTime.UtcNow, CollectedAt = DateTimeOffset.UtcNow,
        };
        f.Db.Messages.Add(mensagem);
        await f.Db.SaveChangesAsync();
        await AlertEngine.EvaluateNovasMensagensAsync(f.Db, f.CompanyId, processId, [mensagem]);
    }

    [Fact]
    public async Task RegraComEmail_TambemEntregaNoCelular()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (userId, processId, _) = await SeedPushAsync(f, ["email"]);

        await MencionarAsync(f, processId);

        var entrega = await f.Db.AlertDeliveries.SingleAsync();
        Assert.Equal(NotificationChannelType.Push, entrega.TipoCanal);
        Assert.Equal(userId, entrega.UserId);
        Assert.Equal("aparelho", entrega.EnderecoMascarado);
    }

    [Fact]
    public async Task RegraSemEmail_NaoEntregaNoCelular()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (_, processId, _) = await SeedPushAsync(f, ["sistema", "telegram"]);

        await MencionarAsync(f, processId);

        Assert.Single(await f.Db.Alerts.ToListAsync());
        Assert.Empty(await f.Db.AlertDeliveries.ToListAsync());
    }

    [Fact]
    public async Task EntregarPendentes_EnviaEMarcaEnviado()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (_, processId, _) = await SeedPushAsync(f, ["email"]);
        await MencionarAsync(f, processId);
        var stub = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Created));

        var enviados = await PushEntregaBackgroundService.EntregarPendentesAsync(
            f.Db, new WebPushSender(new HttpClient(stub), Opcoes()), DateTimeOffset.UtcNow, NullLogger.Instance, default);

        Assert.Equal(1, enviados);
        var entrega = await f.Db.AlertDeliveries.SingleAsync();
        Assert.Equal(AlertDeliveryStatus.Enviado, entrega.Status);
        Assert.Equal(1, entrega.Tentativas);
    }

    [Fact]
    public async Task EntregarPendentes_InscricaoExpirada_DesativaCanal()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (_, processId, canal) = await SeedPushAsync(f, ["email"]);
        await MencionarAsync(f, processId);
        var stub = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Gone));

        await PushEntregaBackgroundService.EntregarPendentesAsync(
            f.Db, new WebPushSender(new HttpClient(stub), Opcoes()), DateTimeOffset.UtcNow, NullLogger.Instance, default);

        var entrega = await f.Db.AlertDeliveries.SingleAsync();
        Assert.Equal(AlertDeliveryStatus.Falhou, entrega.Status);
        Assert.False((await f.Db.NotificationChannels.SingleAsync(c => c.Id == canal.Id)).Ativo);
    }

    [Fact]
    public async Task Inscrever_MesmoAparelhoDuasVezes_AtualizaSemDuplicar()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (userId, _, canal) = await SeedPushAsync(f, ["email"]);
        canal.Ativo = false;
        await f.Db.SaveChangesAsync();
        var endpoint = PushInscricao.FromJson(canal.Endereco)!.Endpoint;

        await PushEndpoint.HandleInscreverAsync(f.Db, userId, new(endpoint, "novaChave", "novoAuth"), default);

        var canais = await f.Db.NotificationChannels.Where(c => c.Tipo == NotificationChannelType.Push).ToListAsync();
        var unico = Assert.Single(canais);
        Assert.True(unico.Ativo);
        Assert.Equal("novaChave", PushInscricao.FromJson(unico.Endereco)!.P256dh);
    }

    [Fact]
    public async Task Inscrever_EndpointSemHttps_Recusa()
    {
        using var f = new TestDbContextFactory(Guid.NewGuid());
        var (userId, _, _) = await SeedPushAsync(f, ["email"]);

        var resultado = await PushEndpoint.HandleInscreverAsync(f.Db, userId, new("http://exemplo.com/x", "k", "a"), default);

        Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.BadRequest>(resultado);
    }
}
