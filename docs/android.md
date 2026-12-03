# App Android (Oportunidades + alertas)

O app é o próprio site empacotado como **TWA** (Trusted Web Activity, via
[Bubblewrap](https://github.com/GoogleChromeLabs/bubblewrap)): abre em tela cheia em
`/Oportunidades/Fortes`, usa o mesmo login e as mesmas telas. Os alertas chegam como notificação
do Android por **Web Push** (VAPID), sem Firebase.

## Como funciona

| Peça | Onde |
| --- | --- |
| Manifest do PWA, ícones | `wwwroot/manifest.webmanifest`, `wwwroot/icons/` |
| Service worker (mostra a notificação, abre o link, marca como ciente) | `wwwroot/sw.js` |
| Botão "Ativar notificações neste aparelho" | Meus Canais → `wwwroot/js/push.js` |
| Inscrição do aparelho (canal `Push`) | `PushEndpoint` — `/api/push/inscrever`, `/api/push/cancelar` |
| Envio (a cada 30 s, aes128gcm + VAPID) | `PushEntregaBackgroundService`, `WebPush.cs` |
| Vínculo APK ↔ domínio | `/.well-known/assetlinks.json` (`PushEndpoint.AssetLinks`) |

O aparelho recebe **os mesmos alertas que a regra manda por e-mail** (`AlertEngine`: regra com
`email` ou `push` em `Canais`). Severidade baixa nunca notifica; alerta com mais de 24 h não é
enviado; 404/410 do serviço de push desativa o canal (app desinstalado ou permissão revogada).

## Configuração (uma vez)

1. **Chaves VAPID** — gere e guarde como segredo (nunca no repositório):

   ```bash
   node -e "const e=require('crypto').createECDH('prime256v1');e.generateKeys();console.log('WebPush__PublicKey='+e.getPublicKey('base64url'));console.log('WebPush__PrivateKey='+e.getPrivateKey('base64url'))"
   ```

   Produção: acrescente as duas linhas ao `web.env` do VPS, mais
   `WebPush__Subject=mailto:<e-mail de contato>`. Local: `dotnet user-secrets set "WebPush:PublicKey" ...`
   (e `WebPush:PrivateKey`). Trocar as chaves invalida todas as inscrições — cada aparelho
   precisa ativar de novo.

2. **Keystore de assinatura do APK** — guarde fora do repositório e com backup: sem ele não há
   como publicar atualização do app.

3. **Digital Asset Links** — depois de gerar o keystore, pegue o SHA-256 dele
   (`keytool -list -v -keystore comprasmonitor.keystore`) e configure no `web.env`:

   ```
   Android__PackageName=br.com.ipcloud.comprasmonitor
   Android__Sha256Fingerprints=AB:CD:...   (vários separados por vírgula)
   ```

   Confira em `https://monitor.3ipcloud.com.br/.well-known/assetlinks.json`. Sem isso o app abre
   com a barra de endereço do Chrome.

## Gerar o APK

Exige o site já publicado com o manifest (o Bubblewrap lê a URL), Node e JDK 17
(o Bubblewrap oferece baixar o JDK e o Android SDK na primeira execução).

```bash
npm i -g @bubblewrap/cli
cd android
bubblewrap init --manifest https://monitor.3ipcloud.com.br/manifest.webmanifest   # aceite os valores de twa-manifest.json
bubblewrap build                                                                  # gera app-release-signed.apk
```

Instalação: copie o `app-release-signed.apk` para o celular e permita "instalar apps
desconhecidos". Abra o app, faça login e, em **Meus Canais**, toque em **Ativar notificações
neste aparelho**. O botão "Testar alerta" da mesma tela só testa o canal Sistema.

Os arquivos gerados pelo Bubblewrap (projeto Gradle, `*.apk`, `*.aab`, keystore) não entram
no git — ver `android/.gitignore`.
