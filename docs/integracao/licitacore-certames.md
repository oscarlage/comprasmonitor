# Participar cria a Oportunidade no LicitaCore (F2)

Fase F2 da migração de Processos para o LicitaCore. Contrato (endpoints, HMAC, idempotência, códigos de erro) em
`docs/migracao-processos-comprasmonitor/` do repositório do LicitaCore; este documento descreve o lado do Compras Monitor.

## Variável de ligação

| Variável | Padrão | Efeito |
| --- | --- | --- |
| `LICITACORE_PROCESSOS_ATIVO` | `false` | Chave global. Desligada, o Participar cria o `Process` e abre Processos, exatamente como antes, e o serviço de fundo não roda. |
| `ACOMPANHAMENTO_DIAS_APOS_ENCERRAMENTO` | 90 | Teto de acompanhamento depois do encerramento (ou da sessão). |
| `LICITACORE_ESPERA_EXTRACAO_MINUTOS` | 30 | Quanto o "Requer CNPJ" espera a extração do edital antes de depender só do usuário. |
| `LICITACORE_TIMEOUT_PARTICIPAR_SEGUNDOS` | 8 | Tempo da tentativa síncrona no clique; o resto fica para o serviço de fundo. |
| `LICITACORE_JANELA_RETENTATIVA_DIAS` | 7 | Depois disso a falha transitória vira definitiva e visível. |

As credenciais (URL, token, segredo HMAC) são as mesmas da entrega de órgãos (`LICITACORE_*` da extração).

## Fluxo

1. Participar (Oportunidades, Conectores, PNCP). Só com a variável ligada, usuário ativo, empresa não demo, fora de convite trial e com
   LicitaCore vinculado no espelho do BillingCore. Empresa sem LicitaCore recebe aviso e não participa.
2. Registra a decisão (Participar), cria o processo interno e um `AcompanhamentoLicitaCore` (único por processo: clique duplo e
   Participar, Desfazer, Participar caem no mesmo registro).
3. CNPJ do órgão, nesta ordem: número de controle do PNCP, CNPJ informado pela empresa (`CnpjsOrgaosInformados`, por empresa e órgão),
   extração do edital, órgão coletado. Sem CNPJ válido nada é enviado: situação "Requer CNPJ", extração pedida e campo "CNPJ do órgão" na
   tela. Informar o CNPJ libera todos os acompanhamentos do mesmo órgão da empresa.
4. Envio: POST assinado (Bearer + HMAC + `Idempotency-Key`) com empresa, processo, responsável (e-mail e identidade AuthCore de quem
   clicou; o LicitaCore resolve o responsável) e dados do certame. Tentativa síncrona com timeout curto; falha transitória usa backoff
   `min(2^(n-1), 60)` min até a janela. 409 `CNPJ_CONFLICT` vai para Revisão; 410 encerra o acompanhamento; outros 4xx são falha visível.
5. Serviço de fundo (`AcompanhamentoLicitaCoreBackgroundService`, a cada 5 min): libera os que aguardavam extração, reenvia pendentes,
   detecta novidades (informativos, documentos, alertas, mudança de datas, convocação, análise técnica, encerramento, estado diário) e as
   entrega em `/certames/novidades` com identidade estável (`evento_id` + revisão por hash).
6. Encerramento do certame é só uma novidade: o acompanhamento continua até 410 do LicitaCore ou até o teto de 90 dias.
7. Desfazer: bloqueado depois que a Oportunidade foi criada. Antes disso cancela o envio, para o acompanhamento e, se já houve tentativa,
   avisa o LicitaCore (`participacao_desfeita`).

Telas: `/Oportunidades/Envios` (situações, informar CNPJ, tentar de novo) e coluna de situação em Decididas.

## Diagnóstico (teste K2)

`/Oportunidades/Diagnostico` (administrador, fora de demo/trial). Faz um POST assinado real com `simulacao=true` e um certame fictício e
mostra responsável resolvido, possíveis duplicatas e erros. Não grava nada aqui nem no LicitaCore e funciona com a variável desligada:
é o teste a rodar antes de ligar em produção.

## Migração dos processos em andamento (F3)

`/Oportunidades/Migracao` (administrador, fora de demo/trial; LicitaCore vinculado e credenciais configuradas). Regras em
`Collector/IntegracaoLicitaCore/MigracaoProcessos.cs`; a tela só apresenta.

- **Elegíveis:** processos da empresa do contexto com `MonitoringEnabled` e `MonitoringStatus != Encerrado`, de qualquer origem.
  Encerrados (ou com monitoramento desligado) não são listados nem enviados. Empresa de demonstração não simula nem executa.
- **Simulação** (botão "Simular migração"): para cada elegível resolve o CNPJ do órgão na mesma ordem do Participar (PNCP, informado,
  extração, órgão coletado) e o responsável (primeiro `ProcessAssignment` com papel Vendedor, por `CreatedAt`, com origem
  `vendedor_processo`; sem vendedor, `nenhum` e o LicitaCore cai no gerente comercial). Com CNPJ, faz o POST de criação com
  `simulacao=true` e o mesmo payload da execução (`origem.motivo=migracao`) e mostra o responsável que o LicitaCore resolveria, se a
  conta seria criada, se já existe oportunidade para o processo e as possíveis duplicatas (mesmo CNPJ + edital). Sem CNPJ a linha sai
  "Requer CNPJ" e o LicitaCore não é chamado. Processo que já tem acompanhamento (Participar ou migração anterior) sai "Já acompanhado",
  sem chamada; se esse acompanhamento estiver encerrado, a linha mostra o motivo (participação desfeita, prazo, oportunidade
  encerrada ou excluída no LicitaCore). Não grava nada aqui (só leitura sem rastreamento) nem no LicitaCore, e funciona com `LICITACORE_PROCESSOS_ATIVO`
  desligada. Uma chamada por processo, com o timeout do Participar, até 45 s no total (abaixo do `proxy_read_timeout` padrão de 60 s do
  nginx); o que passar aparece como "Não simulado" e a tela avisa que o tempo acabou.
