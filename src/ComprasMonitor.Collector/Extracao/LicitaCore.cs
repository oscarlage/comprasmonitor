using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ComprasMonitor.Domain.Entities;
using ComprasMonitor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ComprasMonitor.Collector.Extracao;

/// <summary>
/// Payload v1 do endpoint POST /api/v1/integrations/comprasmonitor/orgaos do LicitaCore (contrato
/// em docs/integracao/licitacore.md). Só dados com vínculo ao órgão e confiança ≥ 50 — os de
/// terceiros e indeterminados ficam só no Compras Monitor. Nomes de campo em snake_case.
/// </summary>
public static class PayloadLicitaCore
{
    public const int ConfiancaMinima = 50;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    public static string Montar(ExtracaoEdital ext, Opportunity opp, ResultadoExtracao r)
    {
        IEnumerable<DadoExtraido> Doo(TipoDado t) => r.DoOrgao(t).Where(d => d.Confianca >= ConfiancaMinima);

        object Origem(DadoExtraido d) => new
        {
            Documento = d.DocumentoNome, Url = d.DocumentoUrl, d.Pagina, d.Trecho, d.Confianca, d.Metodo
        };

        var contatos = Doo(TipoDado.Email)
            .Select(d => (object)new { Nome = (string?)null, Email = d.ValorNormalizado, Cargo = (string?)null, Origem = Origem(d) })
            .Concat(Doo(TipoDado.Responsavel)
                .Select(d => (object)new { Nome = d.ValorNormalizado, Email = (string?)null, Cargo = d.Papel, Origem = Origem(d) }))
            .ToList();

        var payload = new
        {
            Versao = 1,
            Origem = new
            {
                Sistema = "comprasmonitor",
                ExtracaoId = ext.Id,
                OportunidadeId = opp.Id,
                opp.Portal,
                Conector = opp.Connector,
                opp.ExternalId,
                Url = opp.DetailUrl ?? opp.SourceUrl,
                ColetadoEm = ext.ConcluidaEm
            },
            Orgao = new
            {
                Cnpj = r.OrgaoCnpj,
                Nome = opp.BuyerEntity,
                Esfera = Codigo(r.Esfera),
                NaturezaJuridica = Codigo(r.Natureza),
                opp.Uf,
                Municipio = opp.City,
                Sites = Doo(TipoDado.Site).Select(d => d.ValorNormalizado).ToList(),
                Telefones = Doo(TipoDado.Telefone).Select(d => new { Numero = d.ValorNormalizado, Origem = Origem(d) }).ToList()
            },
            Unidades = Doo(TipoDado.Unidade).Select(d => new { Nome = d.ValorOriginal, Origem = Origem(d) }).Take(20).ToList(),
            Contatos = contatos,
            Licitacao = new
            {
                NumeroEdital = r.Dados.FirstOrDefault(d => d.Tipo == TipoDado.NumeroEdital)?.ValorNormalizado,
                NumeroProcesso = opp.ProcessNumber ?? r.Dados.FirstOrDefault(d => d.Tipo == TipoDado.NumeroProcesso)?.ValorNormalizado,
                Modalidade = opp.Modality,
                Objeto = opp.Object is { Length: > 1000 } o ? o[..1000] : opp.Object,
                RegimeDeclarado = Codigo(r.RegimeDeclarado),
                RegimeEsperado = Codigo(r.RegimeEsperado),
                SituacaoRegime = Codigo(r.SituacaoRegime),
                r.Regulamento
            }
        };
        return JsonSerializer.Serialize(payload, Json);
    }

    /// <summary>Chave de idempotência estável: mesma extração + mesmo conteúdo = mesma chave,
    /// então uma retentativa após timeout nunca é tratada como pedido novo.</summary>
    public static string ChaveIdempotencia(Guid extracaoId, string payload) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{extracaoId:N}:{payload}")));

    public static string Codigo<T>(T valor) where T : struct, Enum => valor.ToString() switch
    {
        "Lei14133" => "lei_14133",
        "Lei13303" => "lei_13303",
        var s => JsonNamingPolicy.SnakeCaseLower.ConvertName(s)
    };
}

