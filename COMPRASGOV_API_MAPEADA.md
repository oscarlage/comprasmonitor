# COMPRAS.GOV.BR — MAPEAMENTO DE API PÚBLICA

**Substitui as seções 3, 8, 39 e 40 do briefing ComprasMonitor.**

Versão: 1.0 — 14/09/2026
Base de evidência: Responses reais capturados via DevTools.
Front-end observado: `x-version-number: 6.4.0`

> **ADENDO — 14/09/2026 — Seção 7 invalidada para coleta automatizada.**
> A implementação do coletor (`ComprasMonitor.Collector`, mesma data) foi
> testada contra o portal real e o pressuposto central da seção 7 —
> "mecanismo anti-abuso invisível, nenhum desafio visual apresentado" —
> **não se sustenta para tráfego via Playwright/Chromium controlado**.
>
> Testado em duas redes distintas (uma estação de desenvolvimento e um
> VPS, IPs completamente diferentes) e em dois modos de renderização
> (headless e não-headless via Xvfb, Chromium real): em **todos** os
> casos o portal apresentou um desafio hCaptcha interativo (puzzle de
> seleção de imagens) que trava a SPA antes de qualquer chamada aos
> endpoints de itens/propostas/chat. Uma chamada `fetch()` manual sem
> captcha válido retorna `204 No Content` vazio.
>
> Ou seja: não é reputação de IP nem headless vs. headed — o portal
> parece detectar a automação por outro sinal (provável: uso do
> protocolo CDP pelo Playwright). Resolver isso exigiria técnicas de
> evasão de fingerprint de automação, o que está fora do que este
> projeto está disposto a fazer — seria contornar deliberadamente um
> controle anti-abuso do portal.
>
> **Decisão:** coletor automatizado do Compras.gov pausado. O código em
> `ComprasMonitor.Collector` fica pronto (parsers, orquestrador, schema)
> para o dia em que houver um caminho legítimo — API oficial com
> credencial, acordo com o órgão, ou outro provedor de dados. Ver
> discussão na sessão de 14/09/2026 para o histórico completo dos
> testes. Cadastro de processos continua manual pela interface até lá.

> **ADENDO 2 — 15/09/2026 — Estudo de entrada assistida (humano resolve o
> captcha) e duas correções ao mapeamento.**
>
> Protocolo: operador humano abre um Chromium não-headless (na própria
> tela, sem nenhum ajuste de fingerprint/stealth), resolve login gov.br e
> hCaptcha manualmente, na janela visível. Objetivo: separar "o portal
> barra automação" de "o portal barra automação sem humano na entrada".
> Sessão interrompida antes de completar (o operador fechou a janela
> depois da fase de entrada, antes das fases de navegação automatizada),
> mas os logs de rede capturados até ali já revelam duas correções
> importantes ao Adendo 1 e à seção 4.1 abaixo:
>
> 1. **O endpoint real da listagem de itens não tem o sufixo `/itens`.**
>    A chamada que a própria SPA disparou, com um token de captcha
>    legitimamente emitido após o humano resolver o desafio, foi:
>    ```
>    GET /comprasnet-fase-externa/public/v1/compras/{comprasgov_id}?captcha={token}
>    ```
>    não `.../compras/{comprasgov_id}/itens` como a seção 4.1 supunha
>    (marcada como HIPÓTESE desde a v1.0). `ComprasGovClient.GetItensAsync`
>    precisa ser corrigido para este path antes de qualquer nova tentativa.
>
> 2. **O `204 No Content` observado no Adendo 1 provavelmente não era
>    rejeição de captcha — era "certame não encontrado".** A amostra usada
>    nos testes do Adendo 1 (`45043205900412025`, amostra B deste
>    documento) parece ter expirado/saído do ar: mesmo com captcha válido
>    e endpoint corrigido, a mesma chamada retornou `204`, e a própria UI
>    mostrou "Compra não encontrada" para esse ID. Isso **não invalida** a
>    conclusão central do Adendo 1 (automação sem humano dispara desafio
>    interativo) — mas significa que os testes anteriores não chegaram a
>    provar que um token válido falha contra um certame que exista de
>    verdade. Isso ficou pendente.
>
> **Em aberto, a continuar quando o operador puder terminar o protocolo
> completo (ver sessão de 15/09/2026 para o roteiro C0–C6 proposto):**
> se, depois da entrada assistida, a mesma sessão/contexto aceita
> chamadas automatizadas subsequentes sem novo desafio (isso é o que
> viabilizaria um modo "coleta com sessão de operador" em vez de
> totalmente autônomo) — testar com um `comprasgov_id` **confirmadamente
> ativo**, não uma amostra antiga.

