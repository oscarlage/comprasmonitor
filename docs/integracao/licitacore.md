# Extrator de dados de editais e integração ComprasMonitor → LicitaCore

O ComprasMonitor lê os documentos de cada oportunidade coletada (edital, termo de referência,
anexos), extrai dados institucionais e de contato do órgão, classifica natureza jurídica, esfera e
regime da contratação, e envia o que tem vínculo confiável com o órgão para o cadastro de contas e
contatos do LicitaCore. Os documentos são lidos numa pasta temporária e apagados em seguida:
ficam só os dados estruturados e os metadados de origem.

```
Opportunity ──► ExtracoesEditais (fila; Pendente)            ExtracaoBackgroundService, a cada 1 min
                 │  ReservarAsync (UPDATE condicional — um worker por edital)
                 ▼
  fontes: PNCP /arquivos  >  OpportunityDocuments.Url
                 │  DownloadSeguro (HTTPS, SSRF, limite de tamanho)  →  PastaTemporaria (apagada no fim)
                 ▼
  LeitorDocumentos: PDF (PdfPig) · DOCX (OpenXml) · ZIP (em memória, com limites)
                 ▼
  ExtratorDados + ClassificadorOrgao (determinístico, sem IA)
                 ▼
  DadosExtraidos + DocumentosExtracao  ──►  PayloadSincronizacao (só órgão, confiança ≥ 50)
                 │  SincronizacaoLicitaCore (HMAC, idempotente, backoff)
                 ▼
  LicitaCore POST /api/v1/integrations/comprasmonitor/orgaos  →  accounts / contacts / contact_data_sources
```

## Código

| Peça | Onde |
|---|---|
| Entidades e situações | `src/ComprasMonitor.Domain/Entities/ExtracaoEdital.cs` |
| Fila, reserva, processamento, situação final | `src/ComprasMonitor.Collector/Extracao/ExtracaoService.cs` |
| Fontes de documentos | `.../Extracao/FontesDocumentos.cs` |
| Download seguro (SSRF) | `.../Extracao/DownloadSeguro.cs` |
| Pasta temporária e limpeza de órfãos | `.../Extracao/PastaTemporaria.cs` |
| Leitura de PDF/DOCX/ZIP | `.../Extracao/LeitorDocumentos.cs` |
| Extração de dados | `.../Extracao/ExtratorDados.cs` |
| Natureza, esfera, regime | `.../Extracao/ClassificadorOrgao.cs` |
| CNPJ (numérico e alfanumérico), telefone, e-mail | `.../Extracao/Identificadores.cs` |
| Payload, cliente HMAC e sincronização | `.../Extracao/LicitaCore.cs` |
| Worker | `src/ComprasMonitor.Web/Infrastructure/ExtracaoBackgroundService.cs` |
| Telas | `Pages/Oportunidades/Index` (linha "Extração de dados", lote) e `Pages/Oportunidades/Extracao` (detalhe) |
| Testes | `tests/ComprasMonitor.UnitTests/ExtracaoTests.cs` (fixtures reais em `Fixtures/Extracao/`) |
| Lado LicitaCore | `app/Services/Integrations/ComprasMonitorOrgaoSyncService.php`, `app/Http/Controllers/Api/Internal/ComprasMonitorOrgaoController.php`, `app/Http/Middleware/VerifyComprasMonitorSignature.php` |

## Situações da extração

| Situação | Quando |
|---|---|
| Pendente | Na fila (inclusive aguardando nova tentativa após falha transitória). |
| Em processamento | Reservada por um worker (reserva de 20 min; vencida, volta a ser elegível). |
| Dados encontrados | Algum documento lido e ao menos um e-mail, telefone, responsável, CNPJ ou unidade do órgão. |
| Nenhum dado adicional | Documentos lidos sem dado do órgão, ou nenhum documento publicado. |
| Processamento parcial | Parte dos documentos lida e parte com falha, sem texto ou não suportada. |
| Falha | Nenhum documento pôde ser lido (404, corrompido, digitalizado, DOC, tentativas esgotadas). |
| Reprocessamento solicitado | Pedido manual na tela; entra no topo da fila. |

"Nenhum dado adicional" e "Falha" são distintos de propósito: o primeiro leu e não achou; o
segundo não conseguiu ler.

## Regras de extração

- **Vínculo** de cada dado: `Orgao`, `Terceiro` ou `Indeterminado`. Domínio de plataforma de pregão
  (BNC, BLL, Licitanet, compras.gov.br...) é terceiro; domínio público (.gov.br, .leg.br, .jus.br...)
  é do órgão quando é o domínio dominante do edital ou casa com o nome do órgão; e-mail .gov.br
  de outro órgão (ouvidoria da CGU, TCU) fica indeterminado. Telefone herda o vínculo do e-mail
  mais próximo. CNPJ igual ao do identificador PNCP é do órgão; após "contratada", "fornecedor",
  "fabricante", é terceiro.
