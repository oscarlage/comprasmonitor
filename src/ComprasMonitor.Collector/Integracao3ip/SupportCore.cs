using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ComprasMonitor.Collector.Integracao3ip;

/// <summary>
/// SupportCore (<c>POST {url}/incidents</c>, Bearer da chave recebida no pacote do BillingCore):
/// incidentes automáticos de erro e chamados abertos pelo usuário (dúvida, sugestão, pedido de
/// funcionalidade, erro). Mesmo contrato usado pelo LicitaCore
/// (CustomerTechnicalTicketIntegrationService): chamado manual vai com error_type "unknown" e os
/// dados de quem pediu. Incidente automático leva só metadados técnicos — sem mensagem crua da
/// exceção (pode carregar e-mail, CNPJ de cliente ou trecho de edital) — LGPD.
/// </summary>
public static partial class SupportCore
{
    public static readonly string[] Categorias = ["duvida", "sugestao", "funcionalidade", "erro"];

    public sealed record Incidente(string Categoria, string Classe, string? PrimeiroFrame, string? Rota, string? Metodo, int? StatusHttp, string? TenantId);

    /// <summary>Mesma falha (origem + classe + primeiro frame + rota) agrupa no mesmo chamado.</summary>
    public static string TraceHash(Incidente i) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{i.TenantId ?? "plataforma"}|{i.Categoria}|{i.Classe}|{i.PrimeiroFrame}|{i.Rota}|{i.StatusHttp}")))[..32];

    public static JsonObject PayloadIncidente(Incidente i, string ambiente, string? versao, DateTimeOffset agora)
    {
        var hash = TraceHash(i);
        var tipo = i.Classe.Contains("Npgsql", StringComparison.Ordinal) || i.Classe.Contains("DbUpdate", StringComparison.Ordinal) ? "database_error"
            : i.Classe.Contains("HttpRequest", StringComparison.Ordinal) ? "integration_error"
            : i.Rota is null ? "job_failed" : "exception";
        return new JsonObject
        {
            ["system_code"] = Protocolo3ip.Sistema,
            ["external_reference"] = $"{Protocolo3ip.Sistema}:error:{hash}",
            ["tenant_id"] = i.TenantId,
            ["environment"] = ambiente,
            ["severity"] = i.StatusHttp is >= 500 || i.Rota is null ? "high" : "medium",
            ["title"] = Limitar($"Erro automático no Compras Monitor: {NomeCurto(i.Classe)} ({i.Categoria})", 200),
            ["description"] = Limitar($"{i.Classe} em {i.PrimeiroFrame ?? "?"} — origem {i.Categoria}.", 1000),
            ["error_type"] = tipo,
            ["trace_hash"] = hash,
            ["exception_class"] = i.Classe,
            ["route"] = i.Rota,
            ["http_method"] = i.Metodo,
            ["status_code"] = i.StatusHttp,
            ["occurred_at"] = agora.ToString("O"),
            ["metadata"] = new JsonObject { ["module"] = i.Categoria, ["app_version"] = versao, ["source"] = i.Rota is null ? "background" : "http" },
        };
    }

    public sealed record Chamado(Guid Id, string Categoria, string Titulo, string Descricao, string? TenantId, string? TenantNome,
        Guid UsuarioId, string UsuarioNome, string UsuarioEmail, string? Pagina);

    public static JsonObject PayloadChamado(Chamado c, string ambiente, DateTimeOffset agora)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"manual-ticket:{c.Id:N}")))[..32];
        return new JsonObject
        {
            ["system_code"] = Protocolo3ip.Sistema,
            ["external_reference"] = $"{Protocolo3ip.Sistema}:ticket:{c.Id:N}",
            ["tenant_id"] = c.TenantId,
            ["tenant_name"] = c.TenantNome,
            ["environment"] = ambiente,
            ["severity"] = c.Categoria == "erro" ? "medium" : "low",
            ["title"] = Limitar(c.Titulo, 200),
            ["description"] = Limitar(c.Descricao, 5000),
            ["error_type"] = "unknown",
            ["trace_hash"] = hash,
            ["user_id"] = c.UsuarioId.ToString(),
            ["requester_name"] = c.UsuarioNome,
            ["requester_email"] = c.UsuarioEmail,
            ["route"] = c.Pagina,
            ["occurred_at"] = agora.ToString("O"),
            ["metadata"] = new JsonObject { ["origin"] = "comprasmonitor_manual_support", ["category"] = c.Categoria, ["local_ticket_id"] = c.Id.ToString() },
        };
    }

    /// <summary>Envia; devolve o id do ticket no SupportCore (quando a resposta traz) ou lança em falha.</summary>
    public static async Task<string?> EnviarAsync(HttpClient http, ConfigSupportcore cfg, JsonObject payload, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, cfg.Url.TrimEnd('/') + "/incidents") { Content = JsonContent.Create(payload) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);
        req.Headers.Accept.ParseAdd("application/json");
        using var resp = await http.SendAsync(req, ct);
        var corpo = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"SupportCore respondeu HTTP {(int)resp.StatusCode}.", null, resp.StatusCode);
        try
        {
            var json = JsonNode.Parse(corpo);
            return (json?["ticket_id"] ?? json?["data"]?["ticket_id"] ?? json?["id"] ?? json?["data"]?["id"])?.ToString();
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Primeiro frame do próprio código (namespace ComprasMonitor), só "Tipo.Método" — sem arquivo nem valores.</summary>
    public static string? PrimeiroFrame(Exception ex)
    {
        var trace = (ex.InnerException ?? ex).StackTrace ?? ex.StackTrace;
        if (trace is null) return null;
        var m = FrameProprio().Match(trace);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string NomeCurto(string classe) => classe[(classe.LastIndexOf('.') + 1)..];
    private static string Limitar(string s, int max) => s.Length <= max ? s : s[..max];

    [GeneratedRegex(@"at (ComprasMonitor\.[\w.<>`]+)\(")]
    private static partial Regex FrameProprio();
}
