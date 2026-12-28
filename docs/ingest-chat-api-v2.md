# Ingestão do chat pela extensão — rota `api/v2` (dez/2026)

## Sintoma em produção

Captura passiva da extensão, certame `15812205004492026`:

- URL: `/comprasnet-mensagem/api/v2/chat/15812205004492026?page=6`
- HTTP de origem: 206, corpo JSON válido
- Resposta do `POST /api/ingest/comprasgov`: `classificadoComo: "Desconhecido"`, `processado: false`, `novos: null`

## Causa

`ComprasGovIngestion.ClassifyUrl` só conhecia a rota mapeada originalmente
(`/comprasnet-mensagem/v2/chat/{id}`, COMPRASGOV_API_MAPEADA.md §4.5). A SPA passou a chamar o
serviço de mensagens sob o prefixo `api/`. A validação de origem e de identificador do endpoint
passava (a regex de ID procura `/chat/{id}`), o status 206 era aceito, o JSON era válido — mas
nenhum classificador batia, então a captura caía em `Desconhecido` antes de qualquer parse.
Consequências: nenhuma mensagem gravada, nenhum `ApiRequest` de chat, cobertura do chat sem data
e `LastSyncAt`/`SyncRun` não atualizados quando o lote só tinha chat.

A extensão não precisou de mudança: o prefiltro (`page-hook.js`) procura a substring
`comprasnet-mensagem` e o roteamento por certame (`background.js`) procura `/chat/{id}`, os dois
já cobrem a rota nova. O princípio de captura passiva foi mantido — nada novo é requisitado ao
portal.

## Correção

| Item | O que mudou |
| --- | --- |
| Classificador do chat | `(?:^\|/)comprasnet-mensagem/(?:api/)?v2/chat/{id}` com `/` final opcional e fim no `?` ou no fim da URL. A rota antiga continua aceita (capturas anteriores reprocessáveis). Subcaminhos (`/chat/{id}/anexos`) deixam de ser confundidos com página de chat. |
| URLs relativas | Todos os classificadores aceitam URL absoluta, relativa à raiz e relativa sem barra inicial. O endpoint já resolvia relativas contra `https://cnetmobile.estaleiro.serpro.gov.br`. |
| HTTP 200 / 206 | Sem mudança de regra: qualquer 2xx exceto 204 é processado (206 é o status normal do chat); fora disso, `SemDados`; corpo não-JSON, `CorpoInvalido`. Coberto por teste com os dois status. |
| Estrutura do JSON | `ChatParser.Analisar` informa se a estrutura é a conhecida (array direto ou envelope `content`/`mensagens`/`items`/`data`, com `chaveMensagemNaOrigem` em GUID). Fora disso o resultado é `ChatEstruturaDesconhecida` (`processado: false`) em vez de "processado, 0 novos". O corpo bruto fica em `ApiRequests` com endpoint `chat-estrutura-desconhecida?page=N`, para reprocessar depois de ajustar o parser, sem contar como chat capturado. |
| Deduplicação | Continua por `(ProcessId, ChaveMensagemOrigem)` (índice único). Acrescentado guarda para a mesma chave repetida no mesmo corpo, que antes violaria o índice e derrubaria o lote. A mesma mensagem vinda pela rota antiga e pela nova grava uma vez. |
| Indicadores | Com a classificação correta, a página grava `ApiRequests.Endpoint = chat?page=N` (alimenta `ChatUltimaCapturaEm` na cobertura), `SyncRuns.MessagesNew`, `Process.LastSyncAt` e, havendo mensagem nova, `Process.LastMessageAt`. |

Sem migration. O coletor automatizado (`ComprasGovClient.GetChatAsync`, pausado) continua
apontando para a rota antiga; atualizar só quando for reativado e a rota for confirmada para ele.

## Auditoria dos demais classificadores

- Na primeira correção, os padrões do `comprasnet-fase-externa` não foram ampliados por falta de
  evidência. **Isso se mostrou errado** — ver a seção seguinte.
- Pendência registrada, fora deste ajuste: dentro do lote, um parser que lança exceção (ex.:
  participante divergente em `PropostasParticipante`) derruba o lote inteiro (HTTP 500, rollback),
  em vez de isolar a captura.

## Fase externa também mudou (21/12/2026)

Depois do deploy da correção do chat, o certame `15812205004492026` tinha 1.214 mensagens, mas
**0 itens, 0 propostas e nenhum `ApiRequests` fora do chat**. Evidência em `DiagnosticCaptures`:
`/comprasnet-fase-externa/api/v1/enums`, `/comprasnet-fase-externa/api/v1/captcha/configuracao`,
`/comprasnet-mensagem/api/v1/mensagens/quantidade-nao-lidas` — os dois serviços ganharam `api/`
logo após o nome. As URLs de itens/propostas contêm `/compras/{id}`, então a extensão as roteia
para a ingestão (não para o diagnóstico), onde viravam `Desconhecido` sem deixar rastro.

Correção:

- Todos os classificadores da fase externa aceitam `api/` opcional logo após
  `comprasnet-fase-externa/` (`.../api/public/v1/...` e `.../api/v1/.../responsavel-operacao-compra`),
  mesma convenção observada. A rota exata dos endpoints de itens ainda não foi vista.