> **ADENDO 3 — 15/09/2026 — Entrada assistida via Playwright REFUTADA;
> confirmado que a amostra A segue ativa e que navegador comum não
> enfrenta captcha algum.**
>
> Protocolo completo, com a ferramenta `tools/EntradaAssistida` e um
> `comprasgov_id` ativo (`92791905000192026`, amostra A — Pregão
> Eletrônico 19/2026, UASG 927919, Grupo 1 com 2 itens, aguardando
> julgamento):
>
> 1. **Chromium controlado pelo Playwright (não-headless), operador
>    resolve o hCaptcha manualmente na janela:** o desafio apareceu, foi
>    resolvido pelo humano, e ainda assim a SPA caiu em
>    `/comprasnet-web/compra-nao-encontrada` com a mensagem *"Não foi
>    possível realizar a validação do Captcha para retornar as compras.
>    Tente mais tarde."* — antes mesmo de qualquer chamada aos endpoints
>    de itens/propostas ser disparada pela ferramenta.
> 2. **Mesmo `comprasgov_id`, navegador comum (Chrome do dia a dia, sem
>    Playwright/CDP/automação nenhuma):** a página carregou
>    imediatamente, com dados reais, **sem nenhum desafio hCaptcha
>    aparecer**.
>
> **Conclusão:** a hipótese do Adendo 1 está **confirmada** — o portal
> detecta o protocolo de automação (CDP, usado pelo Playwright) e
> invalida a validação do captcha nesse contexto, independentemente de
> um humano resolver o desafio visível. Não é headless vs. headed, não é
> reputação de IP, não é falta de humano resolvendo o puzzle: é o
> navegador ser controlado via CDP. A amostra A segue ativa — o
> `compra-nao-encontrada` do teste 1 era especificamente sobre a
> validação do captcha falhar, não sobre o certame não existir.
>
> **A pergunta em aberto do Adendo 2 está respondida: NÃO.** Entrada
> assistida por humano dentro de um navegador controlado por Playwright
> não viabiliza chamadas automatizadas — a barreira já reprova antes
> disso. Esse caminho específico está encerrado; não há mais roteiro a
> testar nessa direção sem mudar a técnica (o que exigiria evasão de
> fingerprint de automação, fora do escopo que este projeto está
> disposto a fazer — ver seção 7).
>
> **Decisão:** coletor automatizado continua pausado, sem novo caminho
> viável encontrado. `tools/EntradaAssistida` fica no repositório como
> registro do experimento, mas não deve ser usado como base para um modo
> de produção. Os caminhos que restam são os já listados no Adendo 1:
> API oficial com credencial, acordo com o órgão, ou outro provedor de
> dados.

> **ADENDO 4 — 15/09/2026 — Caminho de coleta adotado: extensão de navegador
> (captura passiva, sem automação).**
>
> Dos caminhos listados no Adendo 1/3, o adotado não é nenhum deles
> diretamente: é uma extensão de navegador (Manifest V3, `browser-extension/`)
> que roda no Chrome comum do usuário — zero Playwright, zero CDP — e observa
> passivamente as respostas que a própria SPA do portal já recebe enquanto o
> humano navega organicamente nos certames que acompanha. A extensão nunca
> dispara requisição própria nem resolve/reproduz o captcha; só faz *tee* das
> respostas já recebidas e as repassa para um novo endpoint de ingestão
> (`POST /api/ingest/comprasgov`, ver `ComprasMonitor.Web`), que reaproveita o
> parsing/upsert já construído para o coletor (`ComprasGovIngestion.cs`).
>
> Diferença de filosofia em relação ao coletor: não há sincronização sob
> demanda nem cobertura garantida — só chega dado do que o usuário efetivamente
> visitou no portal. Isso é aceito como trade-off: ganho incremental sobre
> "zero coleta automatizada", não paridade funcional com o coletor original.
>
> Certame sem `Process` cadastrado na empresa é ignorado silenciosamente (sem
> autocriar) — decisão de produto, não limitação técnica.

