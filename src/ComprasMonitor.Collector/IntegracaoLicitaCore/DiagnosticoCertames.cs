using System.Net;
using System.Text.Json.Nodes;
using ComprasMonitor.Collector.Extracao;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

public sealed record DuplicataDiagnostico(string? Titulo, string? OportunidadePublicId, string? Motivo);

/// <summary>Resposta interpretada do POST de simulação. Nada disso é gravado em lugar nenhum.</summary>
public sealed record ResultadoDiagnostico(
    bool Sucesso, int? StatusHttp, string? Codigo, string? Erro,
    string? ResponsavelNome, string? ResponsavelOrigem, long? SellerUserId, long? AssignedTo,
    long? ContaId, bool? ContaCriada, bool ExisteOportunidade,
    IReadOnlyList<DuplicataDiagnostico> Duplicatas, IReadOnlyList<string> Avisos,
    string CnpjUsado, string TenantUsado,
    string? ExistentePublicId = null, string? ExistenteUrl = null);

/// <summary>
/// Teste K2: faz um POST assinado REAL com <c>simulacao=true</c> ao endpoint de criação do LicitaCore e interpreta a
/// resposta (responsável resolvido, possíveis duplicatas, erros). O LicitaCore não grava nada em simulação
/// (nem recibo), e este lado também não grava. Roda mesmo com LICITACORE_PROCESSOS_ATIVO desligada: é o teste que
/// se faz antes de ligar. O certame enviado é fictício e marcado como tal.
/// </summary>
public static class DiagnosticoCertames
{
    /// <summary>CNPJ de teste com DV válido (00.000.000/0001-91), usado quando a pessoa não informa outro.</summary>
    public const string CnpjPadrao = "00000000000191";

    public static async Task<ResultadoDiagnostico> ExecutarAsync(
        LicitaCoreClient client, Guid companyId, string localTenantId, string? email, string? identidade, string? nome,
        string? cnpj, DateTimeOffset agora, CancellationToken ct)
    {
        var cnpjUsado = string.IsNullOrWhiteSpace(cnpj) ? CnpjPadrao : Cnpj.Normalizar(cnpj);
        if (!Cnpj.Valido(cnpjUsado))
            return Falha("CNPJ de teste inválido.", null, "INVALID_CNPJ", cnpjUsado, localTenantId);

        var processoId = Guid.NewGuid();
        var dados = new DadosCertame(
            companyId, processoId, null, "participar",
            "diagnostico", null, $"diagnostico-{agora:yyyyMMddHHmmss}", null,
            localTenantId,
            string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(identidade) ? "nenhum" : "solicitante", email, identidade, nome,
            cnpjUsado, "Órgão de teste (diagnóstico do Compras Monitor)", null, null, ResolucaoCnpjOrgao.FonteInformado,
            "Diagnóstico de integração (simulação)", "Teste de conexão feito pelo Compras Monitor. Nada é gravado.", null, null, null, null,
            new Dictionary<string, DateTimeOffset?>(), [], ["datas"], agora);

        return await SimularAsync(client, dados, ct);
    }

    /// <summary>
    /// POST de criação com <c>simulacao=true</c> para um certame já montado (diagnóstico ou migração) e a resposta
    /// interpretada. O LicitaCore não grava nada; falha (rede, 4xx, 5xx) volta como resultado, nunca como exceção.
    /// </summary>
    public static async Task<ResultadoDiagnostico> SimularAsync(LicitaCoreClient client, DadosCertame dados, CancellationToken ct)
    {
        var corpo = PayloadCertame.Montar(dados, simulacao: true);
        var cnpjUsado = dados.OrgaoCnpj;
        var localTenantId = dados.LocalTenantId;
        try
        {
            var resposta = await client.EnviarAsync(corpo, PayloadCertame.ChaveIdempotencia(dados.ProcessId, corpo), DateTimeOffset.UtcNow, ct);
            var json = resposta.Json;
            var duplicatas = (json?["possiveis_duplicatas"] as JsonArray ?? new JsonArray())
                .Select(d => new DuplicataDiagnostico(Texto(d?["titulo"]), Texto(d?["oportunidade_public_id"]), Texto(d?["motivo"])))
                .ToList();
            var avisos = (json?["avisos"] as JsonArray ?? new JsonArray()).Select(a => Texto(a)).Where(a => !string.IsNullOrEmpty(a)).Select(a => a!).ToList();
            return new ResultadoDiagnostico(
                Sucesso: true, StatusHttp: 200, Codigo: Texto(json?["status"]), Erro: null,
                ResponsavelNome: Texto(json?["responsavel"]?["nome"]), ResponsavelOrigem: Texto(json?["responsavel"]?["origem"]),
                SellerUserId: Longo(json?["responsavel"]?["seller_user_id"]), AssignedTo: Longo(json?["responsavel"]?["assigned_to"]),
                ContaId: Longo(json?["conta"]?["id"]), ContaCriada: Booleano(json?["conta"]?["criada"]),
                ExisteOportunidade: json?["existente"] is JsonObject || (json?["existente"] is JsonValue ex && ex.TryGetValue<bool>(out var existe) && existe),
                Duplicatas: duplicatas, Avisos: avisos, CnpjUsado: cnpjUsado, TenantUsado: localTenantId,
                ExistentePublicId: Texto((json?["existente"] as JsonObject)?["oportunidade_public_id"]),
                ExistenteUrl: PayloadCertame.UrlHttp(Texto((json?["existente"] as JsonObject)?["url"]), 1000));
        }
        catch (LicitaCoreException ex)
        {
            return Falha(ex.Message, ex.Status is { } s ? (int)s : null, ex.Codigo, cnpjUsado, localTenantId);
        }
    }

    private static ResultadoDiagnostico Falha(string erro, int? status, string? codigo, string cnpj, string tenant) =>
        new(false, status, codigo, erro, null, null, null, null, null, null, false, [], [], cnpj, tenant);

    private static string? Texto(JsonNode? no) => no is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static long? Longo(JsonNode? no) => no is JsonValue v && v.TryGetValue<long>(out var l) ? l : null;
    private static bool? Booleano(JsonNode? no) => no is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
}