- **Responsáveis**: só com cargo declarado no texto ("Pregoeiro: Fulano", "Fiscal do contrato –
  Fulana", ou bloco de assinatura nome/cargo). Cargo nunca é inferido.
- **Regime**: a menção a uma lei não basta. Pontua mais no preâmbulo e após verbos de regência
  ("regido pela", "nos termos da"); "subsidiariamente" rebaixa; valores ("R$ 13.303,00") não
  contam. Declarado só quando um regime domina. Comparado ao esperado pela natureza jurídica:
  confirmado, divergente (para revisão, sem correção automática), só declarado, só sugerido.
- **Endereço da sede**: só no preâmbulo do edital principal, após "com sede na", "situado na",
  "sediada à" etc.; corta no verbo seguinte ("torna público", "através", "inscrito") e exige um
  número. Mantido como escrito (o edital de Colorado traz "AnevidaBrasil nº 1250"). No corpo do
  edital "sede" fala do licitante ou do local de entrega, por isso fica de fora. Vai no v2 como
  `orgao.endereco` (o de maior confiança; CEP separado quando citado).
- **Campos já existentes** na oportunidade (número do processo, órgão, esfera) são usados só para
  conferência; nada é sobrescrito.
- **Reprocessamento** substitui os dados daquela extração (uma linha por oportunidade).

## Cadastro de órgãos (deduplicação)

`ConsolidacaoOrgaos` roda a cada ciclo do `ExtracaoBackgroundService`, depois da extração, e leva
cada extração concluída para `OrgaosColetados` / `ContatosOrgaos` / `OrigensContatosOrgaos`
(globais, sem empresa). Tela: **Órgãos** (`Pages/Orgaos`).

- Um órgão por CNPJ válido; extração sem CNPJ válido não entra (não há como atribuir o dado).
- Só entra dado do órgão, não inválido e com confiança ≥ `PayloadLicitaCore.ConfiancaMinima` (50).
- Contato único por órgão + tipo + chave: e-mail em minúsculas, telefone só dígitos (DDI+DDD),
  nome e unidade normalizados (`KeywordNormalizer`), domínio do site.
- Uma origem por contato e edital (índice único): reprocessar o edital não duplica nem conta de novo.
- As origens não têm chave estrangeira para a extração — sobrevivem à retenção de oportunidades.

## Formatos e limites

PDF com texto, DOCX e ZIP (até 2 níveis, 200 entradas, razão de compressão ≤ 150, orçamento total
descompactado). **DOC (Word 97-2003) e PDF digitalizado não são lidos**: não há conversor nem OCR
no container, e o documento aparece como "Não suportado" / "Sem texto". Habilitar OCR exigiria
instalar Tesseract na imagem — fica para decisão futura.

## Segurança

- Download só HTTPS com certificado válido; redirecionamento manual (máx. 5), cada destino
  revalidado; DNS resolvido e filtrado no `ConnectCallback` (nega loopback, RFC 1918, CGNAT,
  link-local/metadados 169.254.169.254, IPv6 local); sem proxy.
- Tamanho cortado durante a cópia; ZIP lido em memória (path traversal sem efeito).
- Pasta temporária em `/tmp/comprasmonitor-extracao` (fora de `wwwroot`, modo 700), apagada ao fim de
  cada edital; pastas com mais de 2 h são removidas a cada ciclo.
- Chamada ao LicitaCore: Bearer + HMAC-SHA256 de `timestamp\nnonce\nIdempotency-Key\ncorpo`, janela
  de 5 min, nonce não reutilizável. Segredos só em variável de ambiente; nunca em log.
- Contato de documento público chega ao LicitaCore com `marketing_eligibility = nao_avaliado`,
  `data_origin = comprasmonitor_edital` e finalidade registrada. Supressão:
  `marketing_suppressed_at`/`marketing_suppression_reason` (para o ARP Mailer respeitar).

## Configuração (web.env no VPS / user-secrets local)

| Variável | Padrão | |
|---|---|---|
| `EXTRACAO_ATIVA` | `false` | Feature flag do worker. |
| `EXTRACAO_CONCORRENCIA` | 2 | Editais em paralelo (1–8). |
| `EXTRACAO_TAMANHO_MAXIMO_MB` | 30 | Por arquivo baixado ou entrada de ZIP. |
| `EXTRACAO_DESCOMPACTADO_MAXIMO_MB` | 150 | Orçamento total por ZIP. |
| `EXTRACAO_MAX_ARQUIVOS` | 8 | Documentos por edital (edital e TR primeiro). |
| `EXTRACAO_MAX_PAGINAS_PDF` | 400 | |
| `EXTRACAO_TIMEOUT_DOWNLOAD_SEGUNDOS` / `EXTRACAO_TIMEOUT_LEITURA_SEGUNDOS` | 90 / 60 | |
| `EXTRACAO_MAX_TENTATIVAS` | 4 | Extração e sincronização (backoff 15 min·2ⁿ e 10 min·2ⁿ). |
| `EXTRACAO_LOTE_ENFILEIRAMENTO` | 500 | Oportunidades novas enfileiradas por ciclo. |
| `EXTRACAO_PASTA_TEMPORARIA` | `/tmp/comprasmonitor-extracao` | |
| `LICITACORE_URL` | — | Ex.: `https://app.licitacore.com.br`. Sem ela (ou token/segredo), nada é enviado. |
| `LICITACORE_TOKEN` / `LICITACORE_HMAC_SECRET` | — | Iguais a `COMPRASMONITOR_INTEGRATION_TOKEN` / `..._HMAC_SECRET` no LicitaCore. |

No LicitaCore: `COMPRASMONITOR_INTEGRATION_TOKEN`, `COMPRASMONITOR_INTEGRATION_HMAC_SECRET` e,
opcionalmente, `COMPRASMONITOR_TENANT_ID` (vazio = o único tenant ativo).

## Contrato v1 — `POST /api/v1/integrations/comprasmonitor/orgaos`

Headers: `Authorization: Bearer <token>`, `X-Timestamp` (epoch s), `X-Nonce` (16–64 alfanum.),
`Idempotency-Key` (SHA-256 hex de `extracaoId:corpo` — estável entre retentativas),
`X-Signature: sha256=<hmac>`.

```json
{
  "versao": 1,
  "origem": { "sistema": "comprasmonitor", "extracao_id": "uuid", "oportunidade_id": "uuid",
              "portal": "pncp", "conector": "pncp.api", "external_id": "76970326000103-1-000107/2025",
              "url": "https://...", "coletado_em": "2026-10-30T12:00:00+00:00" },
  "orgao": { "cnpj": "76970326000103", "nome": "MUNICIPIO DE COLORADO", "esfera": "municipal",
             "natureza_juridica": "administracao_direta", "uf": "PR", "municipio": "Colorado",
             "sites": ["colorado.pr.gov.br"],
             "telefones": [{ "numero": "554433211213", "origem": { ... } }] },
  "unidades": [{ "nome": "Secretaria Municipal de Saúde", "origem": { ... } }],
  "contatos": [{ "nome": null, "email": "licitacao@colorado.pr.gov.br", "cargo": null, "origem": { ... } },
               { "nome": "Rosimeire Chiquim", "email": null, "cargo": "Prefeita", "origem": { ... } }],
  "licitacao": { "numero_edital": "30/2025", "numero_processo": "137/2025", "modalidade": "...",
                 "objeto": "...", "regime_declarado": "lei_14133", "regime_esperado": "lei_14133",
                 "situacao_regime": "confirmado", "regulamento": null }
}
```

`origem` de cada item: `documento`, `url`, `pagina`, `trecho`, `confianca`, `metodo`.

Respostas: `200 {"status":"ok","account":{"id","public_id","created"},"contacts":[...],"units":[...],"warnings":[...]}`;
`409 CNPJ_CONFLICT` (CNPJ em mais de uma conta → "revisão necessária" no ComprasMonitor) ou
`IDEMPOTENCY_CONFLICT`; `422 INVALID_CNPJ` / validação (falha definitiva); `401` assinatura;
`503` não configurado / tenant indefinido (retentativa).

Regras no LicitaCore: conta só por CNPJ válido; campo preenchido nunca é sobrescrito; contato
deduplicado por e-mail (principal ou `extra_emails`) ou, sem e-mail, por nome dentro da conta;
unidade só é ligada a conta filha existente (sem CNPJ próprio não cria conta — o nome fica em
`custom_fields.comprasmonitor.unidades_identificadas`); esfera segue o modelo do tenant
(`sistema_s` e `empresa_publica` têm código próprio; distrital não tem e gera aviso); natureza
jurídica em `custom_fields.natureza_juridica`.

## Implantação e rollback

1. ComprasMonitor: migration `AddExtracaoEditais` (só cria `ExtracoesEditais`, `DadosExtraidos`,
   `DocumentosExtracao`). LicitaCore: migration `2026_10_30_000100_create_comprasmonitor_integration_tables`
   (cria `integration_receipts`, `contact_data_sources` e 5 colunas novas em `contacts`).
2. Subir com `EXTRACAO_ATIVA=false`; conferir `/health/db`. Ligar o flag e acompanhar
   `docker logs ... | grep Extração` e a tela de detalhe de alguns editais.
3. Configurar `LICITACORE_*` só depois de validar a extração.

Rollback: `EXTRACAO_ATIVA=false` (para o worker na hora); se necessário, `Down` das migrations
(remove só as tabelas/colunas novas) e volta da imagem anterior conforme `docs/DEPLOY.md`.