---

## 0. AMOSTRAS QUE SUSTENTAM ESTE DOCUMENTO

| Ref | comprasgov_id | Pregão | UASG | Estado | Estrutura | Modo disputa |
|-----|---------------|--------|------|--------|-----------|--------------|
| A | 92791905000192026 | 19/2026 | 927919 | Em disputa | Grupo único | Aberto |
| B | 45043205900412025 | 90041/2025 | 450432 | Homologado parcial | 4 grupos + itens avulsos | Aberto/Fechado |

Tudo abaixo foi observado em pelo menos uma dessas amostras. O que não foi
observado está marcado como **HIPÓTESE**.

---

## 1. DESCOBERTA CENTRAL: EXISTE CAMADA PÚBLICA

As rotas do `comprasnet-fase-externa` possuem variante pública:

```
AUTENTICADA:  /comprasnet-fase-externa/v1/...
PÚBLICA:      /comprasnet-fase-externa/public/v1/...
```

O serviço de mensagens **não tem variante** — a mesma rota `v2` responde
sem sessão:

```
/comprasnet-mensagem/v2/chat/{comprasgov_id}
```

**Consequência arquitetural:** acompanhamento de certame não exige login,
credencial nem MFA. Autenticação é necessária apenas para **agir**
(enviar lance, responder chat, enviar anexo).

Nenhuma das requisições capturadas continha cookie de sessão — apenas
cookies de Google Analytics, irrelevantes.

Página pública de entrada:

```
/comprasnet-web/public/compras/acompanhamento-compra?compra={comprasgov_id}
/comprasnet-web/public/compras/acompanhamento-compra/item/{item}?compra={comprasgov_id}
```

---

## 2. IDENTIFICADOR DO CERTAME (substitui seção 3)

### Regra confirmada com duas amostras

```
comprasgov_id = UASG(6) + modalidade(2) + numero(5) + ano(4)   → 17 dígitos
```

| Amostra | UASG | Modalidade | Número | Ano | Resultado |
|---------|------|-----------|--------|-----|-----------|
| A | 927919 | 05 | 00019 | 2026 | 92791905000192026 |
| B | 450432 | 05 | 90041 | 2025 | 45043205900412025 |

**Correção importante:** o número é preenchido com zeros à esquerda até
**5 posições**, não 4. A amostra A (`00019`) só revela isso quando
comparada com a amostra B (`90041`), que ocupa as cinco.

A modalidade `05` é confirmada como Pregão Eletrônico pelo campo
`chaveCompra.idModalidade: 5` retornado pelo serviço de mensagens.

**HIPÓTESE ainda aberta:** outras modalidades seguem o mesmo padrão de
2 dígitos. Ambas as amostras são modalidade 5.

Manter, conforme o briefing original:
- geração automática do identificador;
- entrada manual do identificador, sem validação rígida que a impeça.

### Campos a armazenar

```
uasg                  6 dígitos
modalidade_codigo     2 dígitos
numero                até 5 dígitos (sem zeros na persistência)
ano                   4 dígitos
comprasgov_id         17 dígitos, derivado ou informado
```

---

## 3. HIERARQUIA DO CERTAME (substitui seção 8)

### HIPÓTESE DERRUBADA

> ~~`itens/-1` significa "todos os itens / visão consolidada"~~

**Isso está errado.** A amostra B prova que `-1` é o identificador do
**último grupo** do certame, não um coringa.

### Regra real observada

Um certame contém **grupos** e **itens avulsos**, possivelmente ao mesmo
tempo (amostra B tem os dois).

```
tipo: "G"  → grupo          numero negativo    identificador "G1".."Gn"
tipo: "I"  → item avulso    numero positivo    identificador "19","20"..
tipo: "S"  → item DENTRO de um grupo    numero positivo (1..n do grupo)
```

Numeração de grupos na amostra B (4 grupos):

| identificador | numero | qtdeItensDoGrupo |
|---------------|--------|------------------|
| G1 | -4 | 6 |
| G2 | -3 | 3 |
| G3 | -2 | 3 |
| G4 | -1 | 6 |

