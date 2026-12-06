using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

public sealed record ItemCertame(string? Numero, string Descricao, decimal? Quantidade, string? Unidade, decimal? ValorEstimado);

/// <summary>Tudo o que vai no POST de criação, já resolvido (sem acesso a banco).</summary>
public sealed record DadosCertame(
    Guid CompanyId, Guid ProcessId, Guid? OpportunityId, string Motivo,
    string Portal, string? Conector, string ExternalId, string? Url,
    string LocalTenantId,
    string ResponsavelOrigem, string? ResponsavelEmail, string? ResponsavelIdentidade, string? ResponsavelNome,
    string OrgaoCnpj, string OrgaoNome, string? OrgaoUf, string? OrgaoMunicipio, string? OrgaoCnpjFonte,
    string Titulo, string? Objeto, string? NumeroEdital, string? NumeroProcesso, string? Modalidade, decimal? ValorEstimado,
    IReadOnlyDictionary<string, DateTimeOffset?> Datas, IReadOnlyList<ItemCertame> Itens,
    IReadOnlyList<string> Capacidades, DateTimeOffset UltimoAcompanhamentoEm);

/// <summary>
/// Payload v1 de POST /api/v1/integrations/comprasmonitor/certames do LicitaCore (contrato em
/// docs/integracao/licitacore-certames.md): snake_case, datas em UTC <c>yyyy-MM-ddTHH:mm:ssZ</c>, decimais como
/// string com ponto (nunca float). Os limites seguem a validação do LicitaCore: o que passa deles é cortado aqui
/// para o certame não voltar com 422 por causa de um texto longo.
/// </summary>
public static partial class PayloadCertame
{
    public const int MaxItens = 500;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static string Montar(DadosCertame d, bool simulacao)
    {
        var datas = new Dictionary<string, string?>();
        foreach (var campo in DatasCertame.Campos)
            datas[campo] = d.Datas.TryGetValue(campo, out var valor) ? DatasCertame.Iso(valor) : null;

        var itens = d.Itens
            .Where(i => !string.IsNullOrWhiteSpace(i.Descricao))
            .Take(MaxItens)
            .Select(i => new
            {
                Numero = Cortar(i.Numero, 30),
                Descricao = Cortar(i.Descricao, 2000)!,
                Quantidade = Quantidade(i.Quantidade),
                Unidade = Cortar(i.Unidade, 30),
                ValorEstimado = Dinheiro(i.ValorEstimado),
            })
            .ToList();

        var payload = new
        {
            Versao = 1,
            Simulacao = simulacao,
            Origem = new
            {
                Sistema = "comprasmonitor",
                EmpresaId = d.CompanyId,
                ProcessoId = d.ProcessId,
                OportunidadeId = d.OpportunityId,
                d.Motivo,
                Portal = Cortar(d.Portal, 60),
                Conector = Cortar(d.Conector, 100),
                ExternalId = Cortar(d.ExternalId, 200),
                Url = UrlHttp(d.Url, 1000),
            },
            Destino = new { Sistema = "licitacore", TenantId = d.LocalTenantId },
            Responsavel = new
            {
                Origem = d.ResponsavelOrigem,
                Email = EmailValido(d.ResponsavelEmail),
                AuthcoreIdentityId = d.ResponsavelIdentidade,
                Nome = Cortar(d.ResponsavelNome, 255),
            },
            Orgao = new
            {
                Cnpj = d.OrgaoCnpj,
                Nome = Cortar(d.OrgaoNome, 500),
                Uf = d.OrgaoUf is { Length: 2 } ? d.OrgaoUf.ToUpperInvariant() : null,
                Municipio = Cortar(d.OrgaoMunicipio, 120),
                CnpjFonte = d.OrgaoCnpjFonte,
            },
            Certame = new
            {
                Titulo = Cortar(d.Titulo, 255),
                Objeto = Cortar(d.Objeto, 10000),
                NumeroEdital = Cortar(d.NumeroEdital, 120),
                NumeroProcesso = Cortar(d.NumeroProcesso, 150),
                Modalidade = Cortar(d.Modalidade, 120),
                ValorEstimado = Dinheiro(d.ValorEstimado),
                Datas = datas,
                Itens = itens,
            },
            Acompanhamento = new
            {
                d.Capacidades,
                UltimoAcompanhamentoEm = DatasCertame.Iso(d.UltimoAcompanhamentoEm),
            },
        };
        return JsonSerializer.Serialize(payload, Json);
    }

    /// <summary>Chave de idempotência da criação: sha256("certame:" + ProcessId:N + ":" + sha256(corpo)).</summary>
    public static string ChaveIdempotencia(Guid processId, string payload) =>
        Sha256Hex($"certame:{processId:N}:{Sha256Hex(payload)}");

    public static string Sha256Hex(string texto) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(texto)));

    /// <summary>"0.00" (até 16 dígitos inteiros), como o LicitaCore exige; negativo ou grande demais vira nulo.</summary>
    public static string? Dinheiro(decimal? valor) =>
        valor is { } v && v >= 0 && v < 1_0000_0000_0000_0000m ? v.ToString("0.00", CultureInfo.InvariantCulture) : null;

    public static string? Quantidade(decimal? valor) =>
        valor is { } v && v >= 0 && v < 1_0000_0000_0000_0000m ? v.ToString("0.####", CultureInfo.InvariantCulture) : null;

    public static string? Cortar(string? texto, int max)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return null;
        texto = texto.Trim();
        return texto.Length <= max ? texto : texto[..max];
    }

    /// <summary>URL absoluta http(s) dentro do limite; qualquer outra coisa vira nulo (o LicitaCore só aceita http/https).</summary>
    public static string? UrlHttp(string? url, int max)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return null;
        // AbsoluteUri sai escapado (espaço, acento); o limite vale para o texto já escapado e só passa o que o
        // Str::isUrl do Laravel aceita (o LicitaCore recusa o corpo inteiro por uma URL inválida).
        var escapada = uri.AbsoluteUri;
        return escapada.Length <= max && CaracteresDeUrl().IsMatch(escapada) ? escapada : null;
    }

    /// <summary>Identidade AuthCore no formato ULID; qualquer outra coisa não vai no payload (o LicitaCore recusaria o corpo).</summary>
    public static bool IdentidadeAuthCoreValida(string? id) => id is not null && Ulid().IsMatch(id);

    [GeneratedRegex("^[0-9A-HJKMNP-TV-Z]{26}$")]
    private static partial Regex Ulid();

    [GeneratedRegex(@"^[A-Za-z0-9$\-_.+!*'(),{}|\\^~\[\]`<>#%"";/?:@&=]+$")]
    private static partial Regex CaracteresDeUrl();

    /// <summary>Só o endereço puro: "Nome &lt;email&gt;" é recusado (o LicitaCore valida como e-mail simples).</summary>
    private static string? EmailValido(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Trim().Length <= 255 && MailAddress.TryCreate(email.Trim(), out var m)
        && string.Equals(m.Address, email.Trim(), StringComparison.Ordinal) ? m.Address : null;

    /// <summary>Datas enviadas por campo (ISO UTC), para o detector comparar depois.</summary>
    public static string DatasEnviadasJson(IReadOnlyDictionary<string, DateTimeOffset?> datas)
    {
        var obj = new JsonObject();
        foreach (var campo in DatasCertame.Campos)
            obj[campo] = datas.TryGetValue(campo, out var valor) ? DatasCertame.Iso(valor) : null;
        return obj.ToJsonString();
    }
}
