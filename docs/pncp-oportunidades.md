# Oportunidades PNCP

Implementado em 15/09/2026: `/Oportunidades`, acessível apenas após login, consulta contratações com recebimento de propostas aberto e adiciona a contratação selecionada aos processos da empresa, no status Interesse.

## Contrato e limites

- Consulta: `GET https://pncp.gov.br/api/consulta/v1/contratacoes/proposta`.
- Contrato verificado: `https://pncp.gov.br/api/consulta/v3/api-docs`.
- Filtros enviados: dataFinal (yyyyMMdd), uf, cnpj, codigoUnidadeAdministrativa, codigoModalidadeContratacao, pagina e tamanhoPagina=50.
- **CNPJ opcional na tela, inclusive com unidade/UASG.** A API rejeita a combinação unidade sem CNPJ (HTTP 422 real). Por isso, sem CNPJ o cliente omite a unidade na requisição e aplica a correspondência na página retornada; com CNPJ envia ambos ao PNCP.
- O período de encerramento possui data inicial e final obrigatórias, validadas e inclusivas. A API recebe a data final; o cliente filtra os dias de encerramento publicados pela fonte na página retornada, sem converter fuso horário. Datas ausentes/inválidas não correspondem ao período.
- Palavras são filtradas sem diferenciação de acentos/maiúsculas no objeto, órgão e unidade dos 50 registros da página. Não é uma pesquisa textual global. Os totais são da API, anteriores aos filtros locais de período, palavras e unidade sem CNPJ, e a navegação preserva todos os filtros.
- Esta consulta cobre editais com propostas abertas, não itens de planos anuais de contratação (PCA).
- Importação reconsulta `GET https://pncp.gov.br/api/consulta/v1/orgaos/{cnpj}/compras/{ano}/{sequencial}` (até 02/10/2026 era `/api/pncp/v1/...`, que passou a responder 301) e valida a identidade retornada. Não confia em metadados enviados pelo navegador.
- Timeout de 25 segundos, limite de resposta de 10 MiB, URLs fixas, sem redirects, cancelamento e logs de falhas. HTTP 204 representa página vazia; erro HTTP/JSON/timeout não é tratado como ausência de oportunidades.

## Banco e compatibilidade

Migration `20260915144600_AddPncpOpportunities`:

- Acrescenta metadados PNCP opcionais à tabela `Processes`; não cria tabelas de oportunidades paralelas.
- Torna `ComprasGovId` opcional. Mantém seu índice único por empresa e acrescenta índice único `(CompanyId, PncpId)` para idempotência, inclusive em requisições concorrentes no PostgreSQL.
- Preserva o filtro de empresa e as políticas RLS existentes, sem ampliar permissões.
- Identificadores, unidade, modalidade e número PNCP não são convertidos automaticamente para códigos Compras.gov. O vínculo pode ser confirmado na edição do processo, preenchendo os códigos Compras.gov e marcando a confirmação.
- Datas de abertura/encerramento são preservadas como strings da fonte, que não informa offset; `PncpConsultadoEm` registra o instante UTC da importação.
- Não preenche `LastSyncAt`: importar uma oportunidade não significa sincronizar itens/chat.
- O rollback é bloqueado enquanto houver oportunidades PNCP, para não apagar suas referências ou fabricar identificadores Compras.gov.

Aplicar a migration no banco correto **antes** de iniciar a nova versão:

```powershell
dotnet ef database update --project src/ComprasMonitor.Persistence --connection "<connection string do ambiente>"
```

O README informa banco compartilhado entre desenvolvimento e produção. A migration foi aplicada no VPS em 15/09/2026 após backup validado, conforme registro abaixo. O índice novo exige lock durante a criação; programar a aplicação conforme o volume de `Processes`.

## Publicação no VPS em 15/09/2026

Atualização dos filtros publicada como `comprasmonitor-web:pncp-filtros-20260915-130537`.
O link `/opt/comprasmonitor-src` aponta agora para `/opt/comprasmonitor-releases/pncp-filtros-20260915-130537`.
Inclui início/fim do período de encerramento e CNPJ opcional com UASG; sem alteração de schema.
Build e 33 testes passaram no VPS. Login público HTTP 200 e banco `status=ok`.
Os 20 containers persistentes restantes mantiveram IDs, horários de início e contagens de reinício.
A verificação autenticada desta atualização foi bloqueada pela revisão automática (motivo não detalhado); não foi executada.
Backup e container anterior foram preservados na nova pasta de versão e em `comprasmonitor-web-before-pncp-filtros-20260915-130537`.

Registro da publicação inicial:

- URL: https://monitor.3ipcloud.com.br/Oportunidades
- Imagem: `comprasmonitor-web:pncp-20260915-120415` (também marcada `latest`).
- Código publicado: `/opt/comprasmonitor-releases/pncp-20260915-120415`; `/opt/comprasmonitor-src` aponta para essa pasta. A publicação inclui as alterações locais ainda não commitadas.
- Backup PostgreSQL: `/opt/comprasmonitor-releases/pncp-20260915-120415/database-before-pncp.dump`, validado com `pg_restore --list`.
- Migration aplicada transacionalmente: `20260915144600_AddPncpOpportunities`. Contagens preservadas: 3 empresas, 7 usuários, 3 processos.
- Container anterior preservado e parado: `comprasmonitor-web-before-pncp-20260915-120415`. Configuração anterior guardada no arquivo protegido `previous-container.json` da versão; não imprimir esse arquivo, pois contém configuração sensível.
- Código anterior preservado: `/opt/comprasmonitor-src-before-pncp-20260915-120415`.
- Build e 27 testes executados no VPS; nenhum Docker local utilizado.
- HTTPS público: login HTTP 200, `/health/db` HTTP 200 com `status=ok`; Oportunidades exige login.
- Validação autenticada interna, com sessão temporária de empresa vazia e sem gravação de dados: Oportunidades e Processos HTTP 200; filtro de unidade sem CNPJ exibe a validação.
- Consulta real ao PNCP a partir do VPS: timeout de 25 segundos. Busca/importação com dados reais ainda depende da disponibilidade do provedor.

Para rollback da aplicação, parar a versão atual e restaurar o nome/execução do container anterior. Manter a migration aditiva no banco; não reverter o schema se já houver oportunidades PNCP cadastradas.

## Validação

```powershell
dotnet build
dotnet test
dotnet ef migrations has-pending-model-changes --project src/ComprasMonitor.Persistence
```

Testes cobrem contrato de query, acentos, identidade inválida/divergente, respostas vazias/indisponíveis, importação idempotente, isolamento por empresa e restrição única no SQLite. A concorrência específica do PostgreSQL tem proteção pelo índice e tratamento da violação única; não foi exercitada em PostgreSQL real nesta entrega.

Em consultas reais, o OpenAPI respondeu e a API confirmou a validação de unidade/CNPJ; consultas de propostas também apresentaram timeout e erro de comunicação com o banco do PNCP. A publicação e a migration estão concluídas; a validação de busca/importação com uma oportunidade real ainda depende de uma resposta saudável da fonte.

## Escopo seguinte

Atualização periódica de dados PNCP, busca textual global/indexação, PCA e alertas por alterações PNCP não estão ativados nesta entrega. A extensão e o coletor Compras.gov mantêm seu fluxo atual.