Os grupos são numerados de trás para frente: o último grupo é sempre
`-1`, o penúltimo `-2`, e assim por diante. Com **n** grupos, G1 recebe
`-n`.

Na amostra A existia um único grupo, que por isso recebeu `-1` — origem
da hipótese falsa.

### Implicação para o conector

```
ITEM_ALL = -1        ← REMOVER esta constante. Não existe coringa.
```

O conector deve aceitar qualquer número, positivo ou negativo, e o
sistema deve descobrir a estrutura do certame antes de iterar. Não
presuma que `-1` traz tudo.

### Três níveis de dados

```
CERTAME
 ├── GRUPO (tipo G, numero negativo)
 │    ├── propostasItem[]   ← TODOS os participantes, valor do grupo
 │    └── ITEM DO GRUPO (tipo S, numero positivo)
 │         └── propostaItem  ← UM participante, valor do item
 └── ITEM AVULSO (tipo I, numero positivo)
      └── propostaItem
```

Atenção: valores do grupo **não** são os valores dos itens. O grupo é o
agregado disputado; os itens internos têm valores próprios.

---

## 4. ENDPOINTS CONFIRMADOS (substitui seção 39)

Base: `https://cnetmobile.estaleiro.serpro.gov.br`

Todos exigem o parâmetro `captcha` (ver seção 7).

### 4.1 Lista de itens e grupos do certame

> **Atualização (22/12/2026):** confirmada em `GET /comprasnet-fase-externa/api/public/v1/compras/{id}/itens`,
> paginada (10 itens por página, HTTP 206). A raiz `/compras/{id}` traz só os dados da compra.

```
GET /comprasnet-fase-externa/public/v1/compras/{comprasgov_id}/itens
```

**HIPÓTESE:** path inferido da estrutura observada; confirmar no DevTools.
Retorna array com grupos e itens avulsos — é a chamada que revela a
estrutura do certame e deve ser a **primeira** de qualquer sincronização.

Status observado: 200

### 4.2 Detalhamento de um item

```
GET /comprasnet-fase-externa/public/v1/compras/{comprasgov_id}/itens/{numero}/detalhamento
```

Status observado: 200
Cache: `private, max-age=600` — **respeitar**. Único endpoint cacheável.
Header de request observado: `habilitar-cache: true`

Acrescenta, sobre a listagem:
`descricaoDetalhada`, `unidadeFornecimento`,
`tipoVariacaoMinimaEntreLances`, `variacaoMinimaEntreLances`.

> `variacaoMinimaEntreLances` é a regra de incremento do certame —
> insumo direto para o LanceCore.

### 4.3 Propostas de TODOS os participantes

```
GET /comprasnet-fase-externa/public/v1/compras/{comprasgov_id}/itens/{numero}/propostas
    ?ordenacao-propostas=V
```

Status observado: 200

Retorna objeto do item/grupo com `propostasItem[]` — **todos** os
participantes numa única chamada (30 empresas na amostra B). Inclui
`motivoDesclassificacao` em texto integral e `classificacao`.

**Não é necessário iterar CNPJ por CNPJ.**

**HIPÓTESE:** `ordenacao-propostas=V` ordena por valor. Não confirmado.

### 4.4 Propostas de um participante específico

```
GET /comprasnet-fase-externa/public/v1/compras/{comprasgov_id}
    /em-selecao-fornecedores/participacoes/{cnpj}/itens/{numero}/itens-grupo/propostas
    ?tamanhoPagina=10&pagina=0
```

Status observado: 200

**Correção ao briefing:** a seção 6 original chamava isto de "propostas da
NOSSA participação". Está errado. O CNPJ é **parâmetro de consulta** e
funciona para qualquer licitante — foi verificado com CNPJ próprio e de
terceiros. Não há noção de "minha" participação nesta rota.

O segmento `itens-grupo` apareceu em certame por grupo.
**HIPÓTESE:** certame por item avulso usa path sem esse segmento.

**Área logada do fornecedor (confirmado em 22/12/2026, HTTP 200/206).** Sem `public/`; cada resposta
é um array de grupos/itens avulsos:

