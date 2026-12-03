using System.Text;
using ComprasMonitor.Collector.Integracao.Cowork;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ComprasMonitor.UnitTests;

/// <summary>Só roda com GOOGLE_OAUTH_CLIENT_ID/SECRET/REFRESH_TOKEN e DRIVE_TEST_ROOT_FOLDER_ID
/// (uma pasta de TESTE no Drive, nunca a "Edital Redes") no ambiente. Cria uma subpasta por
/// execução e não apaga nada — a integração nunca apaga no Drive.</summary>
public sealed class DriveFactAttribute : FactAttribute
{
    public DriveFactAttribute()
    {
        if (DriveClientIntegrationTests.Opcoes() is null)
            Skip = "Drive de teste não configurado (DRIVE_TEST_ROOT_FOLDER_ID + credenciais OAuth).";
    }
}

public class DriveClientIntegrationTests
{
    internal static CoworkOptions? Opcoes()
    {
        var config = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var opcoes = CoworkOptions.From(config) with { Ativa = true, RootFolderId = config["DRIVE_TEST_ROOT_FOLDER_ID"] };
        return opcoes.Configurada ? opcoes : null;
    }

    [DriveFact]
    public async Task PastaUploadReuploadEDownload()
    {
        var opcoes = Opcoes()!;
        var drive = new GoogleDriveClient(opcoes, new DriveAuthState(), NullLogger<GoogleDriveClient>.Instance);
        var ct = CancellationToken.None;

        var nome = $"teste-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
        var pasta = await drive.EnsureFolderAsync(opcoes.RootFolderId!, nome, ct);
        Assert.Equal(pasta, await drive.EnsureFolderAsync(opcoes.RootFolderId!, nome, ct));

        var primeiro = await drive.UploadAsync(pasta, "processo.json", new MemoryStream("{\"v\":1}"u8.ToArray()), "application/json", ct);
        var segundo = await drive.UploadAsync(pasta, "processo.json", new MemoryStream("{\"v\":2}"u8.ToArray()), "application/json", ct);
        Assert.Equal(primeiro.Id, segundo.Id);
        Assert.Single(await drive.ListChildrenAsync(pasta, ct));
        Assert.Equal("{\"v\":2}", Encoding.UTF8.GetString(await drive.DownloadAsync(segundo.Id, ct)));
        Assert.NotNull(await drive.WebViewLinkAsync(pasta, ct));
        Assert.False(string.IsNullOrEmpty(await drive.GetStartPageTokenAsync(ct)));
    }
}
