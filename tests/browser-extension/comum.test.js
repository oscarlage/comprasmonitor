// Rodar: node --test tests/browser-extension/*.test.js
const test = require("node:test");
const assert = require("node:assert/strict");
const C = require("../../browser-extension/comum.js");

const item = (numero, faltaPropostas = true) => ({ numero, faltaPropostas, faltaDetalhamento: true });

test("proximoPendente segue a numeração e dá a volta", () => {
  const itens = [item(10), item(2), item(5)];
  assert.equal(C.proximoPendente(itens, null).numero, 2);
  assert.equal(C.proximoPendente(itens, 5).numero, 10);
  assert.equal(C.proximoPendente(itens, 10).numero, 2);
});

test("proximoPendente ignora quem só não tem detalhamento e nunca repete o atual", () => {
  assert.equal(C.proximoPendente([item(1, false), item(9)], null).numero, 9);
  assert.equal(C.proximoPendente([item(1, false), item(9)], 9), null);
  assert.equal(C.proximoPendente([item(9)], 9), null);
  assert.equal(C.proximoPendente([], null), null);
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

test("avisoListaItens", () => {
  assert.match(C.avisoListaItens({ itensConhecidos: 0, itensOficiais: 0 }), /ainda não foi capturada/);
  assert.match(C.avisoListaItens({ itensConhecidos: 1, itensOficiais: 30 }), /1 de 30/);
  assert.equal(C.avisoListaItens({ itensConhecidos: 30, itensOficiais: 30 }), null);
});
