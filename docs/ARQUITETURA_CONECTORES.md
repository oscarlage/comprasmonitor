# Arquitetura multiportal: Portal e Connector (fase 1)

## Contexto

O ComprasMonitor está migrando de "cadastro manual de licitação vinculada só ao Compras.gov"
para uma arquitetura multiportal: cada `Process` pode ter identidade em um ou mais **portais**
externos, cada um acessado por um ou mais **conectores** (implementações técnicas de captura de
dado). Este documento cobre a fase 1 dessa migração — a camada básica de dados/abstração — não
o conjunto completo do documento de arquitetura original (que também prevê descoberta
automática, login assistido via Gov.br, motor de eventos, agenda e alertas críticos por menção
de CNPJ).

## Portal vs. Connector

- **Portal**: o ambiente externo onde o certame acontece (`comprasgov`, `pncp`, e no futuro
  `licitanet`, `bll`, etc.). Ver `ComprasMonitor.Domain.Connectors.PortalIds`.
- **Connector**: a implementação técnica usada para obter dado daquele portal. Um portal pode
  ter mais de um conector — hoje o `comprasgov` tem dois:
  - `comprasgov.opendata` — API pública de dados abertos (`ComprasApiClient`), sem autenticação,
    cobre itens e resultado final.
  - `comprasgov.browser` — captura passiva via extensão de navegador (`browser-extension/` +
    `ComprasGovIngestEndpoint`/`ComprasGovIngestion`), cobre mensagens, participantes, propostas
    e itens.
  - O `pncp` tem um conector, `pncp.api` (`PncpClient`), usado hoje para descoberta manual de
    oportunidades.

Ver `ComprasMonitor.Domain.Connectors.ConnectorIds` e a interface `IPortalConnector` (mesmo
namespace) — cada conector expõe suas `ConnectorCapabilities` (o que ele sabe fazer) e
`GetProcessUrl(externalId)` (nunca hardcoded fora do conector). O catálogo concreto está em
`ComprasMonitor.Collector.Connectors.ConnectorCatalog`.

## Identidade externa: `ProcessSource`

Antes desta fase, `Process` misturava colunas de portais diferentes na mesma tabela
(`ComprasGovId` para o cnetmobile, bloco `Pncp*` para o PNCP) — um mesmo processo já podia ter
os dois simultaneamente. A tabela `ProcessSource` (migration `AddProcessSources`) formaliza isso
como uma relação 1:N: um `Process` pode ter uma linha por portal em `ProcessSources`, cada uma
com `Portal`, `Connector`, `ExternalProcessId`, `ExternalUrl` e `LastSyncAt` próprios.

**As colunas legadas (`ComprasGovId`, `Pncp*`) continuam existindo em `Process` e são, por ora,
a fonte de verdade para os fluxos que já funcionam** — em especial a resolução de `Process` pelo
`ComprasGovId` no endpoint `POST /api/ingest/comprasgov`, que não foi alterada. `ProcessSource`
é mantida em **escrita dupla**: sempre que `ComprasGovId`/`PncpId`/`LastSyncAt` são gravados
(ver `ComprasGovIngestEndpoint.HandleAsync`, `PncpImportService.ImportAsync`,
`ComprasGovIngestion.IngestResponsavelOperacaoAsync`, `Pages/Processos/Create.cshtml.cs`), uma
linha correspondente em `ProcessSource` é criada/atualizada via
`ComprasMonitor.Collector.Connectors.ProcessSourceUpsert.EnsureAsync`.

Isso é intencional e temporário: a limpeza (parar de gravar as colunas legadas e migrar os
poucos leitores que ainda restarem para `ProcessSource`) fica para uma fase futura, só depois de
validar `ProcessSource` em produção.

## O que foi implementado nesta fase

- Tabela `ProcessSource` + migration com backfill dos processos já existentes.
- `IPortalConnector` / `ConnectorCapabilities` / `ConnectorInfo` (`ComprasMonitor.Domain.Connectors`).
- `ConnectorCatalog` com os 3 conectores reais de hoje (`ComprasMonitor.Collector.Connectors`).
- Escrita dupla de `ProcessSource` nos pontos onde a identidade externa é gravada hoje.
- Badge de portal e link "Abrir no portal" (via `connector.GetProcessUrl(...)`) em
  `Pages/Processos/Index` e `Pages/Processos/Details`.

