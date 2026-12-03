using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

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
    /// <summary>F (federal), E (estadual), M (municipal), D (distrital).</summary>
    public string? EsferaId { get; set; }
    public ComprasMonitor.Domain.Entities.OpportunitySphere? Esfera => EsferaId switch
    {
        "F" => ComprasMonitor.Domain.Entities.OpportunitySphere.Federal,
        "E" => ComprasMonitor.Domain.Entities.OpportunitySphere.Estadual,
        "M" => ComprasMonitor.Domain.Entities.OpportunitySphere.Municipal,
        "D" => ComprasMonitor.Domain.Entities.OpportunitySphere.Distrital,
        _ => null
    };
}
public sealed class PncpUnidade
{
    public string? CodigoUnidade { get; set; }
    public string? NomeUnidade { get; set; }
    public string? UfSigla { get; set; }
    public string? MunicipioNome { get; set; }
}
public sealed class PncpItem
{
    public int NumeroItem { get; set; }
    public string? Descricao { get; set; }
    public decimal? Quantidade { get; set; }
    public string? UnidadeMedida { get; set; }
}

public sealed class PncpArquivo
{
    public string? Titulo { get; set; }
    public string? Url { get; set; }
    public string? TipoDocumentoNome { get; set; }
    public string? DataPublicacaoPncp { get; set; }
    public bool StatusAtivo { get; set; } = true;
}

public sealed class PncpScan
{
    public List<PncpCompra> Data { get; set; } = [];
    public int PaginasLidas { get; set; }
    public int TotalPaginas { get; set; }
    public int TotalRegistros { get; set; }
    public bool Truncado => PaginasLidas < TotalPaginas;
    /// <summary>Motivo de a varredura ter parado antes do fim (ex.: rate limit persistente).</summary>
    public string? Interrompido { get; set; }
}

public sealed class PncpPage
{
    public List<PncpCompra> Data { get; set; } = [];
    public int TotalPaginas { get; set; }
    public int TotalRegistros { get; set; }
}

