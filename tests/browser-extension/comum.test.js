// Rodar: node --test tests/browser-extension/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const C = require("../../browser-extension/comum.js");

const item = (numero, faltaPropostas = true) => ({ numero, faltaPropostas, faltaDetalhamento: true, identificador: String(numero) });
const cobertura = (itensPendentes, meusItens = []) => ({ itensPendentes, meusItens, itensConhecidos: 47 });
const meu = (numero, propostasCapturadasEm = null) => ({ numero, propostasCapturadasEm });

test("sem itens indicados, percorre todos os sem propostas, em ordem e dando a volta", () => {
  const c = cobertura([item(10), item(2), item(5)]);
  assert.equal(C.proximoPendente(c, null, false).numero, 2);
  assert.equal(C.proximoPendente(c, 5, false).numero, 10);
  assert.equal(C.proximoPendente(c, 10, false).numero, 2);
});

test("página do grupo (número negativo) entra no percurso antes dos itens", () => {
  const c = cobertura([item(1), item(-1), item(-2)]);
  assert.equal(C.proximoPendente(c, null, false).numero, -2);
  assert.equal(C.proximoPendente(c, -2, false).numero, -1);
  assert.equal(C.proximoPendente(c, -1, false).numero, 1);
});

test("ignora quem só não tem detalhamento e nunca repete o atual", () => {
  const c = cobertura([item(1, false), item(9)]);
  assert.equal(C.proximoPendente(c, null, false).numero, 9);
  assert.equal(C.proximoPendente(c, 9, false), null);
  assert.equal(C.proximoPendente(cobertura([]), null, false), null);
});

test("com meus itens, percorre só eles, inclusive os ainda desconhecidos; 'todos' desliga", () => {
  const c = cobertura([item(1), item(3), item(5)], [meu(3), meu(4, "2026-12-22T10:00:00Z"), meu(60)]);
  assert.equal(C.proximoPendente(c, null, false).numero, 3);
  assert.equal(C.proximoPendente(c, 3, false).numero, 60);
  assert.equal(C.proximoPendente(c, null, true).numero, 1);
  assert.equal(C.resumoItens(c, false), "Meus itens: 3, 2 sem propostas");
  assert.equal(C.resumoItens(c, true), "Itens sem propostas: 3");
});

test("meus itens já capturados: reabre o mais antigo até todos ficarem recentes", () => {
  const agora = Date.parse("2026-12-22T15:00:00Z");
  const c = cobertura([item(1)], [meu(3, "2026-12-22T11:00:00Z"), meu(4, "2026-12-22T10:00:00Z"), meu(5, "2026-12-22T14:50:00Z")]);
  assert.equal(C.proximoPendente(c, null, false, agora).numero, 4);
  assert.equal(C.proximoPendente(c, 4, false, agora).numero, 3);
  assert.equal(C.proximoPendente(cobertura([item(1)], [meu(5, "2026-12-22T14:50:00Z")]), null, false, agora), null);
  assert.match(C.resumoItens(c, false), /^Meus itens: 3, todos capturados \(o mais antigo em 22\/12\/2026, 07:00\)$/);
});

test("lerPagina reconhece certame e item, só no portal", () => {
  assert.deepEqual(C.lerPagina(C.portalItemUrl("15812205004492026", 11)), { comprasGovId: "15812205004492026", item: 11 });
  assert.deepEqual(C.lerPagina(C.portalItemUrl("15812205004492026", -1)), { comprasGovId: "15812205004492026", item: -1 });
  assert.deepEqual(C.lerPagina(C.portalUrl("15812205004492026")), { comprasGovId: "15812205004492026", item: null });
  assert.equal(C.lerPagina("https://example.com/?compra=15812205004492026"), null);
  assert.equal(C.lerPagina(""), null);
});

