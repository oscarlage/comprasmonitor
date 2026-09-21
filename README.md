# ComprasMonitor

SaaS multi-tenant para monitorar certames públicos (Compras.gov.br / PNCP) e
alertar as pessoas certas quando algo relevante acontece: convocações,
mudanças de proposta, prazos.

## Arquitetura

```
src/
  ComprasMonitor.Domain        entidades, sem dependência de infraestrutura
  ComprasMonitor.Persistence   EF Core + Npgsql, migrations, RLS
  ComprasMonitor.Collector     coletor do Compras.gov via Playwright (PAUSADO — ver "Problemas conhecidos")
  ComprasMonitor.Web           Razor Pages (ASP.NET Core), autenticação por cookie
tests/
  ComprasMonitor.UnitTests
```

Multi-tenant por `CompanyId`, com duas camadas de defesa:

1. **Query filter do EF Core** (`ComprasMonitorDbContext`) — todo `DbSet` de
   dado de empresa é filtrado por `ICurrentCompanyAccessor.CompanyId`, que só
   é implementado lendo o claim do cookie autenticado (nunca de parâmetro de
   requisição). Esta é a defesa que **está realmente ativa hoje**.
2. **Row-level security no Postgres** (migração `AddRowLevelSecurity` e as
   subsequentes) — pensada como defesa em profundidade, mas hoje **inativa**
   porque a connection string usa um usuário com privilégio de superusuário
   (ver "Problemas conhecidos").

## Produção

**https://monitor.3ipcloud.com.br** — rodando no VPS `2.25.142.79`, mesmo
banco usado em desenvolvimento (ver ressalva de dados de teste abaixo).

```
comprasmonitor-web        container da aplicação (imagem comprasmonitor-web:latest,
                           publicado a partir de /opt/comprasmonitor-src no VPS),
                           porta 5200 em 127.0.0.1
comprasmonitor-postgres   mesmo container Postgres usado em desenvolvimento
comprasmonitor-net        rede Docker que liga os dois por nome de container
                           (Web usa Host=comprasmonitor-postgres na connection
                           string, não a porta 5435 exposta ao host)
nginx                     proxy reverso + TLS (Let's Encrypt via certbot),
                           config em /etc/nginx/sites-available/monitor
```

