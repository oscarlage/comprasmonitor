# Incidente: 422 ao trocar administrador da assinatura

## Evidência de produção — 07/11/2026

URL informada: `https://billingcore.3ipcloud.com.br/admin/subscriptions/8/access-owner`, rota POST `admin.subscriptions.access-owner.store`. Nenhuma operação foi criada na tabela de trocas. Leitura remota confirmou que o tenant global da assinatura possui LicitaCore, ComprasMonitor e ARPmailer provisionados e vinculados ao AuthCore.

Causa: o guard de produtos suportados cobria LicitaCore/ARP, mas não ComprasMonitor. O serviço usava `abort(422)`, que mostra página genérica no formulário web, em vez de erros de validação. Não era falha no e-mail da empresa nem motivo para editar diretamente o AuthCore.

## Correção publicada

- Regras de negócio corrigíveis usam `ValidationException`: formulário volta ao detalhe com mensagem e inputs; API mantém 422 com errors.email. Não capturar exceção externa como sucesso.
- Receptor ComprasMonitor recebe `tenant.admin_changed` com HMAC existente, validação de vínculo, operação/versionamento, contexto por empresa, transação/lock e recibo idempotente. Preserva estado comercial e administrador anterior. Migration aditiva para recibo do responsável.
- BillingCore só deve liberar `comprasmonitor` após publicar e verificar esse receptor.
- Testes incluem produto como addon sem assinatura independente, falha web/JSON sem persistência, replay/conflito, isolamento, usuário inativo/demo e suspensão preservada.

Não executar solicitação em nome da LMR, criar conta real ou enviar convite para reproduzir. Usar dados descartáveis para o fluxo positivo. Confirmar novamente a versão publicada antes de orientar nova tentativa.

## Divergência adicional encontrada

AuthCore possuía apenas o vínculo do LicitaCore para o tenant. ARP e ComprasMonitor já guardavam localmente o mesmo tenant AuthCore. O BillingCore agora envia provas dos produtos efetivamente provisionados; o AuthCore reconcilia apenas vínculos ausentes, sob autenticação interna exclusiva do BillingCore e na mesma transação da troca. Exige tenant correspondente e sistema ativo; preserva suspensão e vínculos existentes. Não usar o provisionamento inicial para isso: ele pode reativar tenant e enviar e-mail antes da hora.

## Evidências e publicação — 07/11/2026

- BillingCore: CI `42376720505`, 46 testes / 235 assertions, build/Blade/lint/rotas aprovados. PR #3 integrado em `8d9be6e1d6c9d9fe3a6d380e8794503bf9dffad8`.
- AuthCore: CI `42376718490`, 173 testes / 907 assertions; check MASTER aprovado. PR #9 integrado em `fb545ed06b277077fae3efe9c27748601f4c058a`.
- ComprasMonitor: commit funcional `ff8e6666c810331cd20967e0e505903522de6c0c`, integrado por fast-forward à master local (repositório sem remote). Build sem erros/avisos; suíte local e Linux: 404 aprovados, 1 teste externo de Drive ignorado. O teste de HTTP real do receptor passou, incluindo persistência.
- PostgreSQL 17 descartável: migrations em instalação limpa, upgrade com registro suspenso e reaplicação idempotente aprovados. Produção: migration `20261107131812_AddResponsavelIntegrado` aplicada antes da nova imagem, linhas comerciais preservadas.
- Ordem: AuthCore, ComprasMonitor, BillingCore. Nova imagem `comprasmonitor-web:responsavel-ff8e666`, release `/opt/comprasmonitor-releases/responsavel-ff8e666-20261107`; `/health/db` público retorna 200, serviço ativo com zero reinícios. Chaves de Data Protection e `web.env` preservados.
- Chamada HTTP assinada real BillingCore → ComprasMonitor para tenant aleatório inexistente retornou 404 `conta_desconhecida`, confirmando o handler novo sem criar conta, evento ou convite.
- BillingCore em produção: lista de produtos não suportados da assinatura 8 vazia, tabela com zero operações e comando com saída 0. GET do detalhe sem sessão retorna 302; POST sem CSRF retorna 419 esperado. Esses probes não validam o formulário autenticado em produção.
- Nenhuma troca real da LMR foi executada durante diagnóstico/deploy. Falta o usuário repetir a solicitação autenticada; não afirmar sincronização positiva dos servidores para uma conta real antes dessa confirmação.

## Arquivos e retorno

Billing: `SubscriptionAccessOwnerService.php`, `config/access-owner.php` e regressões do formulário/addon. Auth: `TenantAdministratorService.php`, controller interno e regressão de reconciliação. ComprasMonitor: receptor parcial `TrocaResponsavel.cs`, factory de contexto do endpoint, entidade/recibo, migration/snapshot e testes de serviço/HTTP.

Backups PHP privados: `/home/u372483232/access-owner-fix-20261107/{authcore,billingcore}/before.tar.gz`. Sem alteração de rotas extras, `.env`, vendor ou storage. Limpeza de cache e Blade no Billing concluídas; route cache permanece desabilitado.

ComprasMonitor: backup PostgreSQL consistente e `previous-container.json` privados na release nova; container anterior `comprasmonitor-web-before-responsavel-ff8e666-20261107` preservado. Retorno de código restaura esse container e o link da release anterior, sem restaurar banco automaticamente: as três colunas são aditivas e compatíveis com o código anterior. Procedimento em `D:/Projetos/ComprasMonitor/docs/DEPLOY.md`.

Retenção do ComprasMonitor concluída após health 200: removidos apenas container, imagem e release antigos `datas-20261102-115746`, por nomes exatos e caminhos conferidos. Mantidos release/imagem atuais e um único ponto anterior `idlicitacao-20261102-170620`. Configuração e backup corrente permanecem privados na release nova; o container de rollback já contém o ambiente necessário para reiniciar. Nenhum projeto vizinho ou arquivo de trabalho local alheio à tarefa foi removido.

Para repetir: abrir `https://billingcore.3ipcloud.com.br/admin/subscriptions/8`, recarregar a página e usar “Responsável pelo acesso da empresa”. Não abrir a URL POST `/access-owner` diretamente no navegador.