public sealed class PncpClient(HttpClient http, IMemoryCache cache)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Vida do cache de busca — reduz o volume de chamadas ao PNCP para não reativar o
    /// rate limit/WAF observado em 15/09/2026 (uma chamada passa, chamadas seguintes em
    /// sequência levam "Connection reset by peer"). Buscas idênticas dentro dessa janela
    /// não tocam a rede de novo.
    /// </summary>
    private static readonly TimeSpan SearchCacheTtl = TimeSpan.FromMinutes(10);

    private const int MaxAttempts = 3;
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];
    public static (string Cnpj, int Ano, int Sequencial) Identity(string id)
    {
        var match = Regex.Match(id ?? "", @"\A([0-9]{14})-1-([0-9]{1,6})/([0-9]{4})\z");
        if (!match.Success || !int.TryParse(match.Groups[2].Value, out var seq) || seq < 1
            || !int.TryParse(match.Groups[3].Value, out var year) || year < 2000)
            throw new ValidationException("Identificador PNCP inválido.");
        return (match.Groups[1].Value, year, seq);
    }

    /// <summary>
    /// Converte a "chaveCompraPncp" compacta que o Compras.gov devolve na listagem de
    /// participações (ver docs/descoberta-processos-empresa.md) — 25 dígitos sem separador,
    /// <c>{cnpj(14)}1{sequencial(6)}{ano(4)}</c> — para o identificador canônico
    /// (<c>{cnpj}-1-{sequencial}/{ano}</c>) que o resto do app espera. O "1" logo após o CNPJ é
    /// o tipo de instrumento convocatório (sempre 1/Edital nas amostras observadas até agora —
    /// mesma limitação já existente em <see cref="Identity"/>, que só aceita esse tipo). Retorna
    /// null em vez de lançar quando o formato não bate — nunca deve derrubar quem descobriu o
    /// processo só porque não conseguiu linkar o PNCP.
    /// </summary>
    public static string? FromChaveCompraPncp(string? chave)
    {
        var match = Regex.Match(chave ?? "", @"\A([0-9]{14})1([0-9]{6})([0-9]{4})\z");
        if (!match.Success)
            return null;
        var canonical = $"{match.Groups[1].Value}-1-{match.Groups[2].Value}/{match.Groups[3].Value}";
        try { Identity(canonical); return canonical; }
        catch (ValidationException) { return null; }
    }

    /// <summary>
    /// Aceita tanto o identificador canônico ("{cnpj}-1-{sequencial}/{ano}") quanto o link
    /// público do PNCP ("https://pncp.gov.br/app/editais/{cnpj}/{ano}/{sequencial}", com ou sem
    /// query string) — é o formato que o usuário copia direto da tela do PNCP ou do link que o
    /// próprio Compras.gov expõe para a contratação. Lança se nenhum dos dois formatos bater.
    /// </summary>
    public static string ParseIdOrUrl(string input)
    {
        var trimmed = (input ?? "").Trim();
        try { Identity(trimmed); return trimmed; }
        catch (ValidationException) { /* tenta como link a seguir */ }

        var urlMatch = Regex.Match(trimmed, @"pncp\.gov\.br/app/editais/([0-9]{14})/([0-9]{4})/([0-9]{1,6})", RegexOptions.IgnoreCase);
        if (urlMatch.Success)
        {
            var reconstructed = $"{urlMatch.Groups[1].Value}-1-{urlMatch.Groups[3].Value}/{urlMatch.Groups[2].Value}";
            Identity(reconstructed);
            return reconstructed;
        }

        throw new ValidationException("Informe o identificador do PNCP ou o link de https://pncp.gov.br/app/editais/...");
    }

    public async Task<PncpPage> SearchAsync(PncpSearch filter, CancellationToken ct = default)
    {
        var query = filter.Query();
        if (cache.TryGetValue<PncpPage>($"pncp-search:{query}", out var cached) && cached is not null)
            return cached;

        var result = await SearchUncachedAsync(filter, query, ct);
        cache.Set($"pncp-search:{query}", result, SearchCacheTtl);
        return result;
    }

    /// <summary>Pausa entre páginas da varredura. Com 250ms o PNCP devolveu 429 depois de ~3min
    /// (02/10/2026); 1s mantém a varredura completa em ~10min.</summary>
    public TimeSpan ScanPageDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Esperas antes de tentar de novo uma página que falhou mesmo após as tentativas
    /// curtas de <see cref="GetAsync{T}"/> — o bloqueio por 429 dura dezenas de segundos.</summary>
    public TimeSpan[] ScanRetryDelays { get; init; } = [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120)];

    /// <summary>
    /// Percorre todas as páginas do filtro (até <paramref name="maxPages"/>), em sequência, com os
    /// mesmos filtros locais de <see cref="SearchAsync"/> e sem repetir contratações entre páginas.
    /// Cada página passa pelo cache de busca, então navegar no resultado não volta ao PNCP.
    /// </summary>
    public async Task<PncpScan> ScanAsync(PncpSearch filter, int maxPages, CancellationToken ct = default)
    {
        var scan = new PncpScan();
        var vistos = new HashSet<string>();
        for (var pagina = 1; ; pagina++)
        {
            var paged = new PncpSearch
            {
                DataInicial = filter.DataInicial, DataFinal = filter.DataFinal, Uf = filter.Uf, Cnpj = filter.Cnpj,
                Unidade = filter.Unidade, Modalidade = filter.Modalidade, Termo = filter.Termo, Pagina = pagina
            };
            var cached = cache.TryGetValue($"pncp-search:{paged.Query()}", out _);
            PncpPage? page = null;
            for (var tentativa = 0; page is null; tentativa++)
            {
                try { page = await SearchAsync(paged, ct); }
                catch (Exception ex) when (pagina > 1 && (ex is HttpRequestException or IOException or JsonException
                    || ex is TaskCanceledException && !ct.IsCancellationRequested))
                {
                    // Na primeira página a falha sobe (nada coletado); depois dela, guarda o que
                    // já foi lido em vez de perder a varredura inteira.
                    if (tentativa >= ScanRetryDelays.Length)
                    {
                        scan.Interrompido = $"Página {pagina}: {ex.Message}";
                        return scan;
                    }
                    await Task.Delay(ScanRetryDelays[tentativa], ct);
                }
            }
            scan.PaginasLidas = pagina;
            scan.TotalPaginas = page.TotalPaginas;
            scan.TotalRegistros = page.TotalRegistros;
            scan.Data.AddRange(page.Data.Where(x => vistos.Add(x.NumeroControlePNCP)));
            if (pagina >= page.TotalPaginas || pagina >= maxPages) break;
            if (!cached) await Task.Delay(ScanPageDelay, ct);
        }
        return scan;
    }

    private async Task<PncpPage> SearchUncachedAsync(PncpSearch filter, string query, CancellationToken ct)
    {
        var page = await GetAsync<PncpPage>("https://pncp.gov.br/api/consulta/v1/contratacoes/proposta?" + query, ct)
            ?? new PncpPage();
        if (page.Data is null) throw new JsonException("PNCP retornou uma lista inválida.");
        foreach (var item in page.Data) Validate(item);
        // O PNCP devolve a mesma contratação mais de uma vez na mesma página (uma linha por
        // retificação/republicação) — a identidade é o NumeroControlePNCP.
        page.Data = page.Data.DistinctBy(item => item.NumeroControlePNCP).ToList();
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
        // Em 02/10/2026 o PNCP passou a responder 301 em /api/pncp/v1/orgaos/... (detalhe da compra),
        // apontando para /api/consulta/v1; os itens continuam só em /api/pncp/v1 (o novo dá 404).
        var item = await GetAsync<PncpCompra>($"https://pncp.gov.br/api/consulta/v1/orgaos/{key.Cnpj}/compras/{key.Ano}/{key.Sequencial}", ct)
            ?? throw new HttpRequestException("Contratação não encontrada no PNCP.");
        Validate(item);
        if (Identity(item.NumeroControlePNCP) != key)
            throw new JsonException("Identificação da contratação retornada diverge da solicitação.");
        return item;
    }

    /// <summary>Arquivos publicados da contratação (edital, termo de referência, anexos) — só os
    /// links; o download é feito pelo navegador do usuário direto no PNCP.</summary>
    public async Task<List<PncpArquivo>> GetArquivosAsync(string id, CancellationToken ct = default)
    {
        var key = Identity(id);
        var arquivos = await GetAsync<List<PncpArquivo>>(
            $"https://pncp.gov.br/api/pncp/v1/orgaos/{key.Cnpj}/compras/{key.Ano}/{key.Sequencial}/arquivos", ct) ?? [];
        // Só links do próprio PNCP: a URL vai parar num href da página do processo.
        return arquivos.Where(a => a.StatusAtivo && !string.IsNullOrWhiteSpace(a.Url)
                && Uri.TryCreate(a.Url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "pncp.gov.br")
            .ToList();
    }

    /// <summary>Itens da contratação — usados pelo conector para classificar candidatas.</summary>
    public async Task<List<PncpItem>> GetItensAsync(string id, CancellationToken ct = default)
    {
        var key = Identity(id);
        return await GetAsync<List<PncpItem>>(
            $"https://pncp.gov.br/api/pncp/v1/orgaos/{key.Cnpj}/compras/{key.Ano}/{key.Sequencial}/itens?pagina=1&tamanhoPagina=500", ct) ?? [];
    }

    /// <summary>
    /// Reset de conexão / timeout / 429 / 5xx costumam ser transitórios (rate limit do PNCP,
    /// ver nota em <see cref="SearchCacheTtl"/>) — algumas tentativas com espera curta
    /// resolvem sem intervenção. Erros de validação/4xx que não sejam 429 não são retentados.
    /// </summary>
    private async Task<T?> GetAsync<T>(string url, CancellationToken ct) where T : class
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await http.GetAsync(url, ct);
                if (response.StatusCode == HttpStatusCode.NoContent) return null;
                if (IsTransient(response.StatusCode) && attempt < MaxAttempts)
                {
                    await Task.Delay(RetryDelays[attempt - 1], ct);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                return JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(ct), JsonOptions)
                    ?? throw new JsonException("Resposta vazia do PNCP.");
            }
            catch (Exception ex) when (attempt < MaxAttempts && ex is HttpRequestException or IOException
                || (ex is TaskCanceledException && !ct.IsCancellationRequested && attempt < MaxAttempts))
            {
                await Task.Delay(RetryDelays[attempt - 1], ct);
            }
        }
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status == (HttpStatusCode)429 || (int)status >= 500;

    private static void Validate(PncpCompra item)
    {
        var key = Identity(item.NumeroControlePNCP);
        if (item.OrgaoEntidade is null || item.UnidadeOrgao is null || item.AnoCompra != key.Ano
            || item.SequencialCompra != key.Sequencial || item.OrgaoEntidade.Cnpj != key.Cnpj)
            throw new JsonException("Dados de identificação incompletos no PNCP.");
    }

    private static string Normalize(string value) => string.Concat(Opportunities.KeywordNormalizer.ReplaceInvalidSurrogates(value).Normalize(NormalizationForm.FormD)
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