**Atenção:** o banco de produção hoje é o mesmo de desenvolvimento — contém
empresas e usuários de teste criados durante a implementação (ex.: "Empresa
Teste LTDA", "Empresa Alertas LTDA"). Migrar para um banco de produção
separado quando o sistema for usado por clientes reais.

### Como reimplantar após mudanças no código

Publicação PNCP em 15/09/2026: `/opt/comprasmonitor-src` agora é um link para
`/opt/comprasmonitor-releases/detalhes-20260915-133105`. Para novas publicações,
criar outra pasta de versão, preservar a anterior e atualizar o link após
validar a imagem. Não usar o comando de substituição abaixo sobre esse link.
Backup, imagem e validações: [registro da publicação PNCP](docs/pncp-oportunidades.md#publicação-no-vps-em-15092026).

```bash
# 1. Da máquina de desenvolvimento, sincronizar o código versionado
git archive --format=tar HEAD | ssh vps "rm -rf /opt/comprasmonitor-src && mkdir -p /opt/comprasmonitor-src && tar -x -C /opt/comprasmonitor-src"

# 2. No VPS: rebuild da imagem e troca do container
ssh vps "cd /opt/comprasmonitor-src && docker build -t comprasmonitor-web:latest . \
  && docker stop comprasmonitor-web && docker rm comprasmonitor-web \
  && docker run -d --name comprasmonitor-web --restart unless-stopped \
       --network comprasmonitor-net \
       -e ConnectionStrings__ComprasMonitor='Host=comprasmonitor-postgres;Port=5432;Database=comprasmonitor;Username=comprasmonitor;Password=<senha>' \
       -v comprasmonitor_web_keys:/root/.aspnet/DataProtection-Keys \
       -p 127.0.0.1:5200:8080 \
       comprasmonitor-web:latest"

# 3. Se houver migration nova, aplicar antes de trocar o container (via túnel SSH
#    para a porta 5435, como em desenvolvimento — ver seção "Rodando localmente")
```

O volume `comprasmonitor_web_keys` persiste as chaves de Data Protection
(cookies de autenticação e antiforgery) entre reimplantações — sem ele, todo
usuário logado seria deslogado a cada deploy.

## Rodando localmente

Pré-requisitos: .NET 10 SDK, acesso a um Postgres 17 (local ou remoto).

```bash
# 1. Configurar a connection string (nunca commitar isso em appsettings.json)
cd src/ComprasMonitor.Web
dotnet user-secrets set "ConnectionStrings:ComprasMonitor" "Host=...;Port=...;Database=comprasmonitor;Username=...;Password=..."

# 2. Aplicar as migrations
cd ../..
dotnet ef database update \
  --project src/ComprasMonitor.Persistence \
  --startup-project src/ComprasMonitor.Persistence \
  --connection "<mesma connection string>"

# 3. Rodar
cd src/ComprasMonitor.Web
dotnet run
```

`docker-compose.yml` na raiz sobe um Postgres local para desenvolvimento —
alternativa a apontar para um Postgres remoto via túnel SSH.

### Ambiente de desenvolvimento atual

Neste momento o Postgres de desenvolvimento roda num container isolado no
VPS `2.25.142.79` (nome `comprasmonitor-postgres`, porta 5435, bind em
`127.0.0.1`), acessado via túnel SSH (`ssh -f -N -L 15435:127.0.0.1:5435 vps`)
porque a máquina de desenvolvimento local não suporta rodar Docker Desktop.

## Módulos entregues

### Oportunidades PNCP

- `/Oportunidades`: pesquisa de contratações com propostas abertas por UF, órgão/CNPJ, unidade e modalidade, com paginação e filtro textual por página.
- Inclusão no cadastro monitorado com identidade PNCP, deduplicação por empresa e vínculo Compras.gov opcional e confirmado manualmente.
- Requer a migration `AddPncpOpportunities`. Consulta, limites, impacto no banco e validações: [documentação PNCP](docs/pncp-oportunidades.md).

### Autenticação (cookie-based)
- `Pages/Account`: signup público (cria `Company` + usuário `Admin`), login,
  logout.
- `AuthenticatedCurrentCompanyAccessor` lê o `company_id` de um claim no
  cookie assinado.
- Senhas com `Microsoft.AspNetCore.Identity.PasswordHasher<User>`.

### Empresa
- `Pages/Empresa/Configuracoes`: edição de nome e CNPJ da empresa logada.

### Processos
- `Pages/Processos`: listagem, cadastro manual (calcula o identificador
  Compras.gov de 17 dígitos — `ComprasGovIdentifier`), detalhes (itens/
  participantes, hoje só populados via sincronização futura) e edição de
  status de monitoramento.

### Coletor do Compras.gov — **PAUSADO**
- `ComprasMonitor.Collector`: cliente Playwright + parsers + orquestrador de
  sincronização (`ComprasGovSyncService`), prontos mas não operacionais em
  produção. Ver "Problemas conhecidos" abaixo — **não tentar reativar sem
  entender o bloqueio de captcha primeiro**.

### Descoberta de processos vinculados à empresa (via login gov.br)
- A extensão observa `/comprasnet-fase-externa/v1/compras/participacoes` (a listagem de
  processos vinculados ao CNPJ da empresa, visível no Compras.gov depois do login gov.br) e
  envia para `POST /api/ingest/comprasgov/participacoes` (`ParticipacoesEndpoint`), que cria
  automaticamente um `Process` (`Origin = Agente`, monitoramento ligado por padrão) para cada
  processo ainda não cadastrado, com dedup por `comprasGovId` e vínculo PNCP automático quando
  possível. Sem confirmação manual — decisão explícita do usuário.
- "Modo diagnóstico" opt-in na extensão (`browser-extension/options.html`) +
  `POST /api/ingest/comprasgov/diagnostico` + `Pages/Empresa/Descoberta` continuam existindo
  como ferramenta de mapeamento para o **próximo** endpoint desconhecido — foi assim que este
  aqui foi mapeado antes de virar parser de verdade (ver regra do projeto contra capability
  fake). Detalhes, amostra real capturada e o que ainda falta (paginação, significado de
  `filtro=1` vs `filtro=2`):
  [docs/descoberta-processos-empresa.md](docs/descoberta-processos-empresa.md).

### Alertas e responsáveis
Módulo para notificar (Telegram/e-mail/WhatsApp) as pessoas certas quando
algo relevante acontece num certame monitorado.

- `ProcessAssignment`: um processo pode ter **múltiplos responsáveis**
  (papel: vendedor/gerente/observador). Só é elegível um usuário já
  cadastrado no sistema com e-mail e ao menos um telefone (`User.Telefones`)
  — checagem feita em `Pages/Processos/Details` (seção "Responsáveis"), não
  no banco.
- `User.GerenteComercial`: designação de negócio, **independente** do
  `UserRole` (Admin/Member, que é permissão de sistema). O gerente comercial
  é responsável por todos os vendedores da empresa — recebe todo alerta
  crítico/alto e é quem recebe o alerta de um processo sem responsável
  atribuído. Mais de um usuário pode ser gerente comercial. Quem cria a
  empresa (signup) começa marcado como gerente comercial por padrão;
  editável em `Pages/Usuarios`.
- `NotificationChannel`: canais de notificação por usuário (Telegram/e-mail/
  WhatsApp), com janela de silêncio opcional. **Sem interface ainda** —
  hoje não há como um usuário cadastrar um canal, então nenhum
  `AlertDelivery` chega a ser criado (ver abaixo).
- `AlertRule`: catálogo de eventos por empresa (`DefaultAlertRules.Catalog`
  semeia o padrão em toda empresa nova, via signup ou migration).
- `Alert` / `AlertDelivery`: o alerta em si e cada tentativa de entrega, com
  `DedupKey` (evita re-notificar o mesmo evento a cada sincronização) e
  token de reconhecimento único.
- `AlertEngine` (`ComprasMonitor.Collector/Alerting`): motor de eventos,
  cobrindo por enquanto só `convocacao_dirigida` — roda sobre o delta de
  mensagens novas de cada sincronização (`ComprasGovSyncService`), nunca
  varrendo a tabela inteira. Testado diretamente contra o Postgres real
  (mensagem simulada, já que o coletor está pausado — ver "Problemas
  conhecidos"): cria o alerta com severidade/prazo corretos, não duplica ao
  reprocessar a mesma mensagem, e ignora mensagem dirigida a terceiro.
- `DeadlineExtractor` (`ComprasMonitor.Collector/Alerting`): extrai o prazo
  do texto livre da convocação (regex para os formatos conhecidos — ver
  código). Nunca suprime o alerta por falha de extração; grava `PrazoEm`
  `NULL` e segue.

**Ainda não implementado:** demais eventos do catálogo (só
`convocacao_dirigida` está ligado ao motor por enquanto), interface para
cadastrar canais de notificação, entrega efetiva (Telegram/e-mail/
WhatsApp — hoje `AlertDelivery` fica em `Pendente` sem nada que a processe),
endpoint de reconhecimento (`GET /ack/{token}`), escalonamento, tela de
regras/histórico de alertas.

**Como validar de ponta a ponta hoje:** como o coletor está pausado, não há
mensagem real chegando via sincronização. Para ver o motor funcionando é
preciso inserir uma `Message` manualmente (categoria `"8"`,
`IdentificadorDestinatario` = CNPJ da empresa) e chamar
`AlertEngine.EvaluateNovasMensagensAsync` — é assim que foi validado nesta
sessão.

## Problemas conhecidos

### 1. Coletor automatizado bloqueado por hCaptcha (14/09/2026)

O Compras.gov apresenta um desafio hCaptcha **interativo** (puzzle de
imagens) para qualquer automação via Playwright/Chromium — testado em duas
redes completamente diferentes (estação de desenvolvimento e o VPS) e em
dois modos de renderização (headless e não-headless via Xvfb, Chromium
real). Em todos os casos a SPA trava no captcha antes de chamar qualquer
endpoint de itens/propostas/chat; uma chamada `fetch()` manual sem captcha
válido retorna `204 No Content` vazio.

Não é reputação de IP nem headless vs. headed. Resolver isso exigiria
técnicas de evasão de fingerprint de automação (esconder
`navigator.webdriver`, forks "stealth" do Chromium, etc.), o que este
projeto optou por **não fazer** — seria contornar deliberadamente um
controle anti-abuso do portal.

Detalhes completos, incluindo o histórico dos testes, em
`COMPRASGOV_API_MAPEADA.md` (ver adendo no topo do arquivo) e no código de
`ComprasMonitor.Collector/ComprasGovClient.cs`.

**Decisão:** coletor pausado. Cadastro de processos continua manual pela
interface. Alternativas a avaliar no futuro: API oficial com credencial,
acordo com o órgão, ou uso do PNCP (API oficial, sem captcha, mas sem
chat/mensagens/propostas em tempo real) como fonte complementar de
descoberta/cadastro.

### 2. Row-level security dormente

A connection string usada pela aplicação conecta como o usuário
`comprasmonitor`, que é o `POSTGRES_USER` do container — e por padrão essa
role recebe privilégio de superusuário na imagem oficial do Postgres.
Superusuário **sempre ignora RLS**, mesmo com `FORCE ROW LEVEL SECURITY`.
Ou seja: as políticas de RLS criadas nas migrações existem no banco, mas não
estão sendo de fato aplicadas — o isolamento entre empresas hoje depende
inteiramente do query filter do EF Core (camada de aplicação).

Não corrigido ainda (fora do escopo das mudanças em que foi encontrado).
Para corrigir: criar uma role de aplicação sem `SUPERUSER`, com apenas os
grants necessários nas tabelas, e trocar a connection string para usá-la —
sem mexer no usuário `POSTGRES_USER` original (que o container usa para
inicialização).

## Testes

```bash
dotnet build
dotnet test
```

1 teste de exemplo existe hoje (`ComprasMonitor.UnitTests`); a suíte cresce
junto com as próximas entregas.
