using System.Net;
using Google;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using Microsoft.Extensions.Logging;
using DriveFile = Google.Apis.Drive.v3.Data.File;

namespace ComprasMonitor.Collector.Integracao.Cowork;

public sealed record DriveItem(string Id, string Name, string MimeType, IReadOnlyList<string> Parents, string? WebViewLink, DateTimeOffset? ModifiedTime);

public sealed record DriveChange(string FileId, bool Removed, DriveItem? File);

public sealed record DriveChangesPage(IReadOnlyList<DriveChange> Changes, string? NextPageToken, string? NewStartPageToken);

/// <summary>Operações de Drive usadas pela integração Cowork. Interface para os jobs serem
/// testados sem o Google. Nada aqui apaga arquivo — a integração nunca apaga no Drive.</summary>
public interface IDriveClient
{
    Task<string> EnsureFolderAsync(string parentId, string name, CancellationToken ct);
    Task<DriveItem?> FindChildAsync(string parentId, string name, CancellationToken ct);
    /// <summary>Cria o arquivo; se já existir um com o mesmo nome na pasta, substitui o conteúdo.</summary>
    Task<DriveItem> UploadAsync(string parentId, string name, Stream content, string mimeType, CancellationToken ct);
    Task<byte[]> DownloadAsync(string fileId, CancellationToken ct);
    Task<IReadOnlyList<DriveItem>> ListChildrenAsync(string folderId, CancellationToken ct);
    Task<DriveItem?> GetAsync(string fileId, CancellationToken ct);
    Task<DriveChangesPage> GetChangesAsync(string pageToken, CancellationToken ct);
    Task<string> GetStartPageTokenAsync(CancellationToken ct);
    Task<string?> WebViewLinkAsync(string fileId, CancellationToken ct);
}

/// <summary>Falha de autorização do Google (refresh token revogado/expirado — invalid_grant).
/// O painel mostra "Reautorizar Google Drive" (ver DriveAuthState).</summary>
public sealed class DriveAuthException(string message, Exception inner) : Exception(message, inner);

/// <summary>Último resultado de autenticação no Drive, para o alerta do painel. Singleton.</summary>
public sealed class DriveAuthState
{
    public string? Erro { get; private set; }
    public DateTimeOffset? UltimoSucesso { get; private set; }
    public void Ok() { Erro = null; UltimoSucesso = DateTimeOffset.UtcNow; }
    public void Falhou(string erro) => Erro = erro;
}

/// <summary>
/// Google Drive v3 com OAuth de usuário (refresh token). Retry exponencial em 429/5xx e falha de
/// rede. Escopo "drive" (não "drive.file"): precisa ler o que o Cowork / Drive para desktop cria.
/// </summary>
public sealed class GoogleDriveClient : IDriveClient
{
    private const string FolderMime = "application/vnd.google-apps.folder";
    private const string Campos = "id, name, mimeType, parents, webViewLink, modifiedTime";
    private const int Tentativas = 5;

    private readonly DriveService _drive;
    private readonly DriveAuthState _auth;
    private readonly ILogger _logger;

