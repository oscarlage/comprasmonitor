# ComprasMonitor

SaaS multi-tenant para empresas que vendem ao setor público e ao Sistema Indústria. Faz três
coisas:

1. **Descobre oportunidades** — coleta automaticamente os murais de compras das federações da
   indústria (FIEMG, FIEB, FIRJAN, ...), o PNCP e a CELIC-RS, pontua cada oportunidade contra as
   palavras-chave da empresa e destaca as **fortes** (relevância ≥ 50%).
2. **Monitora processos** — certames em que a empresa participa (Compras.gov, PNCP, portais das
   federações): itens, propostas, mensagens, esclarecimentos, documentos e prazos.
3. **Avisa as pessoas certas** — alertas na tela (crítico com som), resumo de oportunidades
   fortes por e-mail e integração com o Cowork para análise técnica de editais.

Produção: **https://monitor.3ipcloud.com.br** — deploy em [docs/DEPLOY.md](docs/DEPLOY.md).

## Estrutura

```
src/
  ComprasMonitor.Domain        entidades e contratos (IOpportunityConnector, PortalIds, ConnectorIds)
  ComprasMonitor.Persistence   EF Core + Npgsql, migrations, query filter por empresa, RLS
  ComprasMonitor.Collector     conectores, motor de relevância, alertas, sincronizações, integração Cowork
  ComprasMonitor.Web           Razor Pages, endpoints de API e os serviços em segundo plano
tests/
  ComprasMonitor.UnitTests     xUnit (parsers com fixtures HTML/JSON reais, motor de relevância, regras)
browser-extension/             extensão Chrome que captura o Compras.gov logado do usuário
tools/                         EntradaAssistida, ObterRefreshToken (OAuth do Google Drive)
docs/                          arquitetura, investigações e procedimentos
```

Stack: .NET 10, ASP.NET Core Razor Pages, EF Core + PostgreSQL 17, MailKit, Docker.

## Multi-tenant

Todo dado de empresa tem `CompanyId`. O isolamento efetivo é o **query filter do EF Core**
(`ComprasMonitorDbContext`), alimentado por `ICurrentCompanyAccessor` — que só lê o claim do
cookie autenticado, nunca parâmetro de requisição. Serviços em segundo plano criam um contexto
por empresa com `ComprasMonitorDbContextFactory.Create(connectionString, companyId)`.

As políticas de **RLS** existem no banco mas estão **inativas**: a aplicação conecta como
`comprasmonitor`, que é superusuário (`rolsuper` e `rolbypassrls`), e superusuário ignora RLS.
Corrigir exige uma role de aplicação sem esses privilégios.

**Dados globais** (sem `CompanyId`, compartilhados por todas as empresas): oportunidades
(`Opportunities` e filhas), configuração e logs dos conectores (`ConnectorSettings`,
`ConnectorRunLogs`). O que é por empresa: decisões sobre oportunidades, alertas, processos,
palavras-chave próprias, abrangência da coleta, configurações de notificação.

## Módulos

### Oportunidades (conectores)

- **Conectores**: lista única em `OpportunityConnectorRegistry`; tabela de portais, técnica de
  coleta e portais não cobertos em [docs/ARQUITETURA_CONECTORES.md](docs/ARQUITETURA_CONECTORES.md).
  PNCP: [docs/pncp-oportunidades.md](docs/pncp-oportunidades.md).
- **Agendamento**: `OpportunitySyncBackgroundService`, um conector por vez, frequência por
  conector em `ConnectorSettings` (padrão 60 min; PNCP 6 h). Cada execução vira uma linha em
  `ConnectorRunLogs` (status, contagens, erro com o ponto de origem). Falha de um conector não
  afeta os demais.
- **Relevância**: `RelevanceEngine` compara título, objeto, descrição, itens e nomes de documentos
  normalizados (`KeywordNormalizer`: sem acento, sem caixa) com as palavras-chave
  (`/Conectores/Keywords`). O detalhe (itens/documentos) só é buscado para candidatas.
- **Fortes**: `OportunidadesFortes.Pendentes` — relevância ≥ `OpportunitySyncService.AlertThreshold`
  (50), ainda abertas, não decididas e que não viraram processo. Regra única usada pela aba
  `/Oportunidades/Fortes`, pelos alertas e pelo resumo por e-mail.
- **Abrangência** (`/Conectores/Abrangencia`): restringe a coleta por região, UF, cidade e esfera.
- **Telas**: `/Oportunidades` (todas), `/Oportunidades/Fortes` (decidir: participar/descartar),
  `/Oportunidades/Pncp` (busca manual no PNCP), `/Conectores` (saúde, execuções, botão Testar).

### Processos

- `/Processos`: cadastro manual, a partir de uma oportunidade ("Participar") ou descoberto pela
  extensão; responsáveis (vendedor/gerente/observador), itens, propostas, mensagens,
  esclarecimentos, documentos, agenda e relatório.
