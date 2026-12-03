using Microsoft.Extensions.Configuration;

namespace ComprasMonitor.Collector.Integracao.Cowork;

/// <summary>
/// Configuração da integração com o Cowork via Google Drive — só por variáveis de ambiente /
/// secrets, nunca no código (ver docs/integracao/cowork.md). OAuth de usuário (conta Google
/// pessoal): Service Account não tem cota no "Meu Drive" de conta pessoal.
/// </summary>
public sealed record CoworkOptions(
    bool Ativa,
    string? ClientId,
    string? ClientSecret,
    string? RefreshToken,
    string? RootFolderId,
    TimeSpan SyncInterval)
{
    /// <summary>Ativa e com tudo que o Drive precisa preenchido.</summary>
    public bool Configurada => Ativa
        && !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret)
        && !string.IsNullOrWhiteSpace(RefreshToken) && !string.IsNullOrWhiteSpace(RootFolderId);

    public static CoworkOptions From(IConfiguration config) => new(
        Ativa: bool.TryParse(config["INTEGRACAO_COWORK_ATIVA"], out var ativa) && ativa,
        ClientId: config["GOOGLE_OAUTH_CLIENT_ID"],
        ClientSecret: config["GOOGLE_OAUTH_CLIENT_SECRET"],
        RefreshToken: config["GOOGLE_OAUTH_REFRESH_TOKEN"],
        RootFolderId: config["DRIVE_ROOT_FOLDER_ID"],
        SyncInterval: TimeSpan.FromMinutes(int.TryParse(config["DRIVE_SYNC_INTERVAL_MINUTES"], out var min) && min > 0 ? min : 10));
}