/// <param name="Json">Corpo JSON de sucesso já interpretado (nulo se não for JSON); usado pelos endpoints de certames.</param>
public sealed record RespostaLicitaCore(string Status, long? AccountId, string Corpo, JsonNode? Json = null);

public sealed class LicitaCoreException(string message, bool transitoria, HttpStatusCode? status = null, string? codigo = null) : Exception(message)
{
    public bool Transitoria { get; } = transitoria;
    public HttpStatusCode? Status { get; } = status;
    /// <summary>Código de negócio devolvido pelo LicitaCore em <c>error.code</c> (ex.: CNPJ_CONFLICT, OPPORTUNITY_CLOSED); nulo se não houver.</summary>
    public string? Codigo { get; } = codigo;
}

/// <summary>
/// Cliente do endpoint de integração do LicitaCore. Autenticação no mesmo esquema já usado entre
/// BillingCore e LicitaCore: Bearer + HMAC-SHA256 de "timestamp\nnonce\nchave\ncorpo", com
/// janela de 5 min. O segredo nunca vai para log.
/// </summary>
/// <summary>
/// Cliente assinado (Bearer + HMAC de "ts\nnonce\nchave\ncorpo"). O ARP Mailer aceita o mesmo
/// contrato v2 em outra rota (<see cref="RotaArpMailer"/>), com token e segredo próprios.
/// </summary>
public sealed class LicitaCoreClient(HttpClient http, string baseUrl, string token, string segredo, string rota = LicitaCoreClient.Rota)
{
    public const string HttpClientName = "licitacore";
    public const string Rota = "/api/v1/integrations/comprasmonitor/orgaos";
    public const string RotaArpMailer = "/v1/integracao/comprasmonitor/orgaos";
    /// <summary>Criação da Oportunidade a partir do Participar (contrato em docs/integracao/licitacore-certames.md).</summary>
    public const string RotaCertames = "/api/v1/integrations/comprasmonitor/certames";
    public const string RotaNovidades = "/api/v1/integrations/comprasmonitor/certames/novidades";

    public async Task<RespostaLicitaCore> EnviarAsync(string payload, string chave, DateTimeOffset agora, CancellationToken ct)
    {
        var timestamp = agora.ToUnixTimeSeconds().ToString();
        var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var assinatura = "sha256=" + Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(segredo), Encoding.UTF8.GetBytes($"{timestamp}\n{nonce}\n{chave}\n{payload}")));

        using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + rota)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Add("X-Timestamp", timestamp);
        request.Headers.Add("X-Nonce", nonce);
        request.Headers.Add("Idempotency-Key", chave);
        request.Headers.Add("X-Signature", assinatura);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new LicitaCoreException($"LicitaCore indisponível: {ex.Message}", transitoria: true);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LicitaCoreException("LicitaCore não respondeu no tempo limite.", transitoria: true);
        }

        using (response)
        {
            var corpo = await response.Content.ReadAsStringAsync(ct);
            var status = (int)response.StatusCode;
            if (status == 429 || status >= 500)
                throw new LicitaCoreException($"LicitaCore respondeu HTTP {status}.", transitoria: true, response.StatusCode);
            JsonNode? json = null;
            try { json = JsonNode.Parse(corpo); } catch (JsonException) { }
            if (!response.IsSuccessStatusCode)
            {
                var codigoErro = json?["error"]?["code"] is JsonValue c && c.TryGetValue<string>(out var textoCodigo) ? textoCodigo : null;
                var codigo = codigoErro ?? $"HTTP {status}";
                var mensagem = json?["error"]?["message"]?.GetValue<string>() ?? ErrosDeValidacao(json);
                throw new LicitaCoreException($"{codigo}{(mensagem is null ? "" : ": " + mensagem)}", transitoria: false, response.StatusCode, codigoErro);
            }
            return new RespostaLicitaCore(
                json?["status"]?.GetValue<string>() ?? "ok",
                json?["account"]?["id"]?.GetValue<long>(),
                corpo.Length > 4000 ? corpo[..4000] : corpo,
                json);
        }
    }

    /// <summary>
    /// Resposta 422 de validação do Laravel (<c>{"message": ..., "errors": {"campo": ["regra"]}}</c>): sem isto
    /// só sobrava "HTTP 422" e não dava para saber qual campo o LicitaCore recusou. Até 5 campos.
    /// </summary>
    internal static string? ErrosDeValidacao(JsonNode? json)
    {
        if (json?["errors"] is not JsonObject erros || erros.Count == 0)
            return json?["message"] is JsonValue m && m.TryGetValue<string>(out var texto) ? texto : null;
        var partes = erros.Take(5).Select(e =>
            e.Key + ": " + (e.Value is JsonArray a && a.Count > 0 && a[0] is JsonValue v && v.TryGetValue<string>(out var r) ? r : "inválido"));
        var resto = erros.Count > 5 ? $" (e mais {erros.Count - 5} campo(s))" : "";
        return "dados recusados — " + string.Join("; ", partes) + resto;
    }
}