```
GET /comprasnet-fase-externa/api/v1/compras/{id}/itens/em-selecao-fornecedores                          → propostaItem
GET /comprasnet-fase-externa/api/v1/compras/{id}/em-selecao-fornecedores/participacoes/{cnpj}/itens/propostas          → propostaItem
GET /comprasnet-fase-externa/api/v1/compras/{id}/em-selecao-fornecedores/participacoes/{cnpj}/itens/{numero}/propostas → propostaItem
GET /comprasnet-fase-externa/api/v1/compras/{id}/em-selecao-fornecedores/itens/{numero}/propostas       → propostasItem (paginada)
```

`propostaItem.valores` pode trazer `valorNegociado` (lido em `Proposal.ValorNegociado*`; no grupo, só
`valorCalculado.valorTotal`) e `valorSugeridoNegociacao` (não lido: é a proposta do pregoeiro, não o
valor aceito). Não confirmado se a rota pública (§4.3) também traz o negociado.
**HIPÓTESE:** `.../itens-grupo/propostas` também existe sem `public/`.

### 4.5 Chat / mensagens

> **Atualização (dez/2026):** a SPA passou a chamar
> `GET /comprasnet-mensagem/api/v2/chat/{comprasgov_id}?page=N` (capturado em produção pela
> extensão, HTTP 206). O backend aceita as duas rotas — ver `docs/ingest-chat-api-v2.md`.

```
GET /comprasnet-mensagem/v2/chat/{comprasgov_id}
    ?size=10&page=0&legadoAsp=false
    &incluirMensagensCompra=false
    &identificadorParticipante={cnpj}
```

Status observado: **206 Partial Content**

Parâmetros novos, não previstos no briefing:
- `identificadorParticipante` — filtra o chat de um licitante específico
- `incluirMensagensCompra` — alterna mensagens gerais do certame

Ordenação: **decrescente** (`page=0` traz as mais recentes).
Confirmado por inspeção dos timestamps.

Header de request observado: `bloqueio-desabilitado: true`
→ registrar como observação; **não** replicar com intenção de contornar
controle algum.

### 4.6 Quadro informativo / avisos

Retorna `{ tipo, quantidade, permitirInclusao, informativos[] }`.

Estrutura **diferente** do chat: sem categoria, sem destinatário,
`dataHoraInclusao` em ISO-8601 com microssegundos.

Conteúdo observado: convocações formais, prorrogações, suspensões,
reaberturas, despachos técnicos integrais. Textos longos, com quebras
de linha preservadas.

**HIPÓTESE:** path a confirmar no DevTools.

**Tabela separada de mensagens.** São fontes distintas.

### 4.7 Ainda não mapeados

```
Diligências          (visível como seção própria na interface)
Anexos               (visível como seção própria na interface)
Lances / histórico
Recursos / contrarrazões
Termo de julgamento
Termo de homologação
Participantes (lista)
```

---

## 5. MODELO DE DADOS DERIVADO DAS RESPOSTAS

### 5.1 Nível ITEM/GRUPO

```
numero                          int     negativo=grupo, positivo=item
tipo                            char    G | I | S
identificador                   string  "G1" | "19" | "1"
descricao                       string
qtdeItensDoGrupo                int     apenas tipo G
tipoItemCatalogo                char    M=material | S=serviço
criterioValor                   char    E
criterioJulgamento              string  "1"
situacao                        string  ver 6.1
fase                            string  ver 6.2
homologado                      bool
situacaoEnvioResultado          string  "SP"
julgHabEncerrada                bool
numeroSessaoJulgHab             int
possuiDiligenciaFinalizada      bool
possuiOrcamentoSigiloso         bool
exigenciaConteudoNacional       bool
participacaoExclusivaMeEpp...   bool
tipoTratamentoDiferenciadoMeEpp string  ver 6.4
utilizaMargemPreferencia        bool
priorizarAbertura               bool
disputaPorValorUnitario         bool
quantidadeSolicitada            int
valorEstimado                   decimal opcional (sigiloso → ausente)
valorEstimadoUnitario           decimal opcional
valorEstimadoTotal              decimal opcional
prazosFaseRecursal              object  vazio quando não aplicável
```

Só no detalhamento (4.2):

