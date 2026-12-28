# Detalhes de propostas e mensagens

Publicado em 15/09/2026 como `comprasmonitor-web:detalhes-20260915-133105`.
Código em `/opt/comprasmonitor-releases/detalhes-20260915-133105`, destino atual de `/opt/comprasmonitor-src`.

## Uso

Na página de detalhes do processo, a lista de itens mostra os grupos antes dos filhos, com links para as propostas de cada item. O primeiro grupo/item é selecionado por padrão.

Propostas: fornecedor, documento, UF, classificação, situação, valores unitários/totais iniciais, após lances e negociados (quando capturados; valem como valor final, sem mudar a posição), quantidade, marca, modelo, motivo de desclassificação e instante de coleta. Valor ausente é exibido como não informado; orçamento sigiloso é identificado explicitamente. A seleção do grupo não mistura suas propostas com as dos itens internos.

Mensagens: ordem decrescente por instante, texto completo com escape HTML, remetente, destinatário, item e destaque para convocação. Horários UTC convertidos para America/Sao_Paulo, independentemente do fuso do VPS.

Propostas e mensagens têm paginação independente de 25 registros. A navegação preserva o item selecionado e a posição da outra lista. Propostas usam ordenação estável por classificação, fornecedor e ID; mensagens por instante e ID.

## Validação e impacto

- Nenhuma migration ou alteração de dados de negócio.
- Consultas com filtro de empresa e processo; item de outro processo retorna 404. Propostas carregadas apenas do item selecionado, com paginação SQL e sem query por proposta. Itens/participantes usam consulta separada para evitar multiplicação de linhas pelos joins.
- Build Razor e 36 testes passaram no VPS, sem Docker local.
- Verificação adicional do PageModel contra PostgreSQL real, em transação READ ONLY: 16 propostas de grupo, uma de cada item e 11 mensagens no instante da verificação. Testados escopo por item, conversão de fuso e negativa de acesso por outra empresa.
- A validação do PageModel não usou cookies ou sessões artificiais. Não substitui a inspeção visual no navegador autenticado.
- Publicação com backup validado e preservação do container anterior `comprasmonitor-web-before-detalhes-20260915-133105`.
- Health público HTTP 200, banco OK.

Os números refletem apenas o que já foi capturado pela extensão; não indicam que todas as páginas de propostas e chat do portal tenham sido coletadas.

"Atualizar dados", no topo do detalhe, consulta na hora as fontes públicas do processo (API oficial do Compras.gov, PNCP e portal de origem — em qualquer portal de conector, refazendo a coleta dele) e recarrega a página mantendo item e filtros. Propostas e mensagens do Compras.gov só chegam pela extensão; o botão mostra a última captura e o que ela já enviou, sem buscar no portal.
