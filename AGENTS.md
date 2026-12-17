# AGENTS.md

Guia para agentes de código neste repositório. Visão geral do produto: [README.md](README.md).

## Idioma

- Conversa, documentação, comentários, mensagens de commit e textos de tela: **português do Brasil**.
- Nomes no código: o padrão já usado — domínio em inglês nas entidades antigas (`Process`,
  `Opportunity`), português nas mais novas e nas regras de negócio (`OportunidadesFortes`,
  `ResumoFortes`, `ProcessoCowork`). Siga o arquivo que está editando.
- DTOs de APIs externas mantêm os nomes de campo exatos da API (ex.: `sNrProcessoDisplay`).

## Comandos

```bash
dotnet build                                   # warnings são erros (Directory.Build.props)
dotnet test tests/ComprasMonitor.UnitTests     # ~310 testes, SQLite em memória, sem rede
dotnet run --project src/ComprasMonitor.Web    # exige ConnectionStrings:ComprasMonitor (user-secrets)

# migration nova
dotnet ef migrations add <Nome> --project src/ComprasMonitor.Persistence --startup-project src/ComprasMonitor.Persistence
```

`TreatWarningsAsErrors` inclui avisos do NuGet: um alerta de vulnerabilidade novo (NU1902/NU1903)
quebra o restore — no build da imagem também. Corrija fixando a versão corrigida do pacote
transitivo no `.csproj`, com comentário.

## Mapa do código

| Precisa mexer em | Onde |
| --- | --- |
| Conector de oportunidades novo | `src/ComprasMonitor.Collector/Opportunities/<Portal>/` + `ConnectorIds`/`PortalIds` + `OpportunityConnectorRegistry` (único lugar de registro) + tabela em `docs/ARQUITETURA_CONECTORES.md` |
| Portal na plataforma Paradigma (`/portal/Mural.aspx`) | só uma instância nova em `ParadigmaPortal` — sem código novo |
| Pontuação / palavras-chave | `RelevanceEngine`, `KeywordNormalizer`, `KeywordService` |
| Regra de "forte" | `OportunidadesFortes.Pendentes` — única; aba, alertas e e-mail usam ela |
| Persistência de oportunidades | `OpportunitySyncService` (dedup, hash, change events, run log) |
| Alertas | `Collector/Alerting/AlertEngine.cs`, catálogo em `Domain/Entities/DefaultAlertRules.cs` |
| Serviços em segundo plano | `src/ComprasMonitor.Web/Infrastructure/*BackgroundService.cs`, registrados em `Program.cs` |
| Telas | `src/ComprasMonitor.Web/Pages/<Área>/` (Razor Pages; pastas protegidas por `AuthorizeFolder` em `Program.cs`) |
| Banco | `src/ComprasMonitor.Persistence/ComprasMonitorDbContext.cs` + `Migrations/` |
| App Android (PWA/TWA) e push no celular | `wwwroot/manifest.webmanifest`, `wwwroot/sw.js`, `Web/Infrastructure/WebPush.cs`, `PushEntregaBackgroundService`, `PushEndpoint`; doc em `docs/android.md` |
| Integração Cowork / Google Drive | `Collector/Integracao/Cowork/`, doc em `docs/integracao/cowork.md` |
| Extração de dados de editais e envio ao LicitaCore | `Collector/Extracao/`, `ExtracaoBackgroundService`, doc em `docs/integracao/licitacore.md` |
| BillingCore/AuthCore/SupportCore (protocolo 3IP), destinos da coleta, chamados | `Web/Infrastructure/Integracao3ip/`, `Collector/Integracao3ip/`, `Collector/Extracao/EntregaOrgaos.cs`, doc em `docs/integracao/3ip.md` |

## Regras do projeto

- **Sem capacidade fake.** Não declare capability, método de conector ou canal que não funciona de
  verdade. Investigue o portal (chamada real), documente o que foi confirmado no `<summary>` da
  classe e só então implemente.