```
descricaoDetalhada              string  especificação CATMAT completa
unidadeFornecimento              string
tipoVariacaoMinimaEntreLances   char    P
variacaoMinimaEntreLances       decimal
```

### 5.2 Nível PROPOSTA

```
participante.identificacao      string  CNPJ/CPF sem formatação
participante.nome               string
participante.tipo               char    J
participante.endereco.uf        string
quantidadeOfertada               int
marcaFabricante                 string  AUSENTE em item de serviço
modeloVersao                    string  AUSENTE em item de serviço
declaracaoConteudoNacional      bool
declaracaoMeEpp                 bool
declaracaoProgramasIntegridade  bool
declaracaoEquidadeGenero        char    ver 6.5
situacao                        string  ver 6.3 — AUSENTE em alguns casos
classificacao                   int     AUSENTE quando desclassificado
motivoDesclassificacao          string  texto livre do pregoeiro
empatadoComoMelhorClassificado  bool
situacaoNaFaseFechada...        string  ver 6.6
situacaoUltimaSolicitacaoAnexos char
situacaoUltimaDiligencia        char
valores.valorPropostaInicial          proposta original
valores.valorPropostaInicialOuLances  valor após disputa
```

Cada bloco de valor:

```
valorInformado                  decimal  pode estar ausente em grupo
valorCalculado.valorUnitario    decimal  ausente quando disputa por total
valorCalculado.valorTotal       decimal
```

**Regras de persistência:**
- usar `decimal`, nunca ponto flutuante — 4 casas, valores na casa dos milhões;
- **não recalcular** `valorTotal`; gravar o que veio;
- `marcaFabricante`/`modeloVersao` ausentes é comportamento normal, não erro;
- campos `situacao` existem em **dois níveis** com domínios diferentes —
  nunca misturar item e proposta;
- `possuiDiligenciaFinalizada` também aparece nos dois níveis com valores
  divergentes (grupo `true`, item interno `false`).

### 5.3 Nível MENSAGEM (chat)

```
chaveMensagemNaOrigem           uuid    ← CHAVE NATURAL para dedup
chaveCompra.idUasgIdentificacao int
chaveCompra.idModalidade        int
chaveCompra.numero              int
chaveCompra.ano                 int
chaveCompra.numeroUasg          int
identificadorItem               string  "G1"
texto                           string
categoria                       string  ver 6.7
dataHora                        string  "YYYY-MM-DD HH:mm:ss.SSS"
tipoRemetente                   string  ver 6.8
identificadorRemetente          string  opcional
identificadorDestinatario       string  opcional — CNPJ alvo da mensagem
```

**`identificadorDestinatario` é o campo que separa "convocação dirigida a
nós" de "convocação de concorrente".** É o que a interface precisa
destacar.

`dataHora` **não declara fuso**. Assumir horário de Brasília e registrar
a premissa explicitamente. É o relógio que sustenta prazo recursal —
gravar separado do `collected_at`.

### 5.4 Nível INFORMATIVO (quadro de avisos)

```
tipo                            char    "A"
dataHoraInclusao                string  ISO-8601 com microssegundos
mensagem                        string  texto longo, quebras preservadas
```

---

## 6. DOMÍNIOS OBSERVADOS

Guardar sempre o **código bruto**. Traduzir em tabela de domínio
separada, alimentada por observação. Nenhum destes está documentado
oficialmente.

### 6.1 `situacao` do item/grupo
```
"1"        Ativo
"2"        Cancelado
"3" "13"   Anulado
"4" "14"   Revogado
"5"        Suspenso
"6"        Deserto
"7"        Fracassado na análise
"8"        Fracassado (no julgamento)
"9"        Fracassado na disputa
```

### 6.2 `fase` do item/grupo
```
"E"   Aguardando julgamento (disputa encerrada)
"JE"  Aguardando habilitação
"PE"  Julgado e habilitado (aguardando encerramento)
"AR"  Julgado e habilitado (aberto para recursos)
"AC"  Julgado e habilitado (aberto para contrarrazões)
"D1"  Julgado e habilitado (aguardando decisão de recursos)
"D2"  Julgado e habilitado (decisão de recursos em análise)
"HE"  Julgado e habilitado (aguardando adjudicação)
"AE"  Adjudicado (aguardando homologação); com homologado=true, "Homologado"
"PR"  Aguardando reinício do julgamento/habilitação
"JR"  Reaberto para julgamento/habilitação
```