/// <summary>
/// Envia ao LicitaCore os resultados pendentes. Falha de comunicação → retentativa com backoff
/// (o payload fica guardado na extração; documentos não). 409 (conflito, ex.: CNPJ em duas
/// contas) → <see cref="SituacaoSincronizacao.Revisao"/>; outros 4xx → falha definitiva.
/// </summary>
public sealed class SincronizacaoLicitaCore(ComprasMonitorDbContext db, LicitaCoreClient client, int maxTentativas, ILogger logger)
{
    public async Task<int> SincronizarPendentesAsync(DateTimeOffset agora, int limite, CancellationToken ct)
    {
        var pendentes = await db.ExtracoesEditais
            .Where(e => e.PayloadSincronizacao != null
                && (e.Sincronizacao == SituacaoSincronizacao.Pendente || e.Sincronizacao == SituacaoSincronizacao.Falha)
                && e.TentativasSincronizacao < maxTentativas
                && (e.ProximaSincronizacaoEm == null || e.ProximaSincronizacaoEm <= agora))
            .OrderBy(e => e.ProximaSincronizacaoEm)
            .Take(limite)
            .ToListAsync(ct);

        var enviadas = 0;
        foreach (var ext in pendentes)
        {
            if (ct.IsCancellationRequested) break;
            ext.TentativasSincronizacao++;
            try
            {
                var resposta = await client.EnviarAsync(ext.PayloadSincronizacao!, PayloadLicitaCore.ChaveIdempotencia(ext.Id, ext.PayloadSincronizacao!), agora, ct);
                ext.LicitaCoreAccountId = resposta.AccountId;
                ext.SincronizadaEm = agora;
                if (resposta.Status == "revisao")
                {
                    ext.Sincronizacao = SituacaoSincronizacao.Revisao;
                    ext.ErroSincronizacao = Limitar(resposta.Corpo, 2000);
                }
                else
                {
                    ext.Sincronizacao = SituacaoSincronizacao.Sincronizado;
                    ext.ErroSincronizacao = null;
                    ext.PayloadSincronizacao = null; // confirmado: não há mais por que guardar
                }
                ext.ProximaSincronizacaoEm = null;
                enviadas++;
            }
            catch (LicitaCoreException ex)
            {
                ext.ErroSincronizacao = Limitar(ex.Message, 2000);
                if (ex.Status == HttpStatusCode.Conflict)
                {
                    ext.Sincronizacao = SituacaoSincronizacao.Revisao;
                    ext.ProximaSincronizacaoEm = null;
                }
                else
                {
                    ext.Sincronizacao = SituacaoSincronizacao.Falha;
                    ext.ProximaSincronizacaoEm = ex.Transitoria && ext.TentativasSincronizacao < maxTentativas
                        ? agora + TimeSpan.FromMinutes(10 * Math.Pow(2, ext.TentativasSincronizacao - 1))
                        : null;
                    if (!ex.Transitoria) ext.TentativasSincronizacao = maxTentativas;
                }
                logger.LogWarning("Sincronização LicitaCore da extração {ExtracaoId} falhou: {Erro}", ext.Id, ex.Message);
            }
            await db.SaveChangesAsync(ct);
        }
        return enviadas;
    }

    private static string Limitar(string s, int max) => s.Length <= max ? s : s[..max];
}