    public GoogleDriveClient(CoworkOptions options, DriveAuthState auth, ILogger<GoogleDriveClient> logger)
    {
        _auth = auth;
        _logger = logger;
        var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = new ClientSecrets { ClientId = options.ClientId, ClientSecret = options.ClientSecret },
            Scopes = [DriveService.Scope.Drive]
        });
        var credential = new UserCredential(flow, "comprasmonitor", new TokenResponse { RefreshToken = options.RefreshToken });
        _drive = new DriveService(new BaseClientService.Initializer { HttpClientInitializer = credential, ApplicationName = "ComprasMonitor" });
    }

    public async Task<string> EnsureFolderAsync(string parentId, string name, CancellationToken ct)
    {
        var existente = await FindChildAsync(parentId, name, ct);
        if (existente is not null && existente.MimeType == FolderMime)
            return existente.Id;
        var criada = await ExecutarAsync(() =>
        {
            var req = _drive.Files.Create(new DriveFile { Name = name, MimeType = FolderMime, Parents = [parentId] });
            req.Fields = Campos;
            return req.ExecuteAsync(ct);
        }, ct);
        return criada.Id;
    }

    public async Task<DriveItem?> FindChildAsync(string parentId, string name, CancellationToken ct)
    {
        var resultado = await ExecutarAsync(() =>
        {
            var req = _drive.Files.List();
            req.Q = $"'{Escape(parentId)}' in parents and name = '{Escape(name)}' and trashed = false";
            req.Fields = $"files({Campos})";
            req.PageSize = 10;
            return req.ExecuteAsync(ct);
        }, ct);
        return resultado.Files.Select(ToItem).FirstOrDefault();
    }

    public async Task<DriveItem> UploadAsync(string parentId, string name, Stream content, string mimeType, CancellationToken ct)
    {
        var existente = await FindChildAsync(parentId, name, ct);
        var inicio = content.CanSeek ? content.Position : 0;
        var arquivo = await ExecutarAsync(async () =>
        {
            if (content.CanSeek) content.Position = inicio;
            Google.Apis.Upload.IUploadProgress progresso;
            Func<DriveFile?> resposta;
            if (existente is null)
            {
                var req = _drive.Files.Create(new DriveFile { Name = name, Parents = [parentId] }, content, mimeType);
                req.Fields = Campos;
                progresso = await req.UploadAsync(ct);
                resposta = () => req.ResponseBody;
            }
            else
            {
                var req = _drive.Files.Update(new DriveFile(), existente.Id, content, mimeType);
                req.Fields = Campos;
                progresso = await req.UploadAsync(ct);
                resposta = () => req.ResponseBody;
            }
            if (progresso.Exception is not null) throw progresso.Exception;
            return resposta()!;
        }, ct);
        return ToItem(arquivo);
    }

    public Task<byte[]> DownloadAsync(string fileId, CancellationToken ct) => ExecutarAsync(async () =>
    {
        using var ms = new MemoryStream();
        var progresso = await _drive.Files.Get(fileId).DownloadAsync(ms, ct);
        if (progresso.Exception is not null) throw progresso.Exception;
        return ms.ToArray();
    }, ct);

    public async Task<IReadOnlyList<DriveItem>> ListChildrenAsync(string folderId, CancellationToken ct)
    {
        var itens = new List<DriveItem>();
        string? pagina = null;
        do
        {
            var resultado = await ExecutarAsync(() =>
            {
                var req = _drive.Files.List();
                req.Q = $"'{Escape(folderId)}' in parents and trashed = false";
                req.Fields = $"nextPageToken, files({Campos})";
                req.PageSize = 200;
                req.PageToken = pagina;
                return req.ExecuteAsync(ct);
            }, ct);
            itens.AddRange(resultado.Files.Select(ToItem));
            pagina = resultado.NextPageToken;
        } while (pagina is not null);
        return itens;
    }

    public async Task<DriveItem?> GetAsync(string fileId, CancellationToken ct)
    {
        try
        {
            var arquivo = await ExecutarAsync(() =>
            {
                var req = _drive.Files.Get(fileId);
                req.Fields = Campos;
                return req.ExecuteAsync(ct);
            }, ct);
            return ToItem(arquivo);
        }
        catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<DriveChangesPage> GetChangesAsync(string pageToken, CancellationToken ct)
    {
        var resultado = await ExecutarAsync(() =>
        {
            var req = _drive.Changes.List(pageToken);
            req.Fields = $"nextPageToken, newStartPageToken, changes(fileId, removed, file({Campos}))";
            req.PageSize = 500;
            req.IncludeRemoved = true;
            return req.ExecuteAsync(ct);
        }, ct);
        return new DriveChangesPage(
            resultado.Changes.Select(c => new DriveChange(c.FileId, c.Removed ?? false, c.File is null ? null : ToItem(c.File))).ToList(),
            resultado.NextPageToken, resultado.NewStartPageToken);
    }

    public async Task<string> GetStartPageTokenAsync(CancellationToken ct) =>
        (await ExecutarAsync(() => _drive.Changes.GetStartPageToken().ExecuteAsync(ct), ct)).StartPageTokenValue;

    public async Task<string?> WebViewLinkAsync(string fileId, CancellationToken ct) => (await GetAsync(fileId, ct))?.WebViewLink;

    /// <summary>Retry exponencial (1s, 2s, 4s, 8s) em 429/5xx/rede; invalid_grant vira DriveAuthException.</summary>
    private async Task<T> ExecutarAsync<T>(Func<Task<T>> acao, CancellationToken ct)
    {
        for (var tentativa = 1; ; tentativa++)
        {
            try
            {
                var resultado = await acao();
                _auth.Ok();
                return resultado;
            }
            catch (TokenResponseException ex)
            {
                var msg = $"Autorização do Google Drive recusada ({ex.Error?.Error}): reautorize com tools/ObterRefreshToken.";
                _auth.Falhou(msg);
                throw new DriveAuthException(msg, ex);
            }
            catch (Exception ex) when (tentativa < Tentativas && Transitorio(ex) && !ct.IsCancellationRequested)
            {
                var espera = TimeSpan.FromSeconds(Math.Pow(2, tentativa - 1)) + TimeSpan.FromMilliseconds(Random.Shared.Next(250));
                _logger.LogWarning(ex, "Drive: falha transitória (tentativa {Tentativa}), nova tentativa em {Espera}", tentativa, espera);
                await Task.Delay(espera, ct);
            }
        }
    }

    private static bool Transitorio(Exception ex) => ex switch
    {
        GoogleApiException g => g.HttpStatusCode is HttpStatusCode.TooManyRequests || (int)g.HttpStatusCode >= 500
            // Cota por usuário estourada vem como 403 rateLimitExceeded/userRateLimitExceeded.
            || g.HttpStatusCode == HttpStatusCode.Forbidden && g.Error?.Errors?.Any(e => e.Reason is "rateLimitExceeded" or "userRateLimitExceeded") == true,
        HttpRequestException => true,
        TaskCanceledException => true,
        _ => false
    };

    private static string Escape(string valor) => valor.Replace("\\", "\\\\").Replace("'", "\\'");

    private static DriveItem ToItem(DriveFile f) =>
        new(f.Id, f.Name, f.MimeType, f.Parents?.ToList() ?? [], f.WebViewLink, f.ModifiedTimeDateTimeOffset);
}
