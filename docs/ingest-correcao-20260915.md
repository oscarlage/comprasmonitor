# Correção da ingestão da extensão — 15/09/2026

## Causa comprovada

O log do container anterior registrou `Cannot write DateTime with Kind=Unspecified to PostgreSQL type 'timestamp with time zone', only UTC is supported` em `IngestChatPageAsync`. As capturas tinham datas de Brasília sem offset. No processo afetado, antes da correção havia zero itens e zero mensagens.

Os HTTP 200 também podiam não representar ingestão útil: a URL raiz retornava metadados da compra, e a rota de propostas de grupo era processada antes de existir o grupo no banco. A rota `em-selecao-fornecedores/participacoes/{cnpj}/itens/{grupo}/itens-grupo/propostas` não tinha classificador.

## Mudanças

- Datas do chat interpretadas em America/Sao_Paulo e convertidas para UTC. Informativos com offset também são normalizados para UTC.
- Metadados atualizam órgão/objeto; propostas criam o item/grupo antes da normalização.
- Rota de participante grava itens e propostas, relacionando ao grupo existente.
- URLs relativas e HTTP 206 suportados; paginação preservada sem retornar tokens captcha.
- Validação de origem/identificador/JSON, descarte explícito de respostas sem dados e 404 para processo não cadastrado.
- Lote transacional e lock por processo no PostgreSQL, evitando gravação parcial e disputas entre lotes concorrentes da extensão.
- Atualização de LastMessageAt e LastSyncAt apenas após processamento apropriado.

## Publicação e evidência

- Imagem: `comprasmonitor-web:ingest-20260915-131844`.
- Código: `/opt/comprasmonitor-releases/ingest-20260915-131844`, destino atual de `/opt/comprasmonitor-src`.
- Backup PostgreSQL validado em `database-before-pncp.dump` dentro dessa pasta (nome herdado do script de publicação).
- Rollback: container parado `comprasmonitor-web-before-ingest-20260915-131844`.
- Sem migration. Build e 36 testes passaram no VPS, sem Docker local.
- Capturas dos anexos reprocessadas no endpoint público com a chave fornecida pelo usuário: grupo com 16 propostas e chat com 10 mensagens, HTTP 200. As duas propostas dos itens internos foram reconstruídas a partir dos campos completos colados na mensagem e também aceitas com HTTP 200.
- Reenvio de cada lote retornou `novos: 0`, sem duplicação de mensagens/propostas.
- Horário real confirmado no PostgreSQL: `2026-09-14 12:44:11.075` de Brasília persistido como `2026-09-14 15:44:11.075+00`.
- Health público com banco OK. Demais containers mantiveram seus tempos de execução; nenhum outro serviço foi reiniciado.

Nenhuma chave de API, cookie ou token de captcha foi incluído neste documento ou nas fixtures de teste. A extensão existente funciona com a correção do backend, sem reinstalação.
