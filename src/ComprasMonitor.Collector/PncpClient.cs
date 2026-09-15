using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ComprasMonitor.Collector;

public sealed class PncpSearch : IValidatableObject
{
    [Required, RegularExpression(@"\d{4}-\d{2}-\d{2}")]
    public string DataInicial { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    [Required, RegularExpression(@"\d{4}-\d{2}-\d{2}")]
    public string DataFinal { get; set; } = DateTime.Today.AddDays(30).ToString("yyyy-MM-dd");
    [RegularExpression("AC|AL|AP|AM|BA|CE|DF|ES|GO|MA|MT|MS|MG|PA|PB|PR|PE|PI|RJ|RN|RS|RO|RR|SC|SP|SE|TO")]
    public string? Uf { get; set; }
    [RegularExpression(@"\d{14}")]
    public string? Cnpj { get; set; }
    [StringLength(30)]
    public string? Unidade { get; set; }
    [Range(1, 14)]
    public int? Modalidade { get; set; }
    [StringLength(150)]
    public string? Termo { get; set; }
    [Range(1, 10000)]
    public int Pagina { get; set; } = 1;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var initialValid = DateOnly.TryParseExact(DataInicial, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var initial);
        var finalValid = DateOnly.TryParseExact(DataFinal, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var final);
        if (!initialValid) yield return new ValidationResult("Informe uma data inicial válida.", [nameof(DataInicial)]);
        if (!finalValid) yield return new ValidationResult("Informe uma data final válida.", [nameof(DataFinal)]);
        if (initialValid && finalValid && initial > final)
            yield return new ValidationResult("A data inicial deve ser anterior ou igual à data final.", [nameof(DataInicial)]);
    }