- Identidade por portal em `ProcessSources` (ver docs de arquitetura).
- Sincronizações automáticas:
  - `ComprasApiSyncBackgroundService` — itens e resultado pela API de dados abertos do Compras.gov.
  - `ConnectorProcessSyncBackgroundService` — processos do SCA da FIEB (`sca.fieb.org.br`): datas,
    lotes/itens, esclarecimentos, documentos e status.
  - Extensão de navegador (`browser-extension/`) → `POST /api/ingest/comprasgov`: mensagens,
    participantes e propostas em disputa, capturados da sessão do próprio usuário. Autenticada
    por chave de API (`/Empresa/ChavesApi`). O painel na página do certame mostra o que foi
    capturado, o que falta (itens e trechos do chat) e abre o próximo item pendente, um por
    clique: [docs/extensao-painel.md](docs/extensao-painel.md). Descoberta dos processos vinculados ao CNPJ:
    [docs/descoberta-processos-empresa.md](docs/descoberta-processos-empresa.md).
- O coletor automático do Compras.gov via Playwright (`ComprasGovClient`) está **pausado**: o
  portal exige hCaptcha interativo e o projeto não contorna controles anti-automação. Detalhes em
  `COMPRASGOV_API_MAPEADA.md`.

### Alertas e notificações

- `AlertEngine`: convocação dirigida ao CNPJ da empresa (mensagens novas), oportunidade
  relevante (por lote, uma vez por empresa) e outros eventos de `DefaultAlertRules.Catalog`.
- Entrega real hoje: canal **Sistema** (in-app, `GET /api/alertas/pendentes` +
  `wwwroot/js/alertas-criticos.js`, com reconhecimento). Telegram e WhatsApp têm só a
  configuração salva (`/Empresa/CanaisEnvio`, `/Usuarios/MeusCanais`), sem envio.
- **Resumo de oportunidades fortes por e-mail** (`ResumoFortes`, `/Empresa/ResumoEmail`):
  horários configuráveis (padrão 07h, 12h e 16h, de Brasília) — o primeiro do dia leva a lista
  completa, os demais só as novas. Um e-mail por destinatário (`ResumoDestinatario`), cada um com
  filtros opcionais de UF, órgão (CNPJ e/ou nome — o CNPJ só existe nas oportunidades do PNCP) e
  palavras-chave da empresa (`FiltroResumo`); sem filtro recebe tudo (o gestor). Junto vai a
  contagem das abertas abaixo do limite de forte, só informativa. SMTP da empresa em
  `/Empresa/CanaisEnvio` (senha protegida por Data Protection; Gmail exige senha de app). Falhas
  de envio esperam de 5 min a 2 h entre tentativas (por empresa ou por destinatário) e aparecem
  na tela.

### Integração Cowork (análise técnica)

"Participar" envia os arquivos do processo ao Google Drive; o plugin `licitacoes` do Cowork
analisa e devolve o resultado, exibido no processo. Ver [docs/integracao/cowork.md](docs/integracao/cowork.md).
Ligada por `INTEGRACAO_COWORK_ATIVA`.

### Contas

Signup cria `Company` + usuário Admin; login por cookie; usuários e convites de demonstração
(trial: somente leitura, expiram junto com o convite) em `/Usuarios`.

## Rodando localmente

Pré-requisitos: .NET 10 SDK e um Postgres 17 (`docker-compose.yml` sobe um local; ou túnel SSH
para o do VPS: `ssh -f -N -L 15435:127.0.0.1:5435 vps`).

```bash
cd src/ComprasMonitor.Web
dotnet user-secrets set "ConnectionStrings:ComprasMonitor" "Host=...;Port=...;Database=comprasmonitor;Username=...;Password=..."
cd ../..
dotnet ef database update --project src/ComprasMonitor.Persistence --startup-project src/ComprasMonitor.Persistence --connection "<mesma connection string>"
dotnet run --project src/ComprasMonitor.Web
```

Configuração opcional: `ConnectorProxy:Url`/`ConnectorProxy:Hosts` (portais que bloqueiam o IP
do servidor, ver `HostProxy`) e as variáveis do Cowork.

## Testes

```bash
dotnet build
dotnet test tests/ComprasMonitor.UnitTests
```

Parsers são testados contra fixtures reais em `tests/ComprasMonitor.UnitTests/Fixtures`.

## Problemas conhecidos

- **RLS inativo** (usuário superusuário) — ver "Multi-tenant".
- **Banco de produção compartilhado com desenvolvimento**: contém empresas de teste. Separar antes
  de clientes reais.
- **Coletor Compras.gov pausado** (hCaptcha) — mensagens e propostas dependem da extensão.
- **Telegram/WhatsApp sem envio**.
- **Repositório sem remote Git** configurado.