- **Capturas sem classificador passam a ser gravadas** em `ApiRequests` com
  `Endpoint = "nao-classificado:" + caminho` (sem host e sem query — o token `captcha` fica na
  query) e o corpo. Não contam na cobertura, em `SyncRuns` nem em `LastSyncAt`. Para ver rotas
  novas:

  ```sql
  select "Endpoint", count(*), max("RequestedAt") from "ApiRequests"
   where "Endpoint" like 'nao-classificado:%' group by 1 order by 3 desc;
  ```

  Se aparecer a rota de itens/propostas num formato ainda não aceito (ex.: `public/api/v1`),
  ajuste o classificador e reprocesse o corpo gravado.

## Testes de regressão

`tests/ComprasMonitor.UnitTests/IngestChatApiV2Tests.cs`: classificação da rota atual (absoluta,
relativa com e sem barra, com paginação) e da antiga; rotas parecidas que não são chat; 200 e 206
na rota atual com persistência, cobertura, `SyncRun`, `LastSyncAt`/`LastMessageAt` e reenvio sem
duplicar; dedup entre rota antiga e nova; chave repetida na mesma página; estrutura desconhecida.

O corpo usado nos testes segue o formato conhecido (envelope `content` de página). O corpo real da
captura de produção não estava disponível nesta sessão; para confirmar o formato atual, consulte o
`ResponseBody` do `ApiRequests` com `Endpoint like 'chat%'` depois do deploy e, se divergir, salve
como fixture em `tests/ComprasMonitor.UnitTests/Fixtures/`.

## Depois do deploy

As páginas capturadas antes da correção não foram gravadas em lugar nenhum (o resultado
`Desconhecido` não registra `ApiRequest`). Basta o usuário abrir o chat do certame de novo no
portal com a extensão ativa para as páginas serem recapturadas e ingeridas.

## Resultado após o deploy e endpoints novos vistos (21/12/2026)

Com o prefixo `api/` aceito, a navegação no item 11 gravou `compra` e `itens/11/propostas`
(1 item, 16 propostas, 16 participantes). A rota de propostas confirmou o formato
`/comprasnet-fase-externa/api/public/v1/compras/{id}/...`. A raiz `/compras/{id}` traz hoje os
metadados da compra, não a lista de itens; a listagem só entra quando a página da lista de
itens do certame é aberta no portal (se a rota for nova, ela aparece como `nao-classificado:`).

Rotas que surgiram como `nao-classificado:`, com o que o corpo mostrou:

| Rota | Corpo | Situação |
| --- | --- | --- |
| `/comprasnet-fase-externa/api/public/v1/compras/{id}/itens` | Array de itens, 10 por página, HTTP 206 | **Ingerida** como `Itens` desde 22/12/2026 (fixture `itens_lista_api_v1.json`). É a lista de itens do certame; é preciso passar por todas as páginas. |
| `/comprasnet-mensagem/api/v2/chat/{id}/itens/{n}` | Array de mensagens, mesmo formato do chat geral + `chaveCompra` | **Ingerida** como `ChatItem` (fixture `chat_item_api_v2.json`, com fornecedor anonimizado). Grava em `ApiRequests` como `chat-item/{n}?page=N`; conta em `SyncRuns.MessagesNew`, mas não na cobertura do chat do certame. Dedup com o chat geral pela chave. |
| `/comprasnet-fase-externa/api/public/v1/compras/{id}/itens/{n}/participacoes/{cnpj}/anexos` | Array `{dataHora, localizacao, nome, nomeOriginal, permitidoExcluir}` | **Ingerida** como `Anexos` desde 28/12/2026: nome e horário em `ParticipacaoAnexos`, exibidos na proposta do fornecedor no item. O arquivo não é baixado. Formato confirmado pelos anexos de `diligencia_detalhe.json`. |
| `/comprasnet-fase-externa/api/public/v1/compras/{id}/itens/{n}/participacoes/{cnpj}/diligencias` | Array `{id, dataHoraCriacao, motivo, situacao, situacaoUltimaSolicitacaoAnexos}` | **Ingerida** como `Diligencias` desde 28/12/2026 (fixture `diligencias_lista.json`), tabela `Diligencias`. `situacao` "A" = em andamento. O campo da data de encerramento ainda não foi visto (ausente enquanto em andamento). |
| `/comprasnet-fase-externa/api/public/v1/compras/{id}/itens/{n}/participacoes/{cnpj}/diligencias/{idDiligencia}` | Os mesmos campos + `anexosGoverno[]` e `anexosParticipante[]` (formato dos anexos) | **Ingerida** como `Diligencias` (fixture `diligencia_detalhe.json`); só ela traz os arquivos. `anexosGoverno` só foi visto vazio. |
| `/comprasnet-mensagem/api/v1/chat/{id}/itens/{n}/participantes/{cnpj}/diligencias` | Array de mensagens, igual ao chat do item | **Ingerida** como `ChatItem` (fixture `chat_diligencias_api_v1.json`). |
| `/comprasnet-fase-externa/api/public/v2/compras/{id}/.../diligencias/anexos-participante/{arquivo}` | `{nomeOriginal, url}` com link assinado que expira em 5 minutos | Não ingerida: só aparece ao baixar o arquivo. |
