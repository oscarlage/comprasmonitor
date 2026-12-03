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

## Banco

Migration `20261203140000_AcompanhamentoLicitaCore`: `AcompanhamentosLicitaCore`, `NovidadesLicitaCore`, `CnpjsOrgaosInformados`
(escrita à mão, com Designer e snapshot). Nas novas tabelas ainda não há política RLS, só query filter por `CompanyId`.

## Limites conhecidos

- Detecção de encerramento só para Compras.gov (itens com resultado); PNCP e FIEB não detectam (K1).
- Sem fixtures reais novas: os testes usam respostas montadas conforme o contrato.
- Teste K2 contra o LicitaCore real ainda não executado (depende de ambiente com credenciais).