## O que foi deliberadamente adiado (e por quê)

- **Reorganização física de pastas** (`/connectors/<portal>/<conector>`): `ComprasGovClient`,
  `ComprasApiClient`, `PncpClient`, `ComprasGovIngestion` e os parsers continuam onde estão.
  Movê-los agora tocaria muitos arquivos que já funcionam (inclusive testes com fixtures) sem
  benefício imediato — só a interface nova (`IPortalConnector`) e o catálogo foram criados. Fica
  para quando um novo portal real (ex.: Comprasnet legado) for implementado e a pressão para
  isolar o código por pasta ficar concreta.
- **Métodos maiores de conector** (`discoverProcesses`, `syncProcess`, `getMessages`,
  `getParticipants`, `getProposals`, `getEvents`, `getDocuments`, `checkSession`, etc.): não têm
  implementação real hoje, então não foram adicionados à interface — evita capability/método
  "fake" que promete algo que não existe. Ver seção 47 do documento de arquitetura original
  ("não implementar fake").
- **Browser Connector com login assistido Gov.br**: hoje a extensão só faz captura passiva
  (nunca autentica, nunca envia cookies) — nada muda nesta fase. A fase de *mapeamento* do
  endpoint de descoberta (listar processos vinculados à empresa a partir da sessão gov.br já
  logada no navegador do usuário) começou depois — ver
  `docs/descoberta-processos-empresa.md`.
- **Motor de eventos, agenda, alertas críticos por menção de CNPJ, modo sessão ao vivo, feature
  flags, novos portais (Licitanet, BLL, ...)**: fora de escopo desta fase, ficam para depois que
  esta base for validada em produção.

## Como adicionar um portal/conector novo (quando chegar a hora)

1. Adicionar a constante em `PortalIds`/`ConnectorIds`.
2. Implementar `IPortalConnector` (mínimo: `Info` com capabilities reais e `GetProcessUrl`).
3. Registrar no `ConnectorCatalog.All`.
4. Se o novo portal grava um identificador em algum fluxo de ingestão, chamar
   `ProcessSourceUpsert.EnsureAsync` no ponto correspondente.
5. Nenhuma mudança de schema é necessária para um portal novo — `ProcessSource.Portal` é string
   livre, não enum.

## Conectores de oportunidades (`IOpportunityConnector`)

Descoberta automática de oportunidades nos portais de compras do Sistema Indústria. A lista
única fica em `ComprasMonitor.Collector.Opportunities.OpportunityConnectorRegistry` — agendador,
painel `/Conectores`, seletores de palavra-chave e filtro de portal leem dela.

**Critério de coleta por empresa.** Os conectores são globais (cada portal é varrido uma vez), mas
as palavras-chave (`ConnectorKeyword`) e a abrangência (`CollectionScope`) pertencem a cada
empresa. A coleta usa a união das empresas reais: `KeywordService` junta as palavras (mesma
palavra em várias empresas → a de maior peso, aliases e escopos somados) e `AbrangenciaColeta`
grava a oportunidade se ela estiver na abrangência de alguma empresa. Linhas com `CompanyId` nulo
são o modelo copiado para empresas novas (`EmpresaInicial.CopiarModeloColetaAsync`) e não entram
na coleta; empresas de demonstração também não.

