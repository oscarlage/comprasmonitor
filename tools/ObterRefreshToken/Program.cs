// Obtém o refresh token do Google Drive para a integração Cowork (uma vez, na máquina do dono
// da conta). Uso:
//   dotnet run --project tools/ObterRefreshToken -- <client_id> <client_secret>
// Abre o navegador para autorizar (escopo drive, acesso offline) e imprime o refresh token, que
// vai em GOOGLE_OAUTH_REFRESH_TOKEN no web.env da VPS. Nada é gravado em disco.
// A tela de consentimento OAuth precisa estar "Em produção": em "Teste" o token expira em 7 dias.
using Google.Apis.Auth.OAuth2;
using Google.Apis.Drive.v3;
using Google.Apis.Util.Store;

if (args.Length < 2)
{
    Console.Error.WriteLine("Uso: dotnet run --project tools/ObterRefreshToken -- <client_id> <client_secret>");
    return 1;
}

var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
    new ClientSecrets { ClientId = args[0], ClientSecret = args[1] },
    [DriveService.Scope.Drive],
    user: "comprasmonitor",
    CancellationToken.None,
    // Store em memória: força o consentimento agora e não deixa token salvo na máquina.
    new NullDataStore());

if (string.IsNullOrEmpty(credential.Token.RefreshToken))
{
    Console.Error.WriteLine("O Google não devolveu refresh token. Remova o acesso do app em https://myaccount.google.com/permissions e rode de novo.");
    return 2;
}

Console.WriteLine();
Console.WriteLine("GOOGLE_OAUTH_REFRESH_TOKEN=" + credential.Token.RefreshToken);
return 0;
