# Integração 3IPCloud (BillingCore, AuthCore, SupportCore)

O Compras Monitor segue o protocolo `3ip-integracao/1` (`D:\Projetos\3ip-integracao\PROTOCOLO.md`).
Tudo parte do BillingCore: ele vende, provisiona e configura; o Compras Monitor só aceita pacotes
assinados por ele.

## Configuração manual (uma vez, `web.env`)

```env
BILLINGCORE_CHAVE_PUBLICA=<Ed25519, 32 bytes em base64 — impressa por `php artisan billing:integracao-chaves`>
URL_PUBLICA=https://monitor.3ipcloud.com.br
```

As credenciais do BillingCore, do AuthCore e do SupportCore chegam no pacote e ficam em
`IntegracoesConfig`, protegidas por Data Protection (volume `comprasmonitor_web_keys` — sem ele o
pacote precisa ser reenviado). Não há `INTEGRACAO_CHAVE`: o Data Protection cumpre esse papel.

## Rotas (`Web/Infrastructure/Integracao3ip/`)

| Rota | Quem chama | Autenticação |
| --- | --- | --- |
| `GET /v1/integracao/manifesto` | BillingCore (página Integrações) | pública |
| `POST /v1/integracao/configuracao` | BillingCore | Ed25519 + janela 5 min + nonce único |
| `POST /v1/integracao/billingcore/eventos` | BillingCore (provisionamento) | Bearer `token_servico` + HMAC |
| `POST /v1/integracao/billingcore/entitlements` | BillingCore | Bearer `token_webhook` |
| `GET /auth/authcore`, `GET /signin-authcore` | navegador | AuthCore (código + JWT RS256) |

## Provisionamento

- `tenant.provision_requested`: cria a empresa e o admin (sem senha utilizável; entra pelo AuthCore
  ou redefinição). Empresa já existente com o mesmo CNPJ e sem vínculo é **adotada**. Responde
  `local_tenant_id` = `Companies.Id`.
- `plan.changed` e o push de entitlements atualizam `AssinaturasEmpresas`: status, prazos,
  recursos e `produtos_vinculados` (os outros produtos do mesmo cliente, com o tenant de cada um).
- Idempotente por `event_id` (`IntegracoesEventos`).

### Troca do responsável de acesso

`tenant.admin_changed` recebe o novo administrador definido pelo BillingCore/AuthCore. Exige
Bearer + HMAC, ULIDs de tenant/identidade/operação, versão positiva e produto `comprasmonitor`.
A empresa já deve existir e seu tenant AuthCore deve conferir. Usuário de outra empresa,
inativo, demo ou associado a outra identidade é recusado com 409; empresa desconhecida retorna
404 e payload inválido, 422. O usuário anterior e seu acesso são preservados.

A escrita ocorre em contexto da empresa com transação e lock do espelho da assinatura.
`ResponsavelVersao`, `ResponsavelIdentidadeId` e `ResponsavelOperacaoId` são aditivos e não alteram
status, cobrança ou entitlements. Evento e usuário são salvos juntos; replay confere hash do
corpo e devolve o recibo `synchronized`, operação, identidade e tenant local. HTTP 200 de evento
ignorado não é confirmação de sincronização. A migration `AddResponsavelIntegrado` deve ser
aplicada antes da nova imagem. O BillingCore só pode liberar este produto após essa publicação.

## Destinos da coleta de órgãos

O Compras Monitor não tem base de clientes: só coleta se houver destino. Destino = empresa com
assinatura `active`/`overdue` e um produto vinculado: LicitaCore (preferido) ou ARP Mailer. Com os
dois, só o LicitaCore recebe (o ARP Mailer usa a lista dele). Entrega por órgão, payload v2
(`EntregaOrgaos`), reenviada só quando o conteúdo muda. O ARP Mailer recebe o mesmo payload em
`{ARPMAILER_URL}/v1/integracao/comprasmonitor/orgaos` (`ARPMAILER_URL` = `https://arpmailer.3ipcloud.com.br`, `ARPMAILER_TOKEN`,
`ARPMAILER_HMAC_SECRET` no `web.env`; lá, `COMPRASMONITOR_INTEGRATION_*` com os mesmos valores);
destino sem credencial configurada fica de fora, com aviso no log. Envio legado por edital ao tenant fixo
continua enquanto `EXTRACAO_ENVIO_LEGADO` não for `false`.

## SupportCore

- Incidente automático: todo log `Error` com exceção (exceto EF/ASP.NET/HttpClient), deduplicado
  por hora, sem a mensagem da exceção (LGPD) — `SupportCoreLoggerProvider`.
- Chamado do usuário: tela **Suporte** (dúvida, sugestão, funcionalidade, erro), gravado em
  `ChamadosSuporte` e reenviado se o SupportCore estiver fora.

## AuthCore

Login "Entrar com a conta 3IPCloud" em paralelo ao login com senha. Só entra usuário ativo já
cadastrado no Compras Monitor (pela identidade `sub` ou, no primeiro login, pelo e-mail). Se a
empresa tem tenant do AuthCore espelhado, o `tenant_id` do token precisa bater. O `redirect_uri`
cadastrado no AuthCore é `{URL_PUBLICA}/signin-authcore` (vem do manifesto).