**Contexto de palavras ambíguas.** Uma palavra como "Wi-Fi" aparece tanto em solução de rede
quanto em equipamentos que só têm Wi-Fi (TV, impressora, câmera). Cada palavra pode ter termos de
**confirmação** (`ContextoConfirma`), de **descarte** (`ContextoDescarta`) e a opção **exigir
confirmação** (`ExigeContexto`), editáveis em Conectores → Palavras-chave. A regra vale para o
trecho em que a palavra bateu (objeto, descrição ou cada item, separadamente): confirmação no
trecho → conta, mesmo com descarte; senão, descarte → não conta; senão, conta, salvo se exigir
confirmação. Os termos casam como palavra inteira, com plural em "s"/"es". Na união entre empresas
vale o critério mais amplo: confirmações somadas, descarte só do que todas descartam, exigência só
se todas exigem. Diferente de `Exclude`, que anula só quando os dois textos se sobrepõem ("Nintendo
Switch"). O score das oportunidades já gravadas é recalculado quando o conector as vê de novo.

| Conector | Fonte | Técnica |
| --- | --- | --- |
| `fiemg.mural`, `fiemt.mural`, `fiec.mural`, `findes.mural`, `firjan.mural`, `fiesc.mural`, `fiergs.mural`, `fiems.mural` | `/portal/Mural.aspx` (plataforma Paradigma WBC) | API JSON interna `Servicos.asmx`, ordenada por `TDTINICIAL DESC` — um único `ParadigmaMuralConnector` parametrizado por `ParadigmaPortal` |
| `fieb.processos`, `fieb.cotacoes` | `sca.fieb.org.br` | HTML renderizado no servidor |
| `fieb.mural` | `compras.fieb.org.br` | Paradigma WBC (API JSON `Servicos.asmx`) — processos distintos do SCA |
| `fieg.licitacoes`, `fieg.cotacoes` | `fieg.com.br/licitacao/site/` | HTML (Struts + displaytag), paginado, ISO-8859-1 |
| `fiepi.licitacoes`, `fieam.licitacoes`, `fiero.licitacoes` | portal de licitações Django | API REST `/api/licitacoes/?status=A` — `PortalLicitacoesConnector` + `PortalLicitacoesSite` |
| `fiern.transparencia`, `senaisp.transparencia`, `sesisp.transparencia`, `fiemt.transparencia`, `fiergs.transparencia` | portais de transparência SESI/SENAI | API `sistematransparenciaweb.com.br` por entidade/departamento — `TransparenciaWebConnector` + `TransparenciaWebSite` |
| `fieac.editais` | `transparencia.fieac.org/editais_transparencia/` | HTML PHP legado (sem id por edital: chave = número + modalidade + entidade) |
| `celic-rs.editais` | `www.compras.rs.gov.br` (Compras Eletrônicas RS / CELIC — órgão público estadual) | JSON interno DataTables (`/editais/pesquisa.json`, 10 por página, janelas de publicação −7d e de disputa +30d; `lotes.json` por edital na descoberta) + HTML do detalhe (PNCP, documentos, contato). Leilão descartado; lote exclusivo ME/EPP marcado no item. Roda a cada 12h |

**Falhas passageiras.** `RetentativaHandler` repete até 2 vezes (2 s e 5 s) queda de conexão,
conexão que não abre em 15 s e 502/503/504. PNCP e CELIC-RS têm política própria. 403 e 429 não
são repetidos.

Situação em 28/12/2026, medida da VPS e de um IP residencial/corporativo:

- **FIERGS** (`fiergs.mural`): o host passou a exigir o desafio do Cloudflare (`cf-mitigated:
  challenge`) de qualquer IP. Proxy não resolve; o conector deve ficar desativado no painel. As licitações
  de SESI-RS e SENAI-RS vêm por `fiergs.transparencia`.
- **FIEMS** (`fiems.mural`): a VPS não abre conexão, outro IP abre. Resolve com `ConnectorProxy`.
- **FIEMT** (`fiemt.mural`): não abriu conexão de nenhum dos dois IPs. As licitações de SESI-MT
  e SENAI-MT vêm por `fiemt.transparencia`.

Portais avaliados e **não** cobertos:

- **FIEP** (`portaldecompras.sistemafiep.org.br`): todo o host, inclusive a API, responde com o
  desafio interativo do Cloudflare (403 `cf-mitigated: challenge`). Exige navegador real — fica
  para quando existir um conector via browser.
- **FIER** (`www.fier.org.br/licitações`): página Wix editada à mão (dois avisos, um de 2023),
  sem estrutura; SESI-RR/SENAI-RR não estão na API de transparência.
- **FIERN legado** (`www2.fiern.org.br/sistemas/licitacoes/`): página estática congelada em
  2015–2018; os processos atuais estão no portal de transparência acima.
