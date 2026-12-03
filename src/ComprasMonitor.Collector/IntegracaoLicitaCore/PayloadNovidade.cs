using System.Text.Json;
using System.Text.Json.Nodes;

namespace ComprasMonitor.Collector.IntegracaoLicitaCore;

/// <summary>Dados do acompanhamento que vão no envelope de toda novidade.</summary>
public sealed record EnvelopeNovidade(
    Guid CompanyId, Guid ProcessId, string LocalTenantId, IReadOnlyList<string> Capacidades,
    DateTimeOffset UltimoAcompanhamentoEm, string Situacao);

/// <summary>
/// Payload v1 de POST .../certames/novidades (uma novidade por requisição). O texto de esclarecimento e de mensagem
/// vai só no corpo HTTP e no banco — nunca em log. O corpo da revisão fica congelado em
/// <c>NovidadeLicitaCore.PayloadJson</c>, então a retentativa reenvia exatamente o mesmo corpo (mesma chave).
/// </summary>
public static class PayloadNovidade
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static string Montar(
        EnvelopeNovidade e, string eventoId, int revisao, string tipo, bool importada, DateTimeOffset? ocorridaEm,
        string titulo, string? resumo, string? texto, string? url, JsonObject dados)
    {
        var payload = new
        {
            Versao = 1,
            Origem = new { Sistema = "comprasmonitor", EmpresaId = e.CompanyId, ProcessoId = e.ProcessId },
            Destino = new { Sistema = "licitacore", TenantId = e.LocalTenantId },
            Acompanhamento = new
            {
                e.Capacidades,
                UltimoAcompanhamentoEm = DatasCertame.Iso(e.UltimoAcompanhamentoEm),
                e.Situacao,
            },
            Novidade = new
            {
                EventoId = eventoId,
                Revisao = revisao,
                Tipo = tipo,
                Importada = importada,
                OcorridaEm = DatasCertame.Iso(ocorridaEm),
                Titulo = PayloadCertame.Cortar(titulo, 255) ?? "Novidade do portal",
                Resumo = PayloadCertame.Cortar(resumo, 1000),
                Texto = PayloadCertame.Cortar(texto, 20000),
                Url = PayloadCertame.UrlHttp(url, 2000),
                Dados = dados,
            },
        };
        return JsonSerializer.Serialize(payload, Json);
    }

    /// <summary>Chave de idempotência da novidade: sha256("novidade:" + EventoId + ":" + Revisao + ":" + sha256(corpo)).</summary>
    public static string ChaveIdempotencia(string eventoId, int revisao, string payload) =>
        PayloadCertame.Sha256Hex($"novidade:{eventoId}:{revisao}:{PayloadCertame.Sha256Hex(payload)}");

    public static string EventoId(Guid processId, string tipo, string chaveOrigem) =>
        PayloadCertame.Sha256Hex($"{processId:N}:{tipo}:{chaveOrigem}");
}
