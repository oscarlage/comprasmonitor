using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ComprasMonitor.Domain.Connectors;
using ComprasMonitor.Domain.Entities;

namespace ComprasMonitor.Collector.Integracao.Cowork;

/// <summary>Chave do certame e processo.json do contrato com o Cowork (docs/integracao/cowork.md,
/// seções 3 e 4). Funções puras — testadas contra fixture.</summary>
public static class ProcessoCowork
{
    public const string SchemaVersion = "1.0";
    private static readonly TimeSpan Brasilia = TimeSpan.FromHours(-3);

    /// <summary>Dados do processo usados na chave/processo.json; <see cref="Portal"/> é o portal
    /// do conector (null para PNCP/Compras.gov).</summary>
    public sealed record Dados(Process Processo, string? Portal);

    /// <summary>
    /// "{uasg}-{MOD}-{numero}-{ano}". UASG = a do Compras.gov ou, nos processos PNCP, o código da
    /// unidade. Processo de conector (sem UASG): o portal no lugar da UASG e o número do processo
    /// sem caracteres especiais. Null = faltam dados (processo PNCP ainda não consultado).
    /// </summary>
    public static string? Chave(Dados dados)
    {
        var p = dados.Processo;
        var mod = Modalidade(dados);
        if (dados.Portal is { } portal)
        {
            var numero = Limpar(NumeroProcesso(p) ?? "");
            return numero.Length == 0 ? null : $"{Limpar(portal)}-{mod}-{numero}-{p.Ano}";
        }
        var uasg = p.Uasg > 0 ? p.Uasg.ToString(CultureInfo.InvariantCulture) : p.PncpUnidadeCodigo?.Trim();
        var num = Numero(p);
        if (string.IsNullOrEmpty(uasg) || num is null || p.Ano <= 0) return null;
        return $"{Limpar(uasg)}-{mod}-{num}-{p.Ano}";
    }

    /// <summary>Enum de modalidade do contrato: PE, CC, DL, IN, CP, RDC, SESI_SENAI, OUTRA.</summary>
    public static string Modalidade(Dados dados)
    {
        // Portais do Sistema S (federações, SESI/SENAI-SP) seguem regulamento próprio. CELIC-RS é órgão público.
        if (dados.Portal is { } portal && portal != PortalIds.CelicRs)
            return "SESI_SENAI";
        var p = dados.Processo;
        switch (p.ModalidadeCodigo)
        {
            case 5: return "PE";
            case 3: return "CC";
            case 6: return "DL";
            case 7: return "IN";
        }
        var nome = SemAcento(p.PncpModalidadeNome ?? p.Title ?? "").ToLowerInvariant();
        if (nome.Contains("pregao")) return "PE";
        if (nome.Contains("concorrencia")) return "CC";
        if (nome.Contains("dispensa")) return "DL";
        if (nome.Contains("inexigibilidade")) return "IN";
        if (nome.Contains("consulta publica")) return "CP";
        if (nome.Contains("regime diferenciado") || nome.Contains("rdc")) return "RDC";
        return "OUTRA";
    }

    /// <summary>Número da compra sem zeros à esquerda e sem o "/ano" (PNCP "00052/2026" → "52").</summary>
    private static string? Numero(Process p)
    {
        if (p.Numero > 0) return p.Numero.ToString(CultureInfo.InvariantCulture);
        var bruto = p.PncpNumeroCompra?.Split('/')[0];
        var limpo = Limpar(bruto ?? "").TrimStart('0');
        return limpo.Length == 0 ? null : limpo;
    }

    private static string? NumeroProcesso(Process p) =>
        p.Sources.FirstOrDefault()?.ExternalProcessId ?? p.Title;

    private static string Limpar(string valor) =>
        new(SemAcento(valor).Where(char.IsAsciiLetterOrDigit).ToArray());

    private static string SemAcento(string valor) =>
        new(valor.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());

    public sealed record Arquivo(string Nome, string? TipoPncp, string? PublicadoEm, string Sha256, string UrlOrigem);

