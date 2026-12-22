# Deploy em produção

Produção: **https://monitor.3ipcloud.com.br**, VPS `2.25.142.79` (alias SSH `vps`).

## Deploy automático (padrão)

O workflow **Deploy VPS** (`.github/workflows/deploy-vps.yml`) publica em produção **a cada
merge na `master`** — o merge do PR é a autorização do deploy. Ele faz o mesmo que o
procedimento manual abaixo:

1. build e testes;
2. release nova `gh-<commit>-<AAAAMMDD-HHMMSS>` e imagem;
3. `pg_dump`, `docker inspect` e cópia do `web.env` da release atual;
4. migrations (script idempotente: só aplica o que falta);
5. troca do container e `/health/db` por até 90 s — se não responder 200, volta o container
   anterior sozinho (o banco não: se houve migration, `pg_restore` manual do dump da release);
6. link `/opt/comprasmonitor-src` para a release nova.

Não geram deploy os merges que só mexem em `docs/**`, `*.md` e nos workflows auxiliares. Para
rodar sem merge: Actions → "Deploy VPS" → Run workflow (migrations só com a opção marcada).

Depois de um merge, **não repita o deploy à mão**: confira a execução em Actions e, no VPS,
`readlink /opt/comprasmonitor-src` deve apontar para a release `gh-<commit do merge>`.

Se a máquina do GitHub não alcançar a porta SSH do VPS, o deploy recomeça sozinho em outra, até 3
no total (`deploy-vps-tentativa.yml`). Isso ocorreu em 21 e 22/12/2026 em todas as execuções que
caíram na AWS, e em nenhuma na Azure; a causa não foi confirmada. O resumo da execução mostra o IP
da máquina e quais portas responderam. A produção só é tocada depois que o SSH responde, e as
demais falhas não são repetidas. Ao reexecutar um deploy à mão, confira antes que ele é o mais
recente: reexecutar um antigo publica o código antigo.

O workflow **não** faz a limpeza de "Manter só um ponto de rollback" (abaixo): ela continua
manual, depois de validar o deploy.

O procedimento manual a seguir fica para quando o workflow não puder ser usado. Rode-o no
**Git Bash** (o PowerShell 5.1 não tem `&&`, `$(...)` nem `<`), e no mesmo terminal do início ao
fim — `T`, `R` e `P` são variáveis daquele terminal.

## Componentes no VPS

| Peça | Detalhe |
| --- | --- |
| `comprasmonitor-web` | container da aplicação, imagem `comprasmonitor-web:<tag>`, porta `127.0.0.1:5200 → 8080` |
| `comprasmonitor-postgres` | Postgres 17; usuário e banco `comprasmonitor` |
| `comprasmonitor-net` | rede Docker; a Web usa `Host=comprasmonitor-postgres` na connection string |
| `comprasmonitor_web_keys` | volume das chaves de Data Protection — sem ele todo deploy desloga os usuários e invalida as senhas SMTP protegidas |
| `nginx` | proxy reverso + TLS (Let's Encrypt), `/etc/nginx/sites-available/monitor` |
| `/opt/comprasmonitor-releases/<nome>-<AAAAMMDD-HHMMSS>` | uma pasta por release (código + backups daquele deploy) |
| `/opt/comprasmonitor-src` | link simbólico para a release em produção |
| `web.env` | variáveis de ambiente do container (connection string, Cowork, proxy). `chmod 600`, copiado de release em release — **nunca imprimir nem commitar** |

## Procedimento manual (release + troca de container)

Nunca apagar `/opt/comprasmonitor-src` nem reconstruir por cima da release atual: cada deploy
cria uma pasta nova, e a anterior é o ponto de rollback.

```bash
T=<nome>-$(date +%Y%m%d-%H%M%S); R=/opt/comprasmonitor-releases/$T
P=$(ssh vps readlink /opt/comprasmonitor-src)          # release atual

# 1. Código versionado (só o que está commitado) e imagem
ssh vps "mkdir -p $R"
git archive HEAD | ssh vps "tar -x -C $R && cd $R && docker build -t comprasmonitor-web:$T ."

# 2. Backup do banco e do estado atual
ssh vps "docker exec comprasmonitor-postgres pg_dump -U comprasmonitor -d comprasmonitor -Fc > $R/database-before-$T.dump
         docker inspect comprasmonitor-web > $R/previous-container.json
         cp $P/web.env $R/web.env && chmod 600 $R/web.env"

# 3. Migrations, se houver (ver abaixo) — depois do backup, antes da troca

# 4. Troca do container
ssh vps "docker rename comprasmonitor-web comprasmonitor-web-before-$T && docker stop comprasmonitor-web-before-$T
         docker run -d --name comprasmonitor-web --network comprasmonitor-net --restart unless-stopped \
           -p 127.0.0.1:5200:8080 -v comprasmonitor_web_keys:/root/.aspnet/DataProtection-Keys \
           --env-file $R/web.env comprasmonitor-web:$T"

# 5. Validação e link
ssh vps "curl -s -o /dev/null -w '%{http_code}' http://127.0.0.1:5200/health/db"   # espera 200
ssh vps "ln -sfn $R /opt/comprasmonitor-src"
```

O erro `libgssapi_krb5.so.2` no log do container é ruído conhecido do Npgsql, não falha de deploy.

### Migrations

Gerar o script idempotente localmente e aplicar depois do `pg_dump`:

```bash
dotnet ef migrations script <última-aplicada> <nova> --idempotent \
  --project src/ComprasMonitor.Persistence --startup-project src/ComprasMonitor.Persistence -o migration.sql
scp migration.sql vps:$R/
ssh vps "docker exec -i comprasmonitor-postgres psql -U comprasmonitor -d comprasmonitor -v ON_ERROR_STOP=1 < $R/migration.sql"
```

Migrations já aplicadas: `select * from "__EFMigrationsHistory"`.

## Rollback

```bash
ssh vps "docker rm -f comprasmonitor-web
         docker rename comprasmonitor-web-before-$T comprasmonitor-web && docker start comprasmonitor-web
         ln -sfn $P /opt/comprasmonitor-src"
# Se a release aplicou migration: pg_restore do database-before-$T.dump.
```

## Manter só um ponto de rollback

Depois que o deploy validar, remover **por nome exato** (sem curingas, e nunca nada de outros
projetos do VPS):

- containers `comprasmonitor-web-before-*` mais antigos que o do deploy atual;
- imagens `comprasmonitor-web:<tag>` que não sejam a atual nem a do rollback;
- pastas de release mais antigas que a anterior;
- na pasta da release anterior: `*.dump`, `previous-container.json`, `containers-before.txt`,
  `migration.sql` e `web.env`.

Fica: container atual + container `before` parado (e sua imagem), pasta da release anterior (só
código) e o dump feito antes do deploy atual (na pasta da release atual).