- **Execução** (só com `LICITACORE_PROCESSOS_ATIVO` ligada, caixa de confirmação marcada e `confirm()` do navegador): cria o
  `AcompanhamentoLicitaCore` com `Origem=Migracao` para cada elegível sem acompanhamento e não marcado em "Ignorar" (`Pendente` com
  CNPJ, `Requer CNPJ` sem; sem CNPJ e com oportunidade de conector, pede a extração do edital como o Participar). Os pendentes são
  enviados na hora pelo mesmo `EnvioCertames` do Participar (mesma chave de idempotência), até 30 s; o resto fica com o serviço de
  fundo. Rodar de novo não duplica: o acompanhamento é único por processo e o LicitaCore devolve o vínculo existente.
  A execução recebe os processos exibidos na simulação conferida e migra só a interseção com os elegíveis daquele momento (quem
  entrou depois aparece no resumo como "novos desde a simulação" e espera nova simulação). Cada processo tem o próprio try/catch:
  erro ao gravar só conta como "já acompanhado" se o acompanhamento do processo existir depois da falha (corrida com outra
  execução ou um Participar); qualquer outro erro vira "falha ao gravar" daquele processo, com log só de ids, e os demais seguem.
  Falha no pedido de extração não desfaz o acompanhamento já gravado.
- **Requer CNPJ:** não é enviado até o CNPJ ser informado em `/Oportunidades/Envios` (o mesmo campo do Participar), que libera todos
  os acompanhamentos do mesmo órgão.
- **Histórico:** esclarecimentos, avisos, documentos e alertas já existentes saem na primeira detecção depois de a criação ser
  entregue, todos com `importada=true` (regra do `DetectorNovidades` para `Origem=Migracao`); as datas atuais vão no payload de
  criação.

Sem migration EF nova. A F4 (retirada das telas antigas) não faz parte desta fase.

## Banco

Migration `20261203140000_AcompanhamentoLicitaCore`: `AcompanhamentosLicitaCore`, `NovidadesLicitaCore`, `CnpjsOrgaosInformados`
(escrita à mão, com Designer e snapshot). Nas novas tabelas ainda não há política RLS, só query filter por `CompanyId`.

## Limites conhecidos

- Detecção de encerramento só para Compras.gov (itens com resultado); PNCP e FIEB não detectam (K1).
- Sem fixtures reais novas: os testes usam respostas montadas conforme o contrato.
- Teste K2 contra o LicitaCore real ainda não executado (depende de ambiente com credenciais).

## Desvios aceitos em relação à spec

- **F3 por tela, não por comando.** A spec previa o comando `migrar-processos` (stdout + CSV em `/tmp`). Por decisão do Oscar a
  simulação e a execução são uma tela de administrador por empresa (`/Oportunidades/Migracao`), com confirmação explícita. O
  `--cnpj` do comando virou o campo "Informar CNPJ" já existente em Envios, e o `--ignorar` virou a coluna "Ignorar" da simulação.
  Não há CSV: a tabela da simulação é o relatório.
- **F3 envia na hora (com teto).** A spec deixava todo o envio para o serviço de fundo; a execução tenta os pendentes por até 30 s,
  pelo mesmo `EnvioCertames`, para o resumo já mostrar quantos foram criados.

- **Pendentes por acompanhamento Cancelado (S13).** Na fila "Oportunidades potenciais" uma oportunidade com `ProcessSource` normalmente
  sai da fila. Com a integração ligada, se o acompanhamento dela está `Cancelado` (participação desfeita antes de chegar ao LicitaCore),
  ela volta à fila, mesmo com o processo interno ainda existindo. Sem acompanhamento nada muda (`OportunidadesFortes.Pendentes`).
- **Participar individual redireciona para Envios.** Com a variável ligada, o Participar (e o Adicionar de Conectores/PNCP) leva a
  `/Oportunidades/Envios`, onde estão a situação do envio, o CNPJ pendente e o link do LicitaCore, em vez de abrir o processo.
- **Mudança de data é um evento por campo, com revisão.** `data:{campo}` ganha uma revisão a cada mudança de valor (A, B, A gera três
  revisões); o `anterior` vai no payload.
- **Horário do informativo.** `Informativo.DataHoraInclusao` é horário de parede de Brasília gravado como UTC (convenção do
  `ConnectorProcessSyncService`); o detector converte para UTC real antes de enviar `ocorrida_em`.
- **URLs** saem em forma absoluta escapada (`Uri.AbsoluteUri`), com o limite conferido depois do escape; fora do conjunto aceito pelo
  `Str::isUrl` do Laravel vira nulo.
- **Constraint curta.** A FK de `NovidadesLicitaCore` se chama `FK_NovidadesLC_AcompanhamentosLC` (o nome padrão do EF passava de 63
  caracteres do Postgres).
- **Teste da chave desligada no PNCP.** O Adicionar da busca no PNCP não tem teste com a chave desligada (depende do cliente real do
  PNCP); o trecho antigo ficou intacto, só ganhou o desvio quando a variável está ligada.