- **Não contornar anti-bot.** Nada de evasão de fingerprint, stealth, resolução de captcha ou
  rotação de IP para burlar bloqueio. Portal com Cloudflare challenge/hCaptcha fica fora (ver
  "não cobertos" em `docs/ARQUITETURA_CONECTORES.md`). Proxy (`HostProxy`) só para bloqueio por
  IP do servidor, configurado por host.
- **Multi-tenant.** Toda entidade de empresa tem `CompanyId` e entra no query filter do
  `ComprasMonitorDbContext`. Nunca leia `CompanyId` de parâmetro de requisição — só de
  `ICurrentCompanyAccessor`. Serviços em segundo plano abrem um contexto por empresa
  (`ComprasMonitorDbContextFactory.Create(conn, companyId)`); `IgnoreQueryFilters()` só em
  leitura de varredura com `Guid.Empty`, nunca para gravar dado de empresa. Oportunidades e
  dados de conector são globais.
- **Falha isolada.** Um conector, empresa ou registro com problema não pode derrubar o ciclo dos
  demais: `try/catch` por unidade, registrando o erro (`ConnectorRunLogs`, `SyncRuns`, log).
- **Texto de portal é sujo.** Normalize sempre via `KeywordNormalizer` (trata surrogates soltos e
  não-caracteres Unicode, que fazem `string.Normalize` lançar). Paradigma usa o sentinela
  `\u0013\u0012\u0012\u0013` para vazio (`ParadigmaText.Clean`). Datas: `ParadigmaDateParser`,
  `BrasiliaTime` — grave sempre UTC (`DateTimeOffset` com offset zero; Npgsql rejeita outro offset).
- **Parser novo = fixture real.** Salve a resposta real em `tests/ComprasMonitor.UnitTests/Fixtures/`
  e teste o parser contra ela. Testes não acessam rede (use `StubHttpHandler`).
- **Segredos.** Nada de connection string, senha, token ou chave no código, em `appsettings*.json`
  ou em log. Local: `dotnet user-secrets`; produção: `web.env` no VPS. Senhas de canais são
  gravadas protegidas por Data Protection.
- **Comentários explicam o porquê** (decisão, limitação do portal, incidente que motivou), em
  `<summary>` XML no estilo dos arquivos vizinhos. Não comente o óbvio.

## Git e deploy

- Repositório no GitHub (`origin`), branch principal `master`. Mudanças entram por pull request:
  a CI (`.github/workflows/ci.yml`) roda build e testes em cada PR. Commit só quando pedido;
  mensagem em português, primeira linha curta no imperativo/descritiva.
- Não inclua em commits arquivos não rastreados que não fazem parte da tarefa
  (ex.: `OpportunityRetention.cs`, rascunho pendente).
- **O merge na `master` é o deploy**: o workflow `Deploy VPS` publica em produção a cada merge,
  com `pg_dump`, migrations, troca de container e rollback automático se o `/health/db` falhar.
  Só fazem exceção os merges que mexem apenas em `docs/**`, `*.md` e nos workflows auxiliares.
  Merge só com autorização explícita. Detalhes, deploy manual e limpeza dos pontos de rollback
  em [docs/DEPLOY.md](docs/DEPLOY.md).

## Diagnóstico em produção

```bash
ssh vps 'docker logs --since 2h comprasmonitor-web 2>&1 | grep -iE "fail|exception" | grep -v libgssapi'
ssh vps 'docker exec -i comprasmonitor-postgres psql -U comprasmonitor -d comprasmonitor' < consulta.sql
# no PowerShell, que não tem "<":
Get-Content consulta.sql | ssh vps "docker exec -i comprasmonitor-postgres psql -U comprasmonitor -d comprasmonitor"
```

Tabelas úteis: `ConnectorRunLogs` (execuções por `ConnectorId`), `ConnectorSettings`
(`NextRunAt`, intervalo), `Opportunities` (`RelevanceScore`, `FirstSeenAt`, `LastSeenAt`),
`Alerts`/`AlertDeliveries`, `OpportunityDigestEnvios`, `CompanyNotificationSettings`, `SyncRuns`.
Use arquivo `.sql` via stdin em vez de SQL inline no `ssh` (aspas aninhadas quebram).
