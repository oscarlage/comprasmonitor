using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace ComprasMonitor.Collector.Integracao3ip;

/// <summary>
/// Protocolo <c>3ip-integracao/1</c> (D:\Projetos\3ip-integracao\PROTOCOLO.md), lado do produto.
/// O BillingCore configura o Compras Monitor com um pacote assinado em Ed25519 (só a chave pública
/// fica aqui, em BILLINGCORE_CHAVE_PUBLICA) e manda eventos de provisionamento assinados com HMAC.
/// Mesmo contrato do kit TypeScript do Ouvivet (packages/integracao). Nada daqui registra segredo
/// ou corpo de requisição em log.
/// </summary>
public static class Protocolo3ip
{
    public const string Versao = "3ip-integracao/1";
    public const string Sistema = "comprasmonitor";
    public const int JanelaSegundos = 300;
    public static readonly string[] Secoes = ["billingcore", "authcore", "supportcore"];

    public enum FalhaPacote { Nenhuma, Cabecalhos, Protocolo, Janela, Assinatura }

    /// <summary>
    /// Chave pública Ed25519 em base64 (32 bytes crus, como o libsodium do BillingCore exporta). Valor
    /// inválido devolve null — integração indisponível (503), nunca derruba a aplicação: no primeiro deploy
    /// a chave colada sem o "=" final impediu o container de subir. Tolera o que a cópia manual costuma
    /// trazer: espaços, aspas, o prefixo "BILLINGCORE_CHAVE_PUBLICA=" e o padding ausente.
    /// </summary>
    public static Ed25519PublicKeyParameters? ChavePublica(string? base64)
    {
        var v = (base64 ?? "").Trim().Trim('"', '\'');
        if (v.StartsWith("BILLINGCORE_CHAVE_PUBLICA=", StringComparison.Ordinal)) v = v["BILLINGCORE_CHAVE_PUBLICA=".Length..].Trim();
        if (v.Length == 0) return null;
        v = v.TrimEnd('=');
        v += new string('=', (4 - v.Length % 4) % 4);
        var bruta = new byte[48];
        return Convert.TryFromBase64String(v, bruta, out var n) && n == 32 ? new Ed25519PublicKeyParameters(bruta, 0) : null;
    }

    /// <summary>Confere cabeçalhos, janela e a assinatura de "{ts}\n{nonce}\n{sha256_hex(corpo)}".
    /// O nonce repetido é conferido por quem chama (banco).</summary>
    public static FalhaPacote VerificarPacote(string? protocolo, string? timestamp, string? nonce, string? assinatura,
        byte[] corpo, Ed25519PublicKeyParameters chave, DateTimeOffset agora)
    {
        if (string.IsNullOrEmpty(timestamp) || string.IsNullOrEmpty(nonce) || string.IsNullOrEmpty(assinatura)) return FalhaPacote.Cabecalhos;
        if (protocolo != Versao) return FalhaPacote.Protocolo;
        if (!long.TryParse(timestamp, out var ts) || timestamp.Length is < 9 or > 11 || nonce.Length is < 32 or > 200) return FalhaPacote.Cabecalhos;
        if (Math.Abs(agora.ToUnixTimeSeconds() - ts) > JanelaSegundos) return FalhaPacote.Janela;

        byte[] sig;
        try { sig = Convert.FromBase64String(assinatura); }
        catch (FormatException) { return FalhaPacote.Assinatura; }
        if (sig.Length != 64) return FalhaPacote.Assinatura;

        var mensagem = Encoding.UTF8.GetBytes($"{timestamp}\n{nonce}\n{Convert.ToHexStringLower(SHA256.HashData(corpo))}");
        var verificador = new Ed25519Signer();
        verificador.Init(false, chave);
        verificador.BlockUpdate(mensagem, 0, mensagem.Length);
        return verificador.VerifySignature(sig) ? FalhaPacote.Nenhuma : FalhaPacote.Assinatura;
    }

    /// <summary><c>X-Signature: sha256=HMAC(segredo, "{ts}\n{nonce}\n{event_id}\n{corpo}")</c> —
    /// ProvisioningDispatcherService do BillingCore.</summary>
    public static bool VerificarHmacEvento(string? timestamp, string? nonce, string? eventId, string? assinatura,
        byte[] corpo, string segredo, DateTimeOffset agora)
    {
        if (string.IsNullOrEmpty(timestamp) || string.IsNullOrEmpty(nonce) || string.IsNullOrEmpty(eventId)
            || assinatura is null || !assinatura.StartsWith("sha256=", StringComparison.Ordinal)) return false;
        if (!long.TryParse(timestamp, out var ts) || Math.Abs(agora.ToUnixTimeSeconds() - ts) > JanelaSegundos) return false;

        var prefixo = Encoding.UTF8.GetBytes($"{timestamp}\n{nonce}\n{eventId}\n");
        var esperado = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(segredo), (byte[])[.. prefixo, .. corpo]));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(esperado), Encoding.ASCII.GetBytes(assinatura["sha256=".Length..]));
    }

    /// <summary>Bearer em tempo constante.</summary>
    public static bool TokenIgual(string? recebido, string esperado) =>
        recebido is not null && CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(recebido)), SHA256.HashData(Encoding.UTF8.GetBytes(esperado)));

    /// <summary>
    /// <c>features</c> chega como lista de códigos, lista de {code, enabled} ou objeto
    /// {codigo: valor}; vira a lista de códigos ligados.
    /// </summary>
    public static string[] CodigosAtivos(JsonNode? features) => features switch
    {
        JsonArray lista => lista.Select(f => f switch
            {
                JsonValue v when v.TryGetValue<string>(out var s) => s,
                JsonObject o when o["enabled"]?.GetValue<bool>() != false => o["code"]?.GetValue<string>(),
                _ => null
            }).OfType<string>().Distinct().Order().ToArray(),
        JsonObject mapa => mapa.Where(kv => kv.Value switch
            {
                JsonValue v when v.TryGetValue<bool>(out var b) => b,
                JsonValue v when v.TryGetValue<double>(out var n) => n > 0,
                JsonObject o => o["enabled"]?.GetValue<bool>() != false,
                _ => false
            }).Select(kv => kv.Key).Order().ToArray(),
        _ => []
    };

    /// <summary>Conta só leitura: assinatura suspensa, cancelada ou expirada (em atraso na carência continua normal).</summary>
    public static bool BloqueiaEscrita(string? status) => status is "suspended" or "cancelled" or "expired";

    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
}

public sealed record ConfigBillingcore(
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("token_api")] string TokenApi,
    [property: JsonPropertyName("token_webhook")] string TokenWebhook,
    [property: JsonPropertyName("hmac_segredo")] string HmacSegredo,
    [property: JsonPropertyName("token_servico")] string TokenServico);

public sealed record ConfigAuthcore(
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("issuer")] string Issuer,
    [property: JsonPropertyName("client_id")] string ClientId,
    [property: JsonPropertyName("client_secret")] string ClientSecret);

public sealed record ConfigSupportcore(
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("api_key")] string ApiKey);

/// <summary>Outro produto do mesmo cliente (BillingCore: <c>produtos_vinculados</c>).</summary>
public sealed record ProdutoVinculado(
    [property: JsonPropertyName("sistema")] string Sistema,
    [property: JsonPropertyName("local_tenant_id")] string LocalTenantId,
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("origem")] string? Origem);
