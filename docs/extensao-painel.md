# Extensão: painel, "Próximo pendente" e lacunas do chat (v1.8.0)

Objetivo: reduzir os cliques para capturar um certame **sem** automatizar o portal. A extensão
continua só observando o que a SPA recebe (COMPRASGOV_API_MAPEADA.md, adendos 3 e 4): não faz
requisição ao portal, e cada navegação é resposta a um clique real, um item por clique.

## O que há

- **Painel na página do certame** (`painel.js`): "Capturado: propostas do item 11. Pode seguir."
  aparece quando a captura já está gravada no storage da extensão — sair da página não a perde.
  Depois mostra se o ComprasMonitor recebeu ou recusou o lote.
  **Posição** (v1.7.0): abre no canto superior direito (no inferior cobria a paginação do chat
  do portal). Arraste pelo título para mover; a posição e o estado recolhido ficam salvos no
  navegador e valem para todas as páginas do portal. Duplo clique no título volta ao canto. O
  painel não pode ficar na barra do navegador: ali a extensão só tem o ícone com o popup, que
  fecha ao clicar fora.
  **Ocultar por certame** (v1.8.0): o painel abre em qualquer página do portal com `?compra=`,
  na consulta pública e na área autenticada do fornecedor. Na fase de lances ele atrapalha, então
  o **×** no título oculta o painel naquele certame. Para reexibir, use o ícone da extensão: a
  caixa **"Mostrar o painel na página"** aparece em cada certame da lista e, no topo, no certame
  da aba aberta (inclusive fora da lista). Desmarcar tira o painel da página na hora. É uma
  preferência do navegador (`painelOculto` no `chrome.storage.local`), e a captura passiva
  continua igual com o painel oculto.
- **Próximo pendente** (painel e popup): envia o que está na fila, consulta a cobertura e leva a
  aba ao próximo item. Percorre só os itens sem propostas: a página do item não
  carrega o detalhamento, que aparece à parte no popup, como opcional.
- **Certame por grupo** (v1.7.1): a página do grupo (número negativo, ex.: `/item/-1`) entra no
  percurso, porque as propostas do grupo só vêm dela; em "Meus itens", o grupo de um item indicado
  entra no lugar dele. A lista de itens do portal traz só a linha do grupo, com a quantidade de itens
  (confirmado em 22/12/2026); os itens vêm ao abrir a proposta de um fornecedor na página do grupo,
  e o painel mostra quantos faltam. Sem nada a abrir e com a lista incompleta, o botão leva à lista de itens do certame.
- **Meus itens**: o usuário indica no painel os itens de que participou ("1-10, 15, 22"), gravados
  em `Process.MeusItens`. Item já capturado com proposta do CNPJ da empresa entra sozinho; a lista
  do portal não diz quem participou, por isso a indicação manual. Com itens definidos, o "Próximo
  pendente" percorre só esses e, com todos capturados, reabre o de captura mais antiga (mais de
  30 min) para atualizá-lo. "Percorrer todos os itens" volta ao modo geral (preferência do
  navegador, por certame). Grupos ("G1") não são aceitos na indicação.
  **É a mesma lista dos favoritos** (estrela) da página do processo, compartilhada pela empresa:
  marcar em um lugar vale no outro. Lá, a estrela de um grupo grava todos os itens dele, e o filtro
  "Só favoritos" vale para itens, mensagens, participantes, resultado oficial e relatório (tela e
  Excel). Um item favorito de um grupo traz o grupo inteiro. Regras em `ItensFavoritos`.
- **Falta no chat**: trechos sem captura, por data e hora, com a página aproximada.
- **Lista de itens incompleta**: compara a *quantidade* de itens conhecidos com a da API oficial.
  Os itens não são casados um a um (ver `ItemOficial`); abra a lista de itens no portal.
- **Reenvio** (v1.5.1): o lote só sai da fila depois que o servidor confirma. Falha de rede ou
  servidor fora do ar: nova tentativa em 1 min. Lote recusado (ex.: certame não cadastrado): em
  1 h, ou quando houver captura nova. Limite conhecido: um lote que o servidor sempre recusa
  segura as capturas seguintes do mesmo certame. Desde 23/12/2026, o servidor isola cada
  captura do lote com um savepoint: a que lança erro é desfeita sozinha, volta como
  `ErroAoProcessar` (com o erro no log) e as demais são gravadas — antes, um informativo repetido
  na resposta do portal devolvia HTTP 500 e travava o lote inteiro.
- **Configuração e diagnóstico**: capturas pendentes por certame, "Enviar pendências agora" e
  "Testar conexão". O token `captcha` é retirado da URL antes de gravar no computador.

A v1.5.1 incorpora a 1.4.1, que existia só numa cópia local (`comprasmonitor-extensao`), fora do Git.

## Como as lacunas do chat são calculadas

`CoberturaChat` usa os corpos já gravados em `ApiRequests` (sem migration). Número de página não
serve: a página 0 é a mais recente, e cada mensagem nova empurra as demais. As páginas são unidas
em blocos por mensagem em comum ou por paginação seguida (N, depois N+1, em até 10 min); o que
sobra entre os blocos é lacuna. O início do chat só é confirmado por página vazia ou com menos de
10 mensagens.

Limites: percorra o chat da mensagem mais recente para a mais antiga (no sentido inverso pode
aparecer lacuna que não existe); chat filtrado por participante não é distinguido do geral; e
mensagens publicadas depois da última captura só aparecem ao abrir o chat de novo.

## Instalar e testar

Publique o servidor antes: a extensão nova depende dos campos novos de
`GET /api/ingest/comprasgov/cobertura/{id}`. Depois, em `chrome://extensions`, recarregue a
extensão e atualize as abas do portal.

```bash
node --test tests/browser-extension/*.test.js
```
