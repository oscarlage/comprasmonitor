// Funções puras compartilhadas pelo service worker (importScripts), pelo popup e pelo painel
// na página. Sem acesso a rede, storage ou DOM. Testes: tests/browser-extension/.
var ComprasMonitorComum = (() => {
  const PORTAL = "https://cnetmobile.estaleiro.serpro.gov.br";
  const PAGINA_COMPRA = `${PORTAL}/comprasnet-web/public/compras/acompanhamento-compra`;

  function portalUrl(comprasGovId) {
    return `${PAGINA_COMPRA}?compra=${encodeURIComponent(comprasGovId)}`;
  }

  // Rota documentada em COMPRASGOV_API_MAPEADA.md §1 — página pública de um item específico.
  function portalItemUrl(comprasGovId, numero) {
    return `${PAGINA_COMPRA}/item/${encodeURIComponent(numero)}?compra=${encodeURIComponent(comprasGovId)}`;
  }

  /** Certame e item da página aberta no portal; null fora dele ou sem certame na URL. */
  function lerPagina(url) {
    let u;
    try { u = new URL(url); } catch { return null; }
    const comprasGovId = u.searchParams.get("compra");
    if (u.origin !== PORTAL || !/^[0-9]{10,17}$/.test(comprasGovId ?? "")) return null;
    const item = u.pathname.match(/\/item\/(-?\d+)(?:\/|$)/);
    return { comprasGovId, item: item ? Number(item[1]) : null };
  }

  /**
   * Itens a abrir: só os sem propostas. A página do item não pede o detalhamento ao portal
   * (visto em 22/12/2026), então contá-lo deixaria todo item pendente para sempre.
   */
  function semPropostas(itens) {
    return itens.filter((i) => i.faltaPropostas);
  }

  // Página reaberta antes disso não traria novidade; também é o que encerra a rodada.
  const REABRIR_APOS_MS = 30 * 60 * 1000;

  /** Percorre só os itens da empresa, salvo sem nenhum indicado ou com "todos" marcado. */
  function soMeus(cobertura, todos) {
    return !todos && cobertura.meusItens.length > 0;
  }

  /** Itens a abrir pela primeira vez, conforme o modo. Inclui item indicado ainda desconhecido. */
  function itensQueFaltam(cobertura, todos) {
    const conhecidos = semPropostas(cobertura.itensPendentes);
    if (!soMeus(cobertura, todos)) return conhecidos;
    return cobertura.meusItens.filter((i) => !i.propostasCapturadasEm)
      .map(({ numero }) => conhecidos.find((c) => c.numero === numero) ?? { numero, identificador: String(numero), descricao: null });
  }

  /**
   * Próximo item a abrir, seguindo a numeração a partir do atual. O atual nunca volta — se a
   * página dele não carregou, reabri-la em sequência prenderia o usuário nele. Com todos os
   * itens da empresa já capturados, volta ao de captura mais antiga, para atualizá-lo.
   */
  function proximoPendente(cobertura, atual, todos, agora = Date.now()) {
    const faltam = itensQueFaltam(cobertura, todos).filter((i) => i.numero !== atual).sort((a, b) => a.numero - b.numero);
    if (faltam.length > 0) return faltam.find((i) => atual === null || i.numero > atual) ?? faltam[0];
    if (!soMeus(cobertura, todos)) return null;
    return cobertura.meusItens
      .filter((i) => i.numero !== atual && i.propostasCapturadasEm && agora - new Date(i.propostasCapturadasEm) > REABRIR_APOS_MS)
      .sort((a, b) => new Date(a.propostasCapturadasEm) - new Date(b.propostasCapturadasEm))[0] ?? null;
  }

  /** Situação dos itens em uma linha, para o painel e o popup. */
  function resumoItens(cobertura, todos) {
    const faltam = itensQueFaltam(cobertura, todos).length;
    if (soMeus(cobertura, todos)) {
      const total = `Meus itens: ${cobertura.meusItens.length}`;
      if (faltam > 0) return `${total}, ${faltam} sem propostas`;
      const antiga = cobertura.meusItens.map((i) => i.propostasCapturadasEm).sort((a, b) => new Date(a) - new Date(b))[0];
      return `${total}, todos capturados (o mais antigo em ${dataHora(antiga)})`;
    }
    if (cobertura.itensConhecidos === 0) return null;
    return faltam > 0 ? `Itens sem propostas: ${faltam}` : `Nada pendente nos itens conhecidos (${cobertura.itensConhecidos}).`;
  }

  function dataHora(iso) {
    return new Date(iso).toLocaleString("pt-BR", {
      timeZone: "America/Sao_Paulo", day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit",
    });
  }

  function textoLacuna({ de, ate, paginaAproximada }) {
    if (!ate) return `mensagens depois de ${dataHora(de)} (abra a 1ª página)`;
    const pagina = paginaAproximada ? ` (por volta da página ${paginaAproximada})` : "";
    return de ? `entre ${dataHora(de)} e ${dataHora(ate)}${pagina}` : `antes de ${dataHora(ate)}, até o início do chat${pagina}`;
  }

  /** Aviso quando a lista de itens conhecida é menor que a da API oficial; null se está ok. */
  function avisoListaItens({ itensConhecidos, itensOficiais }) {
    if (itensConhecidos === 0) return "A lista de itens ainda não foi capturada — abra a lista de itens do certame e passe por todas as páginas.";
    if (itensOficiais > itensConhecidos)
      return `Só ${itensConhecidos} de ${itensOficiais} itens são conhecidos — abra a lista de itens do certame e passe por todas as páginas.`;
    return null;
  }

  /** Grupos com itens por capturar: a lista do portal só traz a linha do grupo. */
  function avisoGrupos({ gruposIncompletos }) {
    if (!gruposIncompletos?.length) return null;
    const grupos = gruposIncompletos.map((g) => `${g.identificador} (${g.capturados} de ${g.total})`).join(", ");
    return `Itens de grupo capturados: ${grupos}. Na página do grupo, abra a proposta de um fornecedor para trazê-los.`;
  }

  /** Nome legível do que foi capturado, para o painel; null para o que não interessa ao usuário. */
  function descreverCaptura(url) {
    const caminho = url.split("?")[0];
    const item = caminho.match(/\/itens\/(-?\d+)/)?.[1];
    if (/\/chat\/\d+\/itens\//.test(caminho)) return `chat do item ${item}`;
    if (/\/chat\/\d+\/?$/.test(caminho)) {
      const pagina = Number(url.match(/[?&]page=(\d+)/)?.[1] ?? 0);
      return `chat, página ${pagina + 1}`;
    }
    if (/\/itens\/em-selecao-fornecedores\/?$|\/em-selecao-fornecedores\/participacoes\/\d+\/itens(\/-?\d+)?\/propostas$/.test(caminho))
      return "propostas da sua empresa";
    if (/\/itens-grupo\/propostas$/.test(caminho)) return `propostas do fornecedor no grupo ${item}`;
    if (/\/itens\/-?\d+\/propostas/.test(caminho)) return item.startsWith("-") ? `propostas do grupo (nº ${item})` : `propostas do item ${item}`;
    if (/\/itens\/-?\d+\/detalhamento/.test(caminho)) return `detalhamento do item ${item}`;
    if (/\/(informativos|quadro-informativo\/)/.test(caminho)) return "quadro informativo";
    if (/\/compras\/\d+\/itens\/?$/.test(caminho)) return "lista de itens (uma página)";
    if (/\/compras\/\d+\/?$/.test(caminho)) return "dados do certame";
    return null;
  }

  // Certames em que o painel não aparece (chrome.storage.local): { [comprasGovId]: true }.
  // Na fase de lances, um painel sobre a página do portal atrapalha; a captura passiva segue.
  const CHAVE_PAINEL_OCULTO = "painelOculto";

  /** Novo mapa de certames ocultos, sem mexer no recebido; mostrar remove a chave. */
  function alternarOculto(mapa, comprasGovId, ocultar) {
    const novo = { ...(mapa ?? {}) };
    if (ocultar) novo[comprasGovId] = true;
    else delete novo[comprasGovId];
    return novo;
  }

  /** Tira tokens de autenticação da URL, preservando paginação e o caminho. */
  function removerTokens(url) {
    return String(url).replace(/([?&](?:captcha|token|access_token|authorization|api_key|apikey)=)[^&#]*/gi, "$1[omitido]");
  }

  return { CHAVE_PAINEL_OCULTO, alternarOculto, itensQueFaltam, resumoItens, soMeus, removerTokens, portalUrl, portalItemUrl, lerPagina, proximoPendente, textoLacuna, avisoListaItens, avisoGrupos, descreverCaptura };
})();

if (typeof module !== "undefined") module.exports = ComprasMonitorComum;