test("descreverCaptura", () => {
  const f = "/comprasnet-fase-externa/api/public/v1/compras/15812205004492026";
  assert.equal(C.descreverCaptura(`${f}/itens/11/propostas?captcha=x`), "propostas do item 11");
  assert.equal(C.descreverCaptura(`${f}/itens/11/detalhamento`), "detalhamento do item 11");
  assert.equal(C.descreverCaptura(`${f}/em-selecao-fornecedores/participacoes/1/itens/-1/itens-grupo/propostas?pagina=0`), "propostas do fornecedor no grupo -1");
  assert.equal(C.descreverCaptura(`${f}/itens?tamanhoPagina=10&pagina=1`), "lista de itens (uma página)");
  assert.equal(C.descreverCaptura(f), "dados do certame");
  assert.equal(C.descreverCaptura("/comprasnet-mensagem/api/v2/chat/15812205004492026?size=10&page=6"), "chat, página 7");
  assert.equal(C.descreverCaptura("/comprasnet-mensagem/api/v2/chat/15812205004492026/itens/11"), "chat do item 11");
  assert.equal(C.descreverCaptura(`${f}/outra-coisa`), null);
});

test("textoLacuna usa horário de Brasília", () => {
  const de = "2026-12-12T17:30:00+00:00", ate = "2026-12-15T12:10:00+00:00";
  assert.equal(C.textoLacuna({ de, ate, paginaAproximada: 3 }), "entre 12/12/2026, 14:30 e 15/12/2026, 09:10 (por volta da página 3)");
  assert.match(C.textoLacuna({ de, ate: null, paginaAproximada: 1 }), /^mensagens depois de 12\/12/);
  assert.match(C.textoLacuna({ de: null, ate, paginaAproximada: 9 }), /^antes de 15\/12.*início do chat/);
});

test("removerTokens tira o token e mantém a paginação", () => {
  assert.equal(C.removerTokens("/chat/1?size=10&captcha=abc.def&page=6"), "/chat/1?size=10&captcha=[omitido]&page=6");
  assert.equal(C.removerTokens("/chat/1?page=6"), "/chat/1?page=6");
});

test("certame por grupo: rotas do fornecedor logado e itens por capturar", () => {
  const f = "/comprasnet-fase-externa/api/v1/compras/15640305000272026";
  for (const r of ["itens/em-selecao-fornecedores", "em-selecao-fornecedores/participacoes/1/itens/propostas", "em-selecao-fornecedores/participacoes/1/itens/-2/propostas"])
    assert.equal(C.descreverCaptura(`${f}/${r}?captcha=x`), "propostas da sua empresa");
  assert.equal(C.descreverCaptura(`${f}/em-selecao-fornecedores/itens/-2/propostas`), "propostas do grupo (nº -2)");
  assert.match(C.avisoGrupos({ gruposIncompletos: [{ identificador: "G1", capturados: 0, total: 5 }] }), /G1 \(0 de 5\)/);
  assert.equal(C.avisoGrupos({ gruposIncompletos: [] }), null);
  assert.equal(C.avisoGrupos({}), null); // servidor anterior à v1.7.2
});

test("avisoListaItens", () => {
  assert.match(C.avisoListaItens({ itensConhecidos: 0, itensOficiais: 0 }), /ainda não foi capturada/);
  assert.match(C.avisoListaItens({ itensConhecidos: 1, itensOficiais: 30 }), /1 de 30/);
  assert.equal(C.avisoListaItens({ itensConhecidos: 30, itensOficiais: 30 }), null);
});

test("alternarOculto liga e desliga o painel por certame sem alterar o mapa recebido", () => {
  const vazio = {};
  const oculto = C.alternarOculto(vazio, "15812205004492026", true);
  assert.deepEqual(oculto, { "15812205004492026": true });
  assert.deepEqual(vazio, {});
  assert.deepEqual(C.alternarOculto(oculto, "15812205004492026", false), {});
  assert.deepEqual(C.alternarOculto(undefined, "1", false), {});
  assert.deepEqual(C.alternarOculto({ a: true }, "b", true), { a: true, b: true });
});