> 6.1, 6.2 e 6.4 confirmados em 30/12/2026 pela lista pública do portal
> (`GET /comprasnet-fase-externa/api/v1/enums`, sem captcha) e pela regra da página "Acompanhar
> Contratação". As fases anteriores à seleção (AS, AP, F, AA, LA, LF, AL...) estão em
> `Domain/SituacaoItem.cs`, única tradução usada nas telas, no Excel e nos alertas.
> A página também lê `qtdeAceitaSrp`, `qtdeAdjudicadaSrp` (registro de preços) e
> `resolucaoMargemPreferencia` (1=CIIA-PAC, 2=CICS); nenhuma resposta real com eles foi salva ainda.

### 6.3 `situacao` da proposta
```
ausente  proposta ativa, em disputa (amostra A)
"1"      desclassificada — observado com motivo "itens do grupo sem proposta"
"2"      desclassificada — observado com motivo técnico do pregoeiro
"3"      aceita — confirmado pela interface ("Aceita") em 22/12/2026, com o grupo em
         "Aguardando habilitação"; os itens do grupo trazem o mesmo código
"6"      vencedora / adjudicada — sempre com classificacao=1 e homologado=true
```

> `"1"` e `"2"` ambos aparecem acompanhados de `motivoDesclassificacao`.
> A distinção entre eles ainda não foi determinada. **HIPÓTESE:** `"1"`
> pode ser desclassificação automática pelo sistema e `"2"`
> desclassificação por ato do pregoeiro.

### 6.4 `tipoTratamentoDiferenciadoMeEpp`
```
"0"   Nenhum
"1"   Exclusividade ME/EPP
"2"   Subcontratação ME/EPP
"3"   Cota reservada ME/EPP
"9"   Sem benefícios ME/EPP
```

### 6.5 `declaracaoEquidadeGenero`
```
"N"   não possui
"O"   Ouro — confirmado pela interface ("Equidade de gênero (Ouro)")
"P"   observado
"B"   observado
```

### 6.6 `situacaoNaFaseFechadaModoAbertoFechado`
Só aparece em certame com modo de disputa Aberto/Fechado.
```
"5"   "7"   "11"   observados
```

### 6.7 `categoria` da mensagem
```
"8"    convocação para envio de anexos (com prazo no texto)
"9"    mensagem do pregoeiro ao licitante
"13"   evento de sistema (encerramento de convocação, etc.)
```

### 6.8 `tipoRemetente`
```
"0"   observado em convocação
"1"   observado em evento de sistema
"3"   observado em mensagem do pregoeiro
```

> `categoria` e `tipoRemetente` são domínios **independentes**. Não
> presumir correspondência entre eles.

---

## 7. O PARÂMETRO `captcha`

Todas as rotas exigem `?captcha={token}`.

Observações:
- prefixo `P1_` seguido de JWT (`alg: HS256`);
- payload contém campos legíveis: `passkey`, `sitekey`, `exp`, `kr`;
- **token diferente a cada requisição**, não por sessão;
- nenhum desafio visual foi apresentado ao navegar.

Interpretação: mecanismo **anti-abuso invisível**, não CAPTCHA de
identidade. Serve para distinguir chamada vinda do front oficial de
chamada automatizada.

### Postura adotada

**NÃO** reproduzir, reimplementar ou contornar o mecanismo de emissão.

A coleta deve carregar a página pública em navegador controlado
(Playwright headless) e disparar as chamadas **de dentro do contexto**,
via `page.request` ou `fetch` avaliado na página. O token é então emitido
pelo fluxo legítimo do portal. Sem login, sem credencial, sem forjar
nada.

Custo: mais lento que HTTP puro. Aceitável — o monitoramento opera em
escala de minutos.

### Conduta de coleta

- rate limiting conservador desde o primeiro dia;
- respeitar `max-age=600` do detalhamento;
- consultar apenas certames efetivamente marcados;
- User-Agent honesto;
- ler os termos de uso do portal antes de operação contínua;
- considerar consulta formal ao órgão — há canal ativo no dados.gov.br
  e roadmap declarado para 2026 de ampliação dos dados de resultado.

