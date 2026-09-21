# Descoberta automática de processos vinculados à empresa (via login gov.br)

> **ADENDO — 21/09/2026 — Endpoint real localizado, corpo ainda não capturado.**
>
> Primeira sessão de mapeamento (antes até de ligar o modo diagnóstico) já revelou a URL real:
> ```
> GET /comprasnet-fase-externa/v1/compras/participacoes?captcha={token}&tamanhoPagina=10&pagina=0&filtro={1|2}
> ```
> Autenticada (`/v1/`, não `/public/v1/`), paginada (`tamanhoPagina`/`pagina`) e com `filtro`
> variando entre pelo menos `1` e `2` (hipótese: abas tipo "participando" vs. "todas" — não
> confirmado). É exatamente a listagem "minhas participações" citada como fora do MVP em
> `COMPRASGOV_API_MAPEADA.md`.
>
> **Bug encontrado e corrigido no mesmo dia:** essa URL contém a substring `comprasnet-fase-
> externa`, então já batia no prefiltro "conhecida" de `page-hook.js` mesmo sem o modo
> diagnóstico ligado — mas `background.js` tentava extrair um `comprasGovId` do padrão
> `/compras/{id}`, falhava (é `/compras/participacoes`, sem ID nenhum), e **descartava a
> captura em silêncio** em vez de cair no diagnóstico. Corrigido: agora, sempre que a extração
> de `comprasGovId` falha, a captura vai para o diagnóstico, independente do motivo de ter sido
> considerada relevante. Ver `browser-extension/background.js`.
>
> **Ainda falta:** o corpo da resposta (não foi capturado na primeira sessão, por causa do bug
> acima). Repetir a navegação até essa tela com a extensão atualizada (recarregar a extensão
> em `chrome://extensions`) deve fazer o corpo aparecer em `/Empresa/Descoberta`.

## Objetivo

Hoje o cadastro de `Process` é manual (identificador Compras.gov informado/gerado à mão) ou
via importação pontual de oportunidades PNCP (`/Oportunidades`). O pedido desta frente é: usar
a sessão gov.br que o usuário já tem no navegador (o mesmo "login assistido" mencionado em
`docs/ARQUITETURA_CONECTORES.md`, linha "Browser Connector com login assistido Gov.br") para
descobrir **todos** os processos vinculados ao CNPJ da empresa no Compras.gov, sem exigir que o
usuário cadastre cada um manualmente.

## Por que isso não foi implementado de uma vez

O restante do coletor (`COMPRASGOV_API_MAPEADA.md`) só existe porque cada endpoint foi mapeado
a partir de captura real de tráfego (DevTools/extensão) antes de qualquer parser ser escrito —
nunca o contrário. O endpoint que lista "todos os processos vinculados à minha empresa" (a
área do fornecedor logado, distinta do acompanhamento público de um certame específico) **nunca
foi capturado**: não há evidência de qual é a URL, o formato da resposta, nem se ela exige
paginação, CNPJ como parâmetro, ou outra coisa. Escrever um parser sem essa evidência violaria
a regra do projeto de nunca implementar uma capability sem suporte real (ver seção "O que foi
deliberadamente adiado" em `docs/ARQUITETURA_CONECTORES.md`).

## O que foi implementado nesta fase (mapeamento)

Infraestrutura de captura para obter essa evidência a partir da navegação normal do próprio
usuário, sem automatizar nada (mesmo princípio do resto da extensão — ver
`browser-extension/page-hook.js`):

- **Modo diagnóstico** na extensão (`browser-extension/options.html`, opt-in, desligado por
  padrão). Quando ligado, `page-hook.js` amplia a observação de "só os dois serviços já
  mapeados" (`comprasnet-fase-externa`, `comprasnet-mensagem`) para qualquer chamada que pareça
  API do Compras.gov (`/comprasnet-*` ou `/v1//v2/`, excluindo assets estáticos). Continua sendo
  só observação passiva do que a SPA já recebeu — nunca dispara requisição própria, nunca envia
  cookies/credenciais.
- Essas capturas vão para uma fila separada em `background.js` (nunca misturada com a fila por
  certame) e são enviadas para `POST /api/ingest/comprasgov/diagnostico`
  (`DiagnosticCaptureEndpoint`), que **não exige `Process` cadastrado** — ao contrário de
  `POST /api/ingest/comprasgov`, cujo propósito é justamente o oposto (só aceita captura de um
  processo já conhecido).
- As capturas ficam na tabela `DiagnosticCaptures` (migration `AddDiagnosticCaptures`), limitada
  a 500 por empresa (mais antigas descartadas) — ferramenta de mapeamento temporária, não
  storage permanente. Nunca contém o token `captcha` (removido antes de persistir, mesma
  blindagem do endpoint de ingestão normal).
- Painel de leitura em `Pages/Empresa/Descoberta` — lista as capturas brutas para inspeção
  manual. Nenhum parsing automático acontece aqui.

## Como usar para mapear o endpoint real

1. Gerar uma chave de API em `/Empresa/ChavesApi` e configurar a extensão
   (`browser-extension/options.html`) com ela, se ainda não estiver configurada.
2. Ligar o "Modo diagnóstico" nas opções da extensão.
3. Fazer login gov.br normalmente no Compras.gov (`cnetmobile.estaleiro.serpro.gov.br`) e
   navegar até a tela que lista os processos/participações vinculados à empresa (nome exato da
   tela ainda não confirmado — provavelmente algo como "Minhas participações" ou um painel do
   fornecedor).
4. Aguardar alguns minutos (a extensão envia em lote, via `chrome.alarms`) e conferir
   `/Empresa/Descoberta` — a URL, status e corpo da resposta real aparecem ali.
5. Desligar o modo diagnóstico.

## O que falta (fase 2, depende da evidência da fase 1)

- Confirmar a URL real, formato da resposta (provavelmente uma lista com identificador por
  processo) e se ela exige paginação/parâmetros.
- Adicionar o classificador correspondente em `ComprasGovIngestion.Classifiers` (ou um
  parser dedicado, se o formato for muito diferente dos já existentes).
- Decidir e implementar o fluxo de upsert: criar `Process` (+ `ProcessSource`) automaticamente
  para cada identificador descoberto que a empresa ainda não tenha cadastrado — com
  deduplicação (mesmo princípio já usado na importação PNCP), e provavelmente como confirmação
  do usuário antes de criar em massa, não silenciosa.
- Decidir se a listagem também pode alimentar a tela de discovery contínua (ex.: badge na
  extensão) ou se fica só como cadastro inicial.
