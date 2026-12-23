// Aviso no canto da página do certame: o que já foi capturado nesta tela, o que falta e o
// botão "Próximo pendente". Abre no canto superior direito — no inferior cobria a paginação
// do chat do portal — e pode ser arrastado pelo título; posição e estado recolhido ficam em
// chrome.storage.local. Um painel de página não pode ir para a barra do navegador: lá a
// extensão só tem o ícone/popup, que fecha ao clicar fora. Só fala com o service worker da extensão — não requisita nada ao
// portal nem mexe na página dele (vive num shadow DOM próprio). A navegação acontece apenas
// num clique real do usuário (isTrusted), um item por clique: ver ADENDO 3/4 de
// COMPRASGOV_API_MAPEADA.md.
// O "×" oculta o painel naquele certame (ex.: na fase de lances, na área autenticada); ele volta
// pela caixa "Mostrar o painel" no popup. A captura passiva continua igual com o painel oculto.
(() => {
  const C = ComprasMonitorComum;
  let urlAtual = null;
  let pagina = null;
  let capturados = new Set();
  let ui = null;
  let ocultos = {};

  function criar(tag, texto, classe) {
    const el = document.createElement(tag);
    if (texto) el.textContent = texto;
    if (classe) el.className = classe;
    return el;
  }

  function montar() {
    const host = document.createElement("div");
    host.id = "comprasmonitor-painel";
    const raiz = host.attachShadow({ mode: "open" });
    const css = new CSSStyleSheet();
    css.replaceSync(`
      :host { all: initial; position: fixed; right: 16px; top: 16px; z-index: 2147483647; }
      section { font: 13px/1.4 system-ui, sans-serif; width: 270px; max-height: 60vh; overflow-y: auto; box-sizing: border-box;
        color: #222; background: #fff; border: 1px solid #bbb; border-radius: 8px; padding: 10px 12px; box-shadow: 0 2px 10px #0003; }
      header { display: flex; justify-content: space-between; align-items: center; font-weight: 600; cursor: move; user-select: none; touch-action: none; }
      header button { border: 0; background: none; font-size: 16px; cursor: pointer; padding: 0 4px; }
      p { margin: 6px 0 0; } ul { margin: 4px 0 0; padding-left: 18px; }
      .ok { color: #1a7f37; } .espera { color: #666; } .erro { color: #c0392b; }
      .proximo { margin-top: 8px; width: 100%; padding: 6px; cursor: pointer; font: inherit; color: #fff; background: #1f5fbf; border: 0; border-radius: 5px; }
      .proximo:disabled { opacity: .6; cursor: default; }
      form { display: flex; gap: 6px; align-items: end; margin-top: 8px; }
      form label { flex: 1; } form input { width: 100%; box-sizing: border-box; font: inherit; padding: 3px 6px; }
      form button { font: inherit; padding: 3px 8px; cursor: pointer; }
      .todos[hidden] { display: none; }
      .todos:not([hidden]) { display: flex; gap: 6px; align-items: center; margin-top: 6px; }
      .recolhido > :not(header) { display: none; }
    `);
    raiz.adoptedStyleSheets = [css];

    const caixa = criar("section");
    caixa.setAttribute("aria-label", "ComprasMonitor");
    const topo = criar("header");
    const recolher = criar("button", "–");
    recolher.setAttribute("aria-label", "Recolher ou expandir");
    const aplicarRecolhido = (sim) => {
      caixa.classList.toggle("recolhido", sim);
      recolher.textContent = sim ? "+" : "–";
    };
    recolher.addEventListener("click", () => {
      const sim = !caixa.classList.contains("recolhido");
      aplicarRecolhido(sim);
      chrome.storage.local.set({ [CHAVE_RECOLHIDO]: sim }).catch(() => {});
    });
    const ocultar = criar("button", "×");
    ocultar.setAttribute("aria-label", "Ocultar o painel neste certame");
    ocultar.title = "Ocultar o painel neste certame. Para reexibir: ícone da extensão → \"Mostrar o painel\". A captura continua.";
    ocultar.addEventListener("click", (evento) => {
      if (!evento.isTrusted || !pagina) return;
      ocultos = C.alternarOculto(ocultos, pagina.comprasGovId, true);
      chrome.storage.local.set({ [C.CHAVE_PAINEL_OCULTO]: ocultos }).catch(() => {});
      exibir(false, false);
    });
    const botoes = criar("span");
    botoes.append(recolher, ocultar);
    const titulo = criar("span", "ComprasMonitor");
    titulo.title = "Arraste para mover · duplo clique volta ao canto";
    topo.append(titulo, botoes);

    const captura = criar("p");
    captura.setAttribute("role", "status");
    const envio = criar("p");
    const falta = criar("div");
    const proximo = criar("button", "Próximo pendente", "proximo");
    proximo.addEventListener("click", async (evento) => {
      if (!evento.isTrusted || !pagina) return;
      proximo.disabled = true;
      const r = await pedir({ type: "PROXIMO", comprasGovId: pagina.comprasGovId, itemAtual: pagina.item, naLista: pagina.item === null });
      proximo.disabled = false;
      if (r.erro) mostrar(envio, r.erro, "erro");
      else if (r.atualizados) mostrar(envio, "Seus itens estão em dia (capturados há menos de 30 min).", "ok");
      else if (r.abriuLista) mostrar(envio, "Abrindo a lista de itens…", "espera");
      // O aviso da lista já está no painel (atualizarFalta); aqui só o que fazer nesta tela.
      else if (r.listaIncompleta) mostrar(envio, "Passe por todas as páginas da lista nesta tela.", "erro");
      else if (!r.item) mostrar(envio, "Nenhum outro item pendente.", "ok");
    });

    const formulario = criar("form");
    const rotulo = criar("label", "Meus itens");
    const campo = criar("input");
    campo.placeholder = "ex.: 1-10, 15, 22";
    campo.maxLength = 300;
    rotulo.append(campo);
    formulario.append(rotulo, criar("button", "Salvar"));
    formulario.addEventListener("submit", async (evento) => {
      evento.preventDefault();
      if (!evento.isTrusted || !pagina) return;
      const r = await pedir({ type: "MEUS_ITENS", comprasGovId: pagina.comprasGovId, itens: campo.value });
      mostrar(envio, r.erro ?? "Meus itens: salvo.", r.erro ? "erro" : "ok");
      if (r.erro) return;
      campo.blur();
      if (pagina) atualizarFalta();
    });
    const opcaoTodos = criar("label", null, "todos");
    const todos = criar("input");
    todos.type = "checkbox";
    todos.addEventListener("change", async () => {
      if (!pagina) return;
      await pedir({ type: "TODOS", comprasGovId: pagina.comprasGovId, todos: todos.checked });
      if (pagina) atualizarFalta();
    });
    opcaoTodos.append(todos, "Percorrer todos os itens");
    // O que se digita aqui não pode acionar atalhos da página do portal.
    for (const tipo of ["keydown", "keypress", "keyup"]) host.addEventListener(tipo, (e) => e.stopPropagation());

    caixa.append(topo, captura, envio, falta, formulario, opcaoTodos, proximo);
    raiz.append(caixa);
    document.documentElement.append(host);
    arrastavel(host, topo, botoes);
    chrome.storage.local.get([CHAVE_POSICAO, CHAVE_RECOLHIDO]).then((salvo) => {
      if (salvo[CHAVE_POSICAO]) posicionar(host, salvo[CHAVE_POSICAO].left, salvo[CHAVE_POSICAO].top);
      if (salvo[CHAVE_RECOLHIDO]) aplicarRecolhido(true);
    }).catch(() => {});
    return { host, raiz, captura, envio, falta, campo, todos, opcaoTodos };
  }

  const CHAVE_POSICAO = "painelPosicao";
  const CHAVE_RECOLHIDO = "painelRecolhido";

  // Mantém ao menos o título visível: uma posição salva numa janela maior não pode deixar o
  // painel fora da tela numa menor.
  function posicionar(host, left, top) {
    const largura = host.offsetWidth || 270;
    const x = Math.min(Math.max(0, left), Math.max(0, innerWidth - largura));
    const y = Math.min(Math.max(0, top), Math.max(0, innerHeight - 32));
    host.style.setProperty("left", `${x}px`);
    host.style.setProperty("top", `${y}px`);
    host.style.setProperty("right", "auto");
    return { left: x, top: y };
  }

  function arrastavel(host, alca, ignorar) {
    let inicio = null;
    alca.addEventListener("pointerdown", (e) => {
      if (e.button !== 0 || e.composedPath().includes(ignorar)) return;
      const r = host.getBoundingClientRect();
      inicio = { dx: e.clientX - r.left, dy: e.clientY - r.top };
      alca.setPointerCapture(e.pointerId);
      e.preventDefault();
    });
    alca.addEventListener("pointermove", (e) => {
      if (inicio) posicionar(host, e.clientX - inicio.dx, e.clientY - inicio.dy);
    });
    const soltar = () => {
      if (!inicio) return;
      inicio = null;
      const r = host.getBoundingClientRect();
      chrome.storage.local.set({ [CHAVE_POSICAO]: { left: r.left, top: r.top } }).catch(() => {});
    };
    alca.addEventListener("pointerup", soltar);
    alca.addEventListener("pointercancel", soltar);
    alca.addEventListener("dblclick", (e) => {
      if (e.composedPath().includes(ignorar)) return;
      for (const p of ["left", "top", "right"]) host.style.removeProperty(p);
      chrome.storage.local.remove(CHAVE_POSICAO).catch(() => {});
    });
    addEventListener("resize", () => {
      if (host.style.left) posicionar(host, parseFloat(host.style.left), parseFloat(host.style.top));
    });
  }

  function mostrar(el, texto, classe) {
    el.textContent = texto;
    el.className = classe;
  }

  async function pedir(mensagem) {
    try {
      return (await chrome.runtime.sendMessage(mensagem)) ?? { erro: "Sem resposta da extensão." };
    } catch {
      return { erro: "Extensão atualizada — recarregue esta página." };
    }
  }

  function mostrarCaptura() {
    if (capturados.size === 0) mostrar(ui.captura, "Aguardando os dados desta página…", "espera");
    else mostrar(ui.captura, `✓ Capturado: ${[...capturados].join("; ")}. Pode seguir.`, "ok");
  }

  async function atualizarFalta() {
    if (!ui || !pagina) return;
    const { comprasGovId } = pagina;
    const r = await pedir({ type: "COBERTURA", comprasGovId });
    if (pagina?.comprasGovId !== comprasGovId || !ui) return;
    ui.falta.textContent = "";
    if (r.erro) {
      ui.falta.append(criar("p", r.erro, "erro"));
      return;
    }
    const c = r.cobertura;
    const aviso = C.avisoListaItens(c);
    if (aviso) ui.falta.append(criar("p", aviso, "erro"));
    const resumo = C.resumoItens(c, r.todos);
    if (resumo) ui.falta.append(criar("p", resumo));
    const grupos = C.avisoGrupos(c);
    if (grupos) ui.falta.append(criar("p", grupos));
    // Não apagar o que está sendo digitado quando chega a confirmação de um envio.
    if (ui.raiz.activeElement !== ui.campo) ui.campo.value = c.meusItensTexto ?? "";
    ui.todos.checked = r.todos;
    ui.opcaoTodos.hidden = c.meusItens.length === 0;
    if (!c.chatUltimaCapturaEm) ui.falta.append(criar("p", "Chat: nunca capturado."));
    else if (c.chatLacunas.length === 0) ui.falta.append(criar("p", "Chat: nenhuma página faltando até a última captura."));
    else {
      const lista = criar("ul");
      for (const l of c.chatLacunas) lista.append(criar("li", C.textoLacuna(l)));
      ui.falta.append(criar("p", "Falta no chat:"), lista);
    }
  }

  // A SPA troca de tela sem recarregar o documento. Chamada também antes de tratar cada
  // captura, para a primeira da tela nova não ser contada na anterior.
  function sincronizar() {
    if (location.href === urlAtual) return;
    urlAtual = location.href;
    const nova = C.lerPagina(urlAtual);
    const mudouCertame = nova?.comprasGovId !== pagina?.comprasGovId;
    pagina = nova;
    capturados = new Set();
    exibir(true, mudouCertame);
  }

  // Monta, mantém ou tira o painel conforme a página e os certames ocultos.
  function exibir(novaTela, mudouCertame) {
    if (!pagina || ocultos[pagina.comprasGovId]) {
      ui?.host.remove();
      ui = null;
      return;
    }
    const novo = !ui;
    if (!novo && !novaTela) return;
    ui ??= montar();
    mostrarCaptura();
    mostrar(ui.envio, "", "");
    if (mudouCertame || novo) {
      ui.falta.textContent = "";
      ui.campo.value = "";
      ui.opcaoTodos.hidden = true;
      atualizarFalta();
    }
  }

  chrome.runtime.onMessage.addListener((m) => {
    if (m?.type !== "CAPTURADO" && m?.type !== "ENVIO") return;
    sincronizar();
    if (!ui || !pagina || m.comprasGovId !== pagina.comprasGovId) return;
    if (m.type === "CAPTURADO") {
      capturados.add(m.descricao);
      mostrarCaptura();
      mostrar(ui.envio, "Envio ao ComprasMonitor em até 30 s, mesmo se você sair da página.", "espera");
    } else {
      mostrar(ui.envio, m.erro ?? "Enviado ao ComprasMonitor.", m.erro ? "erro" : "ok");
      if (!m.erro) atualizarFalta();
    }
  });

  chrome.storage.onChanged.addListener((mudancas, area) => {
    if (area !== "local" || !(C.CHAVE_PAINEL_OCULTO in mudancas)) return;
    ocultos = mudancas[C.CHAVE_PAINEL_OCULTO].newValue ?? {};
    exibir(false, false);
  });

  // Lê os ocultos antes da primeira exibição: o painel não pode piscar na tela de lances.
  chrome.storage.local.get(C.CHAVE_PAINEL_OCULTO)
    .then((salvo) => { ocultos = salvo[C.CHAVE_PAINEL_OCULTO] ?? {}; })
    .catch(() => {})
    .finally(() => {
      setInterval(sincronizar, 500);
      sincronizar();
    });
})();
