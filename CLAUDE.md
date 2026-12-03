# CLAUDE.md

As instruções do projeto estão em **[AGENTS.md](AGENTS.md)** — leia e siga. Este arquivo só
acrescenta o que é específico do Claude Code.

@AGENTS.md

## Específico do Claude Code

- **Git neste Windows**: o repositório pertence a outro usuário do sistema, então todo comando git
  precisa de `-c safe.directory=D:/Projetos/ComprasMonitor`; commits precisam de
  `-c user.name=oscarlage -c user.email=oscar.lage@gmail.com` (não há identidade global, e a
  config global não deve ser alterada).
- **Shell**: prefira o Git Bash para `ssh vps`, `git archive | ssh` e pipelines; o PowerShell 5.1
  não tem `&&`.
- **Arquivos temporários** (respostas de portal baixadas, scripts de investigação, consultas SQL)
  vão no diretório de rascunho da sessão, nunca no repositório.
- **Produção**: comandos que alteram o VPS (troca de container, migration, limpeza) só depois de o
  usuário autorizar aquele deploy. Consultas de leitura (logs, `select`) podem ser feitas para
  diagnosticar.
- Ao terminar uma mudança, rode `dotnet build` e `dotnet test tests/ComprasMonitor.UnitTests` e
  informe o resultado real.
