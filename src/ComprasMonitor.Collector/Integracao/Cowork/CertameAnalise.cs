using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Integracao.Cowork;

/// <summary>JSON do Cowork inválido ou de versão de schema não suportada.</summary>
public sealed class CoworkJsonException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Leitura tolerante dos JSONs do Cowork: campos desconhecidos são ignorados, número ou
/// texto onde a fonte varia, ausente = null. Só aceita schema_version com major 1.</summary>
internal static class Json
{
    public static JsonObject Raiz(string json, string arquivo)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException ex) { throw new CoworkJsonException($"{arquivo} inválido: {ex.Message}", ex); }
        if (node is not JsonObject raiz) throw new CoworkJsonException($"{arquivo} inválido: esperado um objeto JSON.");
        var versao = Texto(raiz["schema_version"]);
        if (versao is null || versao.Split('.')[0] != "1")
            throw new CoworkJsonException($"{arquivo}: schema_version \"{versao ?? "ausente"}\" não suportada (esperado 1.x).");
        return raiz;
    }

    public static string? Texto(JsonNode? n) => n is JsonValue v
        ? v.TryGetValue<string>(out var s) ? (string.IsNullOrWhiteSpace(s) ? null : s)
          : v.TryGetValue<double>(out var d) ? d.ToString(CultureInfo.InvariantCulture)
          : v.TryGetValue<bool>(out var b) ? (b ? "true" : "false") : null
        : null;

    public static int? Inteiro(JsonNode? n) => n is JsonValue v
        ? v.TryGetValue<int>(out var i) ? i
          : v.TryGetValue<double>(out var d) ? (int)d
          : int.TryParse(Texto(n), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : null
        : null;

    public static decimal? Numero(JsonNode? n) => n is JsonValue v
        ? v.TryGetValue<decimal>(out var d) ? d
          : decimal.TryParse(Texto(n)?.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var p) ? p : null
        : null;

    public static bool Booleano(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>"2026-10-22T08:30:00-03:00" ou só a data "2026-10-19" (= fim do dia em Brasília
    /// não é inferido: guarda 00:00 -03:00 e a tela mostra só a data).</summary>
    public static DateTimeOffset? Data(JsonNode? n) => ProcessoCowork.Data(Texto(n));

    public static IReadOnlyList<JsonNode> Lista(JsonNode? n) => n is JsonArray a ? a.Where(x => x is not null).Select(x => x!).ToList() : [];

    public static IReadOnlyList<string> Textos(JsonNode? n) => n switch
    {
        JsonArray a => a.Select(Texto).Where(x => x is not null).Select(x => x!).ToList(),
        JsonValue => Texto(n) is { } s ? [s] : [],
        _ => []
    };
}

/// <summary>status.json (o Cowork escreve, o ComprasMonitor lê) — seção 5 do contrato.</summary>
public sealed record StatusAnalise(
    string? ComprasmonitorId, string? PncpId, string? Chave, int VersaoAnalise, AnaliseStatus Status,
    DateTimeOffset? AtualizadoEm, string? Mensagem,
    string? ArquivoCertame, string? ArquivoPlanilha, string? ArquivoRelatorio, string? ArquivoDocumentosFaltantes)
{
    public static StatusAnalise Parse(string json)
    {
        var raiz = Json.Raiz(json, "status.json");
        var statusTexto = Json.Texto(raiz["status"]);
        var status = Mapear(statusTexto) ?? throw new CoworkJsonException($"status.json: status \"{statusTexto ?? "ausente"}\" desconhecido.");
        var arquivos = raiz["arquivos"];
        return new StatusAnalise(
            Json.Texto(raiz["comprasmonitor_id"]), Json.Texto(raiz["pncp_id"]), Json.Texto(raiz["chave"]),
            Json.Inteiro(raiz["versao_analise"]) ?? 1, status, Json.Data(raiz["atualizado_em"]), Json.Texto(raiz["mensagem"]),
            Json.Texto(arquivos?["certame"]), Json.Texto(arquivos?["planilha"]),
            Json.Texto(arquivos?["relatorio"]), Json.Texto(arquivos?["documentos_faltantes"]));
    }

    /// <summary>Enum fechado do status.json → AnaliseStatus.</summary>
    public static AnaliseStatus? Mapear(string? status) => status switch
    {
        "em_analise" => AnaliseStatus.EmAnalise,
        "analisado" => AnaliseStatus.Analisado,
        "pendente_documentos" => AnaliseStatus.PendenteDocumentos,
        "fora_escopo" => AnaliseStatus.ForaEscopo,
        "erro" => AnaliseStatus.Erro,
        _ => null
    };

    /// <summary>Status em que o certame.json existe e deve ser importado.</summary>
    public bool TemCertame => Status is AnaliseStatus.Analisado or AnaliseStatus.PendenteDocumentos;
}

/// <summary>
/// certame.json — só o que a aba Processos usa (tabela da seção 6); o JSON inteiro fica bruto em
/// ProcessAnalysis.AnaliseJson. Lido de novo a cada exibição (Parse é barato e mantém uma fonte só).
/// </summary>
public sealed record CertameAnalise(
    string? Chave, int VersaoAnalise, DateTimeOffset? GeradoEm, string? ComprasmonitorId, string? PncpId,
    DateTimeOffset? Sessao, DateTimeOffset? LimiteEsclarecimento, DateTimeOffset? LimiteImpugnacao,
    IReadOnlyList<CertameAnalise.Item> Itens,
    IReadOnlyList<string> Riscos, IReadOnlyList<string> PendenciasHabilitacao, IReadOnlyList<string> Declaracoes,
    IReadOnlyList<CertameAnalise.DocumentoFaltante> DocumentosFaltantes,
    IReadOnlyList<CertameAnalise.OportunidadePortfolio> OportunidadesPortfolio)
{
    public sealed record Contagem(int Atende, int AtendeComRessalva, int SemComprovacao);
    public sealed record Opcao(string? Fabricante, string? Modelo, string? Status, Contagem Contagem, IReadOnlyList<string> Pendencias);
    public sealed record Oferta(string? Fabricante, string? Modelo, bool Decidida);
    public sealed record Item(string? Numero, string? Descricao, decimal? Quantidade, string? Unidade, string? Status, IReadOnlyList<Opcao> Opcoes, Oferta? Oferta);
    public sealed record DocumentoFaltante(string? Fabricante, string? Tipo, IReadOnlyList<string> Clausulas, string? OndeSalvar, string? Status, string? Descricao);
    public sealed record OportunidadePortfolio(string? Item, string? Descricao, decimal? Quantidade);

    public static CertameAnalise Parse(string json)
    {
        var raiz = Json.Raiz(json, "certame.json");
        var certame = raiz["certame"];
        return new CertameAnalise(
            Json.Texto(raiz["chave"]), Json.Inteiro(raiz["versao_analise"]) ?? 1, Json.Data(raiz["gerado_em"]),
            Json.Texto(raiz["comprasmonitor_id"]), Json.Texto(raiz["pncp_id"]),
            Json.Data(certame?["sessao"]), Json.Data(certame?["limite_esclarecimento"]), Json.Data(certame?["limite_impugnacao"]),
            Json.Lista(raiz["itens"]).Select(ItemDe).ToList(),
            Json.Textos(raiz["riscos"]), Json.Textos(raiz["pendencias_habilitacao"]), Json.Textos(raiz["declaracoes"]),
            Json.Lista(raiz["documentos_faltantes"]).Select(DocumentoDe).ToList(),
            Json.Lista(raiz["oportunidades_portfolio"]).Select(o => new OportunidadePortfolio(
                Json.Texto(o["item"]), Json.Texto(o["descricao"]), Json.Numero(o["quantidade"]))).ToList());
    }

    private static Item ItemDe(JsonNode i)
    {
        var oferta = i["oferta"];
        return new Item(
            Json.Texto(i["numero"]), Json.Texto(i["descricao"]), Json.Numero(i["quantidade"]), Json.Texto(i["unidade"]), Json.Texto(i["status"]),
            Json.Lista(i["opcoes"]).Select(o =>
            {
                var c = o["contagem"];
                return new Opcao(Json.Texto(o["fabricante"]), Json.Texto(o["modelo"]), Json.Texto(o["status"]),
                    new Contagem(Json.Inteiro(c?["atende"]) ?? 0, Json.Inteiro(c?["atende_com_ressalva"]) ?? 0, Json.Inteiro(c?["sem_comprovacao"]) ?? 0),
                    Json.Textos(o["pendencias"]));
            }).ToList(),
            oferta is null ? null : new Oferta(Json.Texto(oferta["fabricante"]), Json.Texto(oferta["modelo"]), Json.Booleano(oferta["decidida"])));
    }

    /// <summary>Formato ainda não fixado no exemplo real: aceita objeto (fabricante, tipo, clausulas,
    /// onde_salvar, status) ou só um texto.</summary>
    private static DocumentoFaltante DocumentoDe(JsonNode d) => d is JsonObject
        ? new DocumentoFaltante(Json.Texto(d["fabricante"]), Json.Texto(d["tipo"]), Json.Textos(d["clausulas"]),
            Json.Texto(d["onde_salvar"]), Json.Texto(d["status"]), Json.Texto(d["descricao"]))
        : new DocumentoFaltante(null, null, [], null, null, Json.Texto(d));
}
