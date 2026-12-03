using Microsoft.Extensions.Configuration;

namespace ComprasMonitor.Collector.Extracao;

/// <summary>
/// Configuração do extrator de dados de editais — variáveis de ambiente (web.env no VPS) ou
/// user-secrets. Desligado por padrão (feature flag EXTRACAO_ATIVA): ligar é decisão de deploy.
/// A sincronização com o LicitaCore só roda com URL, token e segredo HMAC preenchidos.
/// <see cref="EnvioLegado"/>: envio por edital ao tenant fixo do LicitaCore (antes dos destinos
/// vindos do BillingCore); desligar quando o LicitaCore aceitar o payload v2 por tenant.
/// </summary>
public sealed record ExtracaoOptions(
    bool Ativa,
    int Concorrencia,
    long TamanhoMaximoBytes,
    long DescompactadoMaximoBytes,
    int MaxArquivosPorEdital,
    int MaxPaginasPdf,
    TimeSpan TimeoutDownload,
    TimeSpan TimeoutLeitura,
    int MaxTentativas,
    int LoteEnfileiramento,
    string PastaTemporaria,
    string? LicitaCoreUrl,
    string? LicitaCoreToken,
    string? LicitaCoreSegredo,
    bool EnvioLegado = true,
    string? ArpMailerUrl = null,
    string? ArpMailerToken = null,
    string? ArpMailerSegredo = null)
{
    public bool LicitaCoreConfigurado =>
        !string.IsNullOrWhiteSpace(LicitaCoreUrl) && !string.IsNullOrWhiteSpace(LicitaCoreToken) && !string.IsNullOrWhiteSpace(LicitaCoreSegredo);

    /// <summary>Entrega ao ARP Mailer (app/recebimento_orgaos.py do ARP Mailer em Python): URL base, ex. https://arpmailer.3ipcloud.com.br.</summary>
    public bool ArpMailerConfigurado =>
        !string.IsNullOrWhiteSpace(ArpMailerUrl) && !string.IsNullOrWhiteSpace(ArpMailerToken) && !string.IsNullOrWhiteSpace(ArpMailerSegredo);

    public static ExtracaoOptions From(IConfiguration config) => new(
        Ativa: bool.TryParse(config["EXTRACAO_ATIVA"], out var ativa) && ativa,
        Concorrencia: Inteiro(config["EXTRACAO_CONCORRENCIA"], 2, 1, 8),
        TamanhoMaximoBytes: Inteiro(config["EXTRACAO_TAMANHO_MAXIMO_MB"], 30, 1, 200) * 1024L * 1024,
        DescompactadoMaximoBytes: Inteiro(config["EXTRACAO_DESCOMPACTADO_MAXIMO_MB"], 150, 1, 1000) * 1024L * 1024,
        MaxArquivosPorEdital: Inteiro(config["EXTRACAO_MAX_ARQUIVOS"], 8, 1, 50),
        MaxPaginasPdf: Inteiro(config["EXTRACAO_MAX_PAGINAS_PDF"], 400, 1, 5000),
        TimeoutDownload: TimeSpan.FromSeconds(Inteiro(config["EXTRACAO_TIMEOUT_DOWNLOAD_SEGUNDOS"], 90, 5, 600)),
        TimeoutLeitura: TimeSpan.FromSeconds(Inteiro(config["EXTRACAO_TIMEOUT_LEITURA_SEGUNDOS"], 60, 5, 600)),
        MaxTentativas: Inteiro(config["EXTRACAO_MAX_TENTATIVAS"], 4, 1, 20),
        LoteEnfileiramento: Inteiro(config["EXTRACAO_LOTE_ENFILEIRAMENTO"], 500, 1, 10000),
        PastaTemporaria: string.IsNullOrWhiteSpace(config["EXTRACAO_PASTA_TEMPORARIA"])
            ? Path.Combine(Path.GetTempPath(), "comprasmonitor-extracao")
            : config["EXTRACAO_PASTA_TEMPORARIA"]!,
        LicitaCoreUrl: config["LICITACORE_URL"],
        LicitaCoreToken: config["LICITACORE_TOKEN"],
        LicitaCoreSegredo: config["LICITACORE_HMAC_SECRET"],
        EnvioLegado: !bool.TryParse(config["EXTRACAO_ENVIO_LEGADO"], out var legado) || legado,
        ArpMailerUrl: config["ARPMAILER_URL"],
        ArpMailerToken: config["ARPMAILER_TOKEN"],
        ArpMailerSegredo: config["ARPMAILER_HMAC_SECRET"]);

    private static int Inteiro(string? valor, int padrao, int min, int max) =>
        int.TryParse(valor, out var v) ? Math.Clamp(v, min, max) : padrao;
}