---

## 8. HIPÓTESES — STATUS ATUALIZADO

| # | Hipótese original | Status |
|---|-------------------|--------|
| 1 | id = UASG+modalidade+numero+ano | **CONFIRMADA** com 2 amostras; padding de 5 dígitos |
| 2 | `item = -1` significa todos os itens | **REFUTADA** — é o último grupo |
| 3 | `ordenacao-propostas=V` = valor | em aberto |
| 4 | `filtro=1` corresponde a filtro da interface | em aberto |
| 5 | token captcha tem expiração curta | **provável** — token muda a cada request; campo `exp` presente |
| 6 | sessão reutilizável direto nas APIs | **superada** — não é necessária; rotas são públicas |

Novas hipóteses registradas:

| # | Hipótese | Como testar |
|---|----------|-------------|
| 7 | Modalidades ≠ 05 seguem o mesmo padrão de id | capturar certame de outra modalidade |
| 8 | Certame só com itens avulsos usa path sem `itens-grupo` | capturar certame sem grupos |
| 9 | `situacao` de proposta `"1"` = automática, `"2"` = por ato do pregoeiro | comparar mais casos |
| 10 | `206` no chat traz header de total (`Content-Range` / `X-Total-Count`) | inspecionar Response Headers |
| 11 | `size` do chat aceita valores altos (100+) | testar `size=200` |

---

## 9. CANÁRIO DE DRIFT

Registrar em toda requisição:

```
x-version-number     observado: 6.4.0
```

Quando esse valor mudar, o front-end do portal mudou e os parsers podem
ter quebrado. Alerta barato e antecipado.

Complementar com:
- `response_hash` por endpoint (seção 31 do briefing original);
- `parser_version` em cada registro normalizado;
- alerta quando um campo obrigatório conhecido deixa de vir.

---

## 10. ESCOPO SUGERIDO DO MVP

Com o que está confirmado, o MVP não depende de agente local, sessão
autenticada nem credencial de cliente.

### Entrega 1 — Coletor
```
[ ] Carregar página pública via Playwright headless
[ ] Disparar chamadas de dentro do contexto (token legítimo)
[ ] Descobrir estrutura do certame (grupos + itens avulsos)
[ ] Coletar propostas de todos os participantes
[ ] Coletar chat (page=0, parar ao reencontrar UUID conhecido)
[ ] Coletar quadro informativo
[ ] Gravar raw response + hash + parser_version
```

### Entrega 2 — Normalização
```
[ ] Merge de item por numero (três fontes, graus diferentes de detalhe)
[ ] Propostas por participante+item, dedup por hash
[ ] Mensagens append-only por chaveMensagemNaOrigem
[ ] Informativos append-only
[ ] Tabelas de domínio alimentadas por observação
```

### Entrega 3 — Interface
```
[ ] Cadastro de processo (gerar ou informar identificador)
[ ] Dashboard com processos monitorados e contador de novidades
[ ] Tela do certame: resumo / itens / propostas / mensagens / avisos / dados brutos
[ ] Destaque para mensagens com identificadorDestinatario = CNPJ próprio
[ ] Diagnóstico e explorador de endpoints
```

### Fora do MVP
```
Envio de lance, resposta ao chat, anexos, recursos
Integração com LanceCore ou LicitaCore
Busca via PNCP (alimenta o cadastro; vem depois)
Descoberta automática via agente ("Minhas participações")
IA, alertas externos, multiportal
```

### Simulador

O `LanceCore.Simulator.ComprasGov` já existe com trava de loopback
certificada. As fixtures agora podem ser reais:

```
[ ] Fixtures das duas amostras, sanitizadas
[ ] Certame em disputa + certame homologado
[ ] Grupo + item avulso + item de serviço
[ ] Proposta classificada / desclassificada / vencedora
[ ] Chat com page=0 e page=1, com e sem destinatário
[ ] Categoria desconhecida ("99") — provar que o raw é preservado
[ ] Campos ausentes em posições diferentes
```

Sanitização: substituir CNPJ e razão social de terceiros por valores
fictícios estáveis. Preservar valores e estrutura. Remover o token
`captcha` — o simulador aceita qualquer valor.
