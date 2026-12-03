# Descoberta automática de processos vinculados à empresa (via login gov.br)

> **Status (21/09/2026): implementado e em produção.** Endpoint mapeado, parser/upsert escrito
> e testado, extensão atualizada para rotear a captura pro fluxo certo automaticamente — sem
> precisar do "modo diagnóstico" ligado. Ver "O que foi implementado" abaixo.

## Objetivo

Até aqui o cadastro de `Process` era manual (identificador Compras.gov informado/gerado à mão)
ou via importação pontual de oportunidades PNCP (`/Oportunidades`). Esta frente usa a sessão
gov.br que o usuário já tem no navegador (o "login assistido" mencionado em
`docs/ARQUITETURA_CONECTORES.md`, linha "Browser Connector com login assistido Gov.br") para
descobrir automaticamente **todos** os processos vinculados ao CNPJ da empresa no Compras.gov,
sem exigir cadastro manual de cada um.

## O endpoint real

```
GET /comprasnet-fase-externa/v1/compras/participacoes?captcha={token}&tamanhoPagina=10&pagina=0&filtro={1|2}
```

Autenticado (`/v1/`, não `/public/v1/`), paginado (`tamanhoPagina`/`pagina`). O parâmetro
`filtro` varia entre pelo menos `1` e `2` — hipótese: abas tipo "participando" vs. "todas"
(não confirmado, sem efeito na captura: qualquer valor observado é aceito). Resposta: array de
objetos, cada um com uma `compra` aninhada:

```json
[{
  "compra": {
    "numeroUasg": 926790, "modalidade": 5, "numero": 90007, "ano": 2025,
    "chaveCompraPncp": "0716169900011010000402025",
    "nomeUasg": "...", "nomeOrgao": "...", "objetoCompra": "...",
    "situacaoCompraFaseExterna": "PD", "faseCompraFaseExterna": "4",
    "homologada": false, "dataHoraAbertura": "2026-06-22T10:00:05.873494", "...": "..."
  },
  "situacaoUltimaNegociacao": "E", "possuiDiligenciaEmAndamento": false, "...": "..."
}]
```

`numeroUasg` + `modalidade` + `numero` + `ano` derivam o `comprasGovId` pela mesma fórmula já
usada no cadastro manual (`ComprasGovIdentifier.Build` — UASG(6) + modalidade(2) + número(5) +
ano(4) = 17 dígitos), confirmado com uma amostra real capturada em produção. `chaveCompraPncp`
é o identificador PNCP da mesma contratação — usado para vincular os dois portais
automaticamente, igual ao que `IngestResponsavelOperacaoAsync` já faz a partir de outro
endpoint.

## Como essa evidência foi obtida (histórico)