    public string Query()
    {
        Validator.ValidateObject(this, new ValidationContext(this), true);
        if (!DateOnly.TryParseExact(DataFinal, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
            throw new ValidationException("Informe uma data final válida.");
        var values = new Dictionary<string, string?>
        {
            ["dataFinal"] = date.ToString("yyyyMMdd"), ["pagina"] = Pagina.ToString(CultureInfo.InvariantCulture),
            ["tamanhoPagina"] = "50", ["uf"] = Uf, ["cnpj"] = Cnpj,
            // A API rejeita unidade sem CNPJ. Nesse caso, a unidade é filtrada na resposta.
            ["codigoUnidadeAdministrativa"] = string.IsNullOrWhiteSpace(Cnpj) ? null : Unidade,
            ["codigoModalidadeContratacao"] = Modalidade?.ToString(CultureInfo.InvariantCulture)
        };
        return string.Join("&", values.Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .Select(x => $"{x.Key}={Uri.EscapeDataString(x.Value!)}"));
    }
}

public sealed class PncpCompra
{
    public string NumeroControlePNCP { get; set; } = "";
    public string? ObjetoCompra { get; set; }
    public string? NumeroCompra { get; set; }
    public int AnoCompra { get; set; }
    public int SequencialCompra { get; set; }
    public string? ModalidadeNome { get; set; }
    public string? DataAberturaProposta { get; set; }
    public string? DataEncerramentoProposta { get; set; }
    public PncpOrgao OrgaoEntidade { get; set; } = new();
    public PncpUnidade UnidadeOrgao { get; set; } = new();
    public string PortalUrl => $"https://pncp.gov.br/app/editais/{PncpClient.Identity(NumeroControlePNCP).Cnpj}/{PncpClient.Identity(NumeroControlePNCP).Ano}/{PncpClient.Identity(NumeroControlePNCP).Sequencial}";
}
public sealed class PncpOrgao
{
    public string? Cnpj { get; set; }
    public string? RazaoSocial { get; set; }
}
public sealed class PncpUnidade
{
    public string? CodigoUnidade { get; set; }
    public string? NomeUnidade { get; set; }
    public string? UfSigla { get; set; }
    public string? MunicipioNome { get; set; }
}
public sealed class PncpPage
{
    public List<PncpCompra> Data { get; set; } = [];
    public int TotalPaginas { get; set; }
    public int TotalRegistros { get; set; }
}

public sealed class PncpClient(HttpClient http)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public static (string Cnpj, int Ano, int Sequencial) Identity(string id)
    {
        var match = Regex.Match(id ?? "", @"\A([0-9]{14})-1-([0-9]{1,6})/([0-9]{4})\z");
        if (!match.Success || !int.TryParse(match.Groups[2].Value, out var seq) || seq < 1
            || !int.TryParse(match.Groups[3].Value, out var year) || year < 2000)
            throw new ValidationException("Identificador PNCP inválido.");
        return (match.Groups[1].Value, year, seq);
    }

    public async Task<PncpPage> SearchAsync(PncpSearch filter, CancellationToken ct = default)
    {
        var page = await GetAsync<PncpPage>("https://pncp.gov.br/api/consulta/v1/contratacoes/proposta?" + filter.Query(), ct)
            ?? new PncpPage();
        if (page.Data is null) throw new JsonException("PNCP retornou uma lista inválida.");
        foreach (var item in page.Data) Validate(item);
        var initial = DateOnly.ParseExact(filter.DataInicial, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var final = DateOnly.ParseExact(filter.DataFinal, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        page.Data = page.Data.Where(item =>
        {
            // Compara o dia publicado pela fonte, sem converter datas sem offset para UTC.
            var rawDate = item.DataEncerramentoProposta;
            return rawDate is { Length: >= 10 }
                && DateOnly.TryParseExact(rawDate[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                && date >= initial && date <= final;
        }).ToList();
        if (!string.IsNullOrWhiteSpace(filter.Unidade) && string.IsNullOrWhiteSpace(filter.Cnpj))
            page.Data = page.Data.Where(item => SameUnit(item.UnidadeOrgao.CodigoUnidade, filter.Unidade)).ToList();
        if (!string.IsNullOrWhiteSpace(filter.Termo))
        {
            var words = Normalize(filter.Termo).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            page.Data = page.Data.Where(x => words.All(word => Normalize(
                $"{x.ObjetoCompra} {x.OrgaoEntidade.RazaoSocial} {x.UnidadeOrgao.NomeUnidade}").Contains(word))).ToList();
        }
        return page;
    }

    public async Task<PncpCompra> GetCompraAsync(string id, CancellationToken ct = default)
    {
        var key = Identity(id);
        var item = await GetAsync<PncpCompra>($"https://pncp.gov.br/api/pncp/v1/orgaos/{key.Cnpj}/compras/{key.Ano}/{key.Sequencial}", ct)
            ?? throw new HttpRequestException("Contratação não encontrada no PNCP.");
        Validate(item);
        if (Identity(item.NumeroControlePNCP) != key)
            throw new JsonException("Identificação da contratação retornada diverge da solicitação.");
        return item;
    }

    private async Task<T?> GetAsync<T>(string url, CancellationToken ct) where T : class
    {
        using var response = await http.GetAsync(url, ct);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(ct), JsonOptions)
            ?? throw new JsonException("Resposta vazia do PNCP.");
    }

    private static void Validate(PncpCompra item)
    {
        var key = Identity(item.NumeroControlePNCP);
        if (item.OrgaoEntidade is null || item.UnidadeOrgao is null || item.AnoCompra != key.Ano
            || item.SequencialCompra != key.Sequencial || item.OrgaoEntidade.Cnpj != key.Cnpj)
            throw new JsonException("Dados de identificação incompletos no PNCP.");
    }

    private static string Normalize(string value) => string.Concat(value.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToUpperInvariant();

    private static bool SameUnit(string? actual, string expected)
    {
        actual = actual?.Trim();
        expected = expected.Trim();
        if (string.IsNullOrEmpty(actual)) return false;
        if (actual.All(char.IsAsciiDigit) && expected.All(char.IsAsciiDigit))
            return actual.TrimStart('0') == expected.TrimStart('0');
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
    }
}
