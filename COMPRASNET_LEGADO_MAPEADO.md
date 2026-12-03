# COMPRASNET LEGADO (comprasnet.gov.br) — achado preliminar

Versão: 1.0 — 15/09/2026
Não confundir com `COMPRASGOV_API_MAPEADA.md` (portal cnetmobile.estaleiro.serpro.gov.br,
protegido por hCaptcha, mapeado ali). Este documento é sobre um portal **diferente**:
o Comprasnet legado, em `comprasnet.gov.br`, que parece ser um sistema mais antigo,
ainda no ar, com páginas ASP clássicas renderizadas no servidor.

## Por que isso importa

Diferente do cnetmobile (SPA + API JSON protegida por hCaptcha, ver ADENDO 1-3 do
outro mapeamento), este portal legado **não apresentou nenhum desafio de captcha** nas
duas URLs testadas — HTML puro, sem JavaScript de proteção, sem SPA. Categoria de
risco bem diferente: potencialmente coletável por requisição HTTP simples, sem
navegador, sem os problemas de automação já documentados no outro portal.

**Ainda não construído nada em cima disso — só o levantamento abaixo.** Antes de
automatizar, checar: sobreposição de dados com a API oficial de dados abertos já
integrada (`dadosabertos.compras.gov.br`, ver `ComprasApiClient.cs`) e com o PNCP —
pode ser a mesma informação por outra porta, ou pode ser complementar (órgãos que
ainda operam só pelo sistema legado).

## URLs testadas

### `GET /ConsultaLicitacoes/ConsLicitacaoDia.asp`

Licitações publicadas no Diário Oficial da União no dia corrente. Testado em
15/09/2026: HTTP 200, HTML server-rendered (charset `iso-8859-1`), sem captcha, sem
cookie de sessão. Retornou 5 registros reais no dia do teste, cada um com:

```
Órgão (razão social)
Código da UASG
Modalidade + Número (ex.: "Pregão Eletrônico N° 90350/2026 - (Lei N° 14.133/2021)")
Objeto (texto livre)
```

Paginação simples via `?pagina=N` (GET, não POST) — confirmado no JS da própria
página (`PaginarItens` monta `ConsLicitacaoDia.asp?pagina=' + intPagina`).

### `GET /ConsultaLicitacoes/ConsLicitacao_Relacao.asp`

Listagem/relação filtrável — parâmetros visíveis direto no JS da página
(`Navegacao(i)` monta a URL): `numprp, dt_publ_ini, dt_publ_fim, chkModalidade,
chk_concor, chk_pregao, chk_rdc, optTpPesqMat, optTpPesqServ, chkTodos,
chk_concorTodos, chk_pregaoTodos, txtlstUf, txtlstMunicipio, txtlstUasg,
txtlstGrpMaterial, txtlstClasMaterial, txtlstMaterial, txtlstGrpServico,
txtlstServico, txtObjeto, numpag`. Testado sem nenhum filtro preenchido — retornou
uma página vazia (6976 bytes, sem registros) em vez de erro; **não testado ainda com
filtros reais preenchidos** (ex.: UF + data), nem confirmado se todos os parâmetros
são obrigatórios ou só opcionais tornados explícitos pelo JS.

## Em aberto (não investigado ainda)

- Confirmar se esses dados são um subconjunto do que já vem via PNCP/dados abertos,
  ou se há cobertura complementar (ex.: órgãos municipais que só publicam aqui).
- Testar `ConsLicitacao_Relacao.asp` com filtros reais preenchidos.
- Descobrir a página de detalhe de cada licitação (para extrair UASG/modalidade/
  número/ano de forma estruturada em vez de parsear o texto livre do título).
- Comportamento sob volume — mesmo sem captcha aparente, testar com rate limiting
  conservador desde a primeira tentativa real (lição do episódio de hoje com a API do
  PNCP: qualquer fonte pública pode ter proteção de volume mesmo sem captcha visível).
- Encoding: página declara `iso-8859-1`, não UTF-8 — atenção ao decodificar.

## Decisão

Nenhum código escrito ainda. Retomar quando houver decisão de investir nessa fonte
como caminho de descoberta automática de novos certames (hoje só existe o PNCP via
`/Oportunidades`).