    public static string Json(Dados dados, string chave, string motivo, int versaoDocumentos, string empresa,
        IReadOnlyList<Arquivo> arquivos, DateTimeOffset enviadoEm)
    {
        var p = dados.Processo;
        var portal = dados.Portal;
        var doc = new ProcessoJson(
            SchemaVersion, "comprasmonitor", p.Id.ToString(), chave, p.PncpId, motivo, versaoDocumentos,
            Iso(enviadoEm), empresa,
            new OrgaoJson(p.OrgaoNome, p.Uasg > 0 ? p.Uasg.ToString(CultureInfo.InvariantCulture) : p.PncpUnidadeCodigo,
                p.PncpUf ?? (portal is not null ? PortalIds.UfDoPortal.GetValueOrDefault(portal) : null), null),
            new CertameJson(
                Modalidade(dados),
                portal is null ? Numero(p) : NumeroProcesso(p),
                p.Ano > 0 ? p.Ano : null,
                portal is null ? null : p.Sources.FirstOrDefault()?.ExternalProcessId,
                portal ?? PortalDoLink(p.PncpUrl) ?? (p.ComprasGovId is not null ? "compras.gov.br" : null),
                Iso(Data(p.PncpAberturaProposta ?? p.PeriodoPropostaInicioTexto)),
                Iso(Data(p.PncpEncerramentoProposta ?? p.PeriodoPropostaFimTexto)),
                null),
            arquivos.Select(a => new ArquivoJson(a.Nome, a.TipoPncp, a.PublicadoEm, a.Sha256, a.UrlOrigem)).ToList(),
            null);
        return JsonSerializer.Serialize(doc, Opcoes);
    }

    /// <summary>Data como gravada pela fonte (sem fuso = horário de Brasília): ISO do PNCP
    /// ("2026-09-30T13:00:00") ou o formato da tela ("30/09/2026 13:00").</summary>
    public static DateTimeOffset? Data(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        string[] formatos = ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd", "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy"];
        if (DateTime.TryParseExact(texto.Trim(), formatos, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return new DateTimeOffset(local, Brasilia);
        return DateTimeOffset.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.None, out var comFuso) ? comFuso : null;
    }

    private static string? Iso(DateTimeOffset? d) => d?.ToOffset(Brasilia).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    private static string? PortalDoLink(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.Host.StartsWith("www.") ? u.Host[4..] : u.Host) : null;

    private static readonly JsonSerializerOptions Opcoes = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private sealed record ProcessoJson(
        [property: JsonPropertyName("schema_version")] string SchemaVersion,
        [property: JsonPropertyName("origem")] string Origem,
        [property: JsonPropertyName("comprasmonitor_id")] string ComprasmonitorId,
        [property: JsonPropertyName("chave")] string Chave,
        [property: JsonPropertyName("pncp_id")] string? PncpId,
        [property: JsonPropertyName("motivo")] string Motivo,
        [property: JsonPropertyName("versao_documentos")] int VersaoDocumentos,
        [property: JsonPropertyName("enviado_em")] string? EnviadoEm,
        [property: JsonPropertyName("empresa")] string Empresa,
        [property: JsonPropertyName("orgao")] OrgaoJson Orgao,
        [property: JsonPropertyName("certame")] CertameJson Certame,
        [property: JsonPropertyName("arquivos")] List<ArquivoJson> Arquivos,
        [property: JsonPropertyName("observacoes")] string? Observacoes);

    private sealed record OrgaoJson(
        [property: JsonPropertyName("nome")] string? Nome,
        [property: JsonPropertyName("uasg")] string? Uasg,
        [property: JsonPropertyName("uf")] string? Uf,
        [property: JsonPropertyName("municipio")] string? Municipio);

    private sealed record CertameJson(
        [property: JsonPropertyName("modalidade")] string Modalidade,
        [property: JsonPropertyName("numero")] string? Numero,
        [property: JsonPropertyName("ano")] int? Ano,
        [property: JsonPropertyName("processo")] string? Processo,
        [property: JsonPropertyName("portal")] string? Portal,
        [property: JsonPropertyName("abertura_propostas")] string? AberturaPropostas,
        [property: JsonPropertyName("encerramento_propostas")] string? EncerramentoPropostas,
        [property: JsonPropertyName("srp")] bool? Srp);

    private sealed record ArquivoJson(
        [property: JsonPropertyName("nome")] string Nome,
        [property: JsonPropertyName("tipo_pncp")] string? TipoPncp,
        [property: JsonPropertyName("publicado_em")] string? PublicadoEm,
        [property: JsonPropertyName("sha256")] string Sha256,
        [property: JsonPropertyName("url_origem")] string UrlOrigem);
}