Como o restante do coletor (`COMPRASGOV_API_MAPEADA.md`), este endpoint só foi implementado
depois de mapeado a partir de captura real de tráfego — nunca escrevendo um parser especulativo
primeiro (regra do projeto: nunca implementar capability sem suporte real, ver "O que foi
deliberadamente adiado" em `docs/ARQUITETURA_CONECTORES.md`). A infraestrutura usada para obter
essa evidência (sem automatizar nada — mesmo princípio do resto da extensão) continua no
projeto, pois serve para mapear outros endpoints ainda desconhecidos no futuro:

- **Modo diagnóstico** na extensão (`browser-extension/options.html`, opt-in, desligado por
  padrão). Quando ligado, `page-hook.js` amplia a observação de "só os serviços já mapeados"
  para qualquer chamada que pareça API do Compras.gov, sempre só observando o que a SPA já
  recebeu (nunca dispara requisição própria, nunca envia cookies/credenciais).
- Capturas sem destino conhecido vão para `POST /api/ingest/comprasgov/diagnostico`
  (`DiagnosticCaptureEndpoint`), armazenadas em `DiagnosticCaptures` (limite de 500 por
  empresa, mais antigas descartadas — ferramenta de mapeamento, não storage permanente; nunca
  guarda o token `captcha`). Painel de leitura em `Pages/Empresa/Descoberta`.
- **Bug encontrado e corrigido durante o mapeamento:** a URL de `participacoes` contém a
  substring `comprasnet-fase-externa`, então já batia no prefiltro "conhecida" de
  `page-hook.js` mesmo sem o modo diagnóstico ligado — mas `background.js` tentava extrair um
  `comprasGovId` do padrão `/compras/{id}`, falhava (é `/compras/participacoes`, sem ID
  nenhum), e descartava a captura em silêncio. Corrigido: agora qualquer captura relevante sem
  `comprasGovId` reconhecível vai para o diagnóstico (ou, depois do mapeamento, para o fluxo
  dedicado abaixo) em vez de ser descartada.

## O que foi implementado (fluxo definitivo)

- `browser-extension/background.js`: a URL de `participacoes` tem uma fila e um destino
  próprios (`PARTICIPACOES_KEY`/`PARTICIPACOES_ALARM`), roteados **antes** do fallback pro
  diagnóstico — não depende mais do modo diagnóstico estar ligado. `enqueueFlat`/`flushFlat`
  generalizam o par que antes só existia para diagnóstico.
- `POST /api/ingest/comprasgov/participacoes` (`ParticipacoesEndpoint`) — não exige `Process`
  cadastrado (ao contrário do endpoint normal): para cada `compra` da listagem, calcula o
  `comprasGovId`, verifica duplicidade (mesmo índice único `(CompanyId, ComprasGovId)` do
  cadastro manual) e cria um `Process` novo para cada um ainda não conhecido pela empresa —
  **automático, sem confirmação** (decisão explícita do usuário). Cada processo novo:
  - `Origin = ProcessOrigin.Agente` (valor que já existia no enum, nunca usado até agora);
  - `MonitoringEnabled = true`, `MonitoringStatus = Interesse` (mesmo padrão do cadastro
    manual/PNCP);
  - `PncpId` preenchido a partir de `chaveCompraPncp`, exceto se já pertencer a outro processo
    da empresa (evita violar o índice único `(CompanyId, PncpId)` — mesma regra defensiva de
    `IngestResponsavelOperacaoAsync`);
  - `ProcessSource` criado para `comprasgov` sempre, e para `pncp` quando o vínculo acima foi
    possível.
  - Corrida entre duas capturas quase simultâneas descobrindo o mesmo processo é tratada como
    "já conhecido" (`UniqueViolation` capturado), nunca derruba o restante do lote.
- `ComprasGovBrowserConnector.Info.Capabilities` agora declara `ProcessDiscovery: true` — a
  capability deixou de ser fake.
- Testes: `ParticipacoesEndpointTests` (processo novo com vínculo PNCP, dedup por
  comprasGovId, colisão de PncpId com outro processo, origem inválida, entrada malformada) —
  usa a amostra real capturada como fixture.

### Enriquecimento via PNCP (Título, modalidade por extenso, UF/unidade, prazos)

A listagem de participações não traz Título nem o nome da modalidade por extenso — só o
código numérico (`modalidade: 5`). Como o processo criado quase sempre tem `chaveCompraPncp`,
`ParticipacoesEndpoint` busca os detalhes na API pública do PNCP (mesma chamada de
`PncpImportService.ImportAsync`, sem captcha) logo após criar o processo, preenchendo `Title`
(`"{ModalidadeNome} {NumeroCompra}/{AnoCompra}"`), `Object`, `OrgaoNome`,
`PncpUnidadeCodigo`/`PncpUf`/`PncpNumeroCompra`/`PncpModalidadeNome`, prazos de proposta e
`PncpUrl`. Best-effort: se o PNCP estiver fora do ar ou der rate limit, o processo ainda é
criado normalmente, só sem esse detalhamento — nunca bloqueia a descoberta.

**Autocura em redescoberta:** um processo já existente com `Origin = Agente` e `Title` vazio
(ex.: descoberto antes deste enriquecimento existir, ou numa tentativa em que o PNCP estava
indisponível) é completado automaticamente se a empresa navegar de novo até a listagem de
participações — nunca toca processos `Origin = Manual`, mesmo sem Título.

Nota: `PncpClient.FromChaveCompraPncp` converte a chave compacta que a listagem devolve (25
dígitos, `{cnpj}1{sequencial}{ano}`) para o identificador canônico
(`{cnpj}-1-{sequencial}/{ano}`) antes de qualquer uso — um bug de produção (21/09/2026) gravou
a chave compacta direto em `Process.PncpId`, o que derrubava `/Processos` inteira ao montar o
link (`ConnectorCatalog.GetProcessUrl` lançava `ValidationException`). Corrigido, com teste de
regressão (`ProcessPortalLinksTests`) garantindo que `ProcessPortalLinks.For` nunca mais
propaga essa exceção, e os 3 registros já corrompidos em produção foram corrigidos via SQL.
O Título gerado por este enriquecimento (`"{ModalidadeNome} {NumeroCompra}/{AnoCompra}"`) não é
idêntico ao texto oficial do Compras.gov (ex.: "Pregão Eletrônico N° 90031/2026 (SRP) (Lei
14.133/2021)") — é mais curto. Replicar o texto exato exigiria capturar o endpoint que o gera
no próprio Compras.gov (não mapeado ainda); até lá, nada impede edição manual do Título pela
tela de detalhes do processo, que nunca é sobrescrita por este fluxo (autocura só toca Título
nulo).

### Status inicial (MonitoringStatus) a partir da fase externa

`compra.faseCompraFaseExterna` (presente na listagem de participações) foi cruzado contra o
texto que a própria tela "Acompanhar Contratação" do Compras.gov mostra — confirmado até agora
só o código `"4"` = "Contratação na etapa de seleção de fornecedores", mapeado para
`MonitoringStatus.Disputa`. Qualquer outro código fica no padrão (`Interesse`) em vez de um
chute — ver `ParticipacoesEndpoint.MapFaseExterna`. Mesma autocura em redescoberta do Título:
só atualiza um processo `Origin = Agente` cujo status ainda está no padrão, nunca sobrescreve
uma mudança manual do usuário.

## O que ainda não foi feito

- Confirmar o significado exato de `filtro=1` vs `filtro=2` (não bloqueia a captura, mas pode
  significar que só uma aba cobre "todos os processos" e a outra é um subconjunto).
- Paginação: só a primeira página (`pagina=0`, `tamanhoPagina=10`) foi observada até agora. Se
  a empresa tiver mais de 10 processos, as páginas seguintes ainda não são capturadas
  automaticamente (a extensão só observa o que a SPA pede — se o usuário não rolar/paginar na
  tela, a extensão não vê as páginas seguintes).
- Nenhuma tela mostra "processos descobertos automaticamente" separado dos cadastrados
  manualmente — hoje eles aparecem juntos em `/Processos`, diferenciáveis só pelo campo
  `Origin` (sem badge na interface ainda).
