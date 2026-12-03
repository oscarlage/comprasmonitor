using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ComprasMonitor.Web.Infrastructure;

/// <summary>Inscrição do navegador (PushSubscription.toJSON()), gravada em
/// NotificationChannel.Endereco do canal Push.</summary>
public sealed record PushInscricao(string Endpoint, string P256dh, string Auth)
{
    public string ToJson() => JsonSerializer.Serialize(this);

    public static PushInscricao? FromJson(string json)
    {
        try
        {
            var i = JsonSerializer.Deserialize<PushInscricao>(json);
            return i is { Endpoint.Length: > 0, P256dh.Length: > 0, Auth.Length: > 0 } ? i : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Chaves VAPID (base64url): pública = ponto P-256 não comprimido (65 bytes), privada =
/// escalar d (32 bytes). Vêm de configuração (WebPush:PublicKey/PrivateKey/Subject — user-secrets
/// local, web.env em produção); sem elas o push fica desligado, sem quebrar o resto.</summary>
public sealed record WebPushOptions(string PublicKey, string PrivateKey, string Subject)
{
    public static WebPushOptions? From(IConfiguration config)
    {
        var pub = config["WebPush:PublicKey"];
        var priv = config["WebPush:PrivateKey"];
        if (string.IsNullOrWhiteSpace(pub) || string.IsNullOrWhiteSpace(priv))
            return null;
        return new WebPushOptions(pub.Trim(), priv.Trim(), config["WebPush:Subject"] ?? "mailto:contato@comprasmonitor.com.br");
    }

    public static (string PublicKey, string PrivateKey) GerarChaves()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ec.ExportParameters(includePrivateParameters: true);
        return (Base64Url.EncodeToString([0x04, .. p.Q.X!, .. p.Q.Y!]), Base64Url.EncodeToString(p.D!));
    }
}

public enum PushResultado { Enviado, InscricaoExpirada, Falhou }

/// <summary>
/// Envio Web Push sem dependência externa: o pacote NuGet "WebPush" puxa um BouncyCastle antigo
/// com alertas de vulnerabilidade (NU1902/NU1903 quebram o build). Criptografia aes128gcm (RFC
/// 8291) e autenticação VAPID (RFC 8292) com a criptografia nativa do .NET. 404/410 do serviço
/// de push = inscrição morta (app desinstalado, permissão revogada): o chamador desativa o canal.
/// </summary>
public sealed class WebPushSender(HttpClient http, WebPushOptions options)
{
    private const int RecordSize = 4096;

    public async Task<(PushResultado Resultado, string? Erro)> EnviarAsync(PushInscricao inscricao, object payload, bool urgente, CancellationToken ct)
    {
        var corpo = Criptografar(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)),
            Base64Url.DecodeFromChars(inscricao.P256dh), Base64Url.DecodeFromChars(inscricao.Auth));

        using var request = new HttpRequestMessage(HttpMethod.Post, inscricao.Endpoint) { Content = new ByteArrayContent(corpo) };
        request.Content.Headers.ContentType = new("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.Add("TTL", "86400");
        request.Headers.Add("Urgency", urgente ? "high" : "normal");
        request.Headers.TryAddWithoutValidation("Authorization",
            $"vapid t={CriarJwt(new Uri(inscricao.Endpoint))}, k={options.PublicKey}");

        using var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
            return (PushResultado.Enviado, null);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return (PushResultado.InscricaoExpirada, $"HTTP {(int)response.StatusCode}");
        var detalhe = await response.Content.ReadAsStringAsync(ct);
        return (PushResultado.Falhou, $"HTTP {(int)response.StatusCode} {detalhe[..Math.Min(detalhe.Length, 300)]}");
    }

    private string CriarJwt(Uri endpoint)
    {
        var header = Base64Url.EncodeToString("""{"typ":"JWT","alg":"ES256"}"""u8);
        var claims = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = endpoint.GetLeftPart(UriPartial.Authority),
            ["exp"] = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds(),
            ["sub"] = options.Subject,
        }));
        var pub = Base64Url.DecodeFromChars(options.PublicKey);
        using var ec = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = Base64Url.DecodeFromChars(options.PrivateKey),
            Q = new ECPoint { X = pub[1..33], Y = pub[33..65] },
        });
        // SignData do .NET já devolve r||s (IEEE P1363), o formato que o JWS ES256 exige.
        var assinatura = ec.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256);
        return $"{header}.{claims}.{Base64Url.EncodeToString(assinatura)}";
    }

    /// <summary>RFC 8291 §3–4 num único registro: salt(16) | rs(4) | idlen(1) | chave efêmera(65) | AES-GCM(payload | 0x02).</summary>
    public static byte[] Criptografar(byte[] payload, byte[] uaPublic, byte[] authSecret, byte[]? salt = null)
    {
        salt ??= RandomNumberGenerator.GetBytes(16);
        using var efemera = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var ep = efemera.ExportParameters(false);
        byte[] asPublic = [0x04, .. ep.Q.X!, .. ep.Q.Y!];

        using var ua = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = uaPublic[1..33], Y = uaPublic[33..65] },
        });
        var segredo = efemera.DeriveRawSecretAgreement(ua.PublicKey);

        var (cek, nonce) = DerivarChaves(segredo, authSecret, salt, uaPublic, asPublic);

        byte[] plaintext = [.. payload, 0x02];
        var cifrado = new byte[plaintext.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(cek, 16))
            aes.Encrypt(nonce, plaintext, cifrado, tag);

        var rs = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(rs, RecordSize);
        return [.. salt, .. rs, (byte)asPublic.Length, .. asPublic, .. cifrado, .. tag];
    }

    public static (byte[] Cek, byte[] Nonce) DerivarChaves(byte[] segredo, byte[] authSecret, byte[] salt, byte[] uaPublic, byte[] asPublic)
    {
        byte[] keyInfo = [.. "WebPush: info\0"u8, .. uaPublic, .. asPublic];
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, segredo, 32, authSecret, keyInfo);
        var cek = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());
        return (cek, nonce);
    }
}
