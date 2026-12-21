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

- **Itens, Detalhamento, Propostas, PropostasParticipante, Informativos (incl. quadro-informativo
  avisos/esclarecimentos/impugnações), ResponsavelOperacao**: padrões conferidos contra as rotas
  de COMPRASGOV_API_MAPEADA.md e os testes existentes; ordem de avaliação (específico antes de
  genérico) mantida. Nenhuma evidência de que o `comprasnet-fase-externa` tenha ganhado o prefixo
  `api/`, então esses padrões **não** foram ampliados — se acontecer, a captura aparece como
  `Desconhecido` na resposta do endpoint (falha visível, não silenciosa).
- Pendência registrada, fora deste ajuste: dentro do lote, um parser que lança exceção (ex.:
  participante divergente em `PropostasParticipante`) derruba o lote inteiro (HTTP 500, rollback),
  em vez de isolar a captura.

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
