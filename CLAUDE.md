# CLAUDE.md

As instruções do projeto estão em **[AGENTS.md](AGENTS.md)** — leia e siga. Este arquivo só
acrescenta o que é específico do Claude Code.

@AGENTS.md

## Específico do Claude Code

- **Git no Windows**: o clone de trabalho fica em `C:\Users\OscarLage\comprasmonitor`, com o
  remote `origin` no GitHub (a pasta antiga `D:/Projetos/ComprasMonitor` não existe mais). Se o
  git recusar a pasta por ser de outro usuário, use `-c safe.directory=<pasta>`; se faltar
  identidade, `-c user.name=oscarlage -c user.email=oscar.lage@gmail.com` — sem alterar a config
  global.
- **Shell**: prefira o Git Bash para `ssh vps`, `git archive | ssh` e pipelines. O PowerShell 5.1
  não tem `&&` nem o redirecionamento `<`: lá, separe os comandos e envie arquivos com
  `Get-Content consulta.sql | ssh vps "..."`. Variáveis definidas no Git Bash (`$T`, `$R`) não
  existem no PowerShell.
- **Arquivos temporários** (respostas de portal baixadas, scripts de investigação, consultas SQL)
  vão no diretório de rascunho da sessão, nunca no repositório.
- **Produção**: o merge na `master` dispara o deploy automático (ver docs/DEPLOY.md) — não faça
  merge sem o usuário pedir. Comandos que alteram o VPS (troca de container, migration, limpeza)
  só depois de o usuário autorizar. Consultas de leitura (logs, `select`) podem ser feitas para
  diagnosticar.
- Ao terminar uma mudança, rode `dotnet build` e `dotnet test tests/ComprasMonitor.UnitTests` e
  informe o resultado real.
