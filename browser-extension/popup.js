// Painel da extensão: lista os certames cadastrados, do mais desatualizado pro mais
// recente. Cada clique aqui é um gesto real do usuário — a extensão nunca abre uma aba
// por conta própria (ver ADENDO 3: navegação automatizada, mesmo sem CDP, arrisca
// reativar o desafio hCaptcha).

const lista = document.getElementById("lista");
const statusEl = document.getElementById("status");

function formatRelative(iso) {
  if (!iso) return "nunca capturado";
  const diffMs = Date.now() - new Date(iso).getTime();
  const dias = Math.floor(diffMs / (1000 * 60 * 60 * 24));
  if (dias <= 0) return "capturado hoje";
  if (dias === 1) return "capturado há 1 dia";
  return `capturado há ${dias} dias`;
}

function portalUrl(comprasGovId) {
  return `https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-web/public/compras/acompanhamento-compra?compra=${encodeURIComponent(comprasGovId)}`;
}

// Rota documentada em COMPRASGOV_API_MAPEADA.md §1 — página pública de um item específico,
// mesmo princípio da página principal (navegação real do usuário, nunca automática).
function portalItemUrl(comprasGovId, numero) {
  return `https://cnetmobile.estaleiro.serpro.gov.br/comprasnet-web/public/compras/acompanhamento-compra/item/${encodeURIComponent(numero)}?compra=${encodeURIComponent(comprasGovId)}`;
}

function formatUltimaCaptura(iso) {
  return iso ? `última captura: ${formatRelative(iso)}` : "nunca capturado";
}

async function carregarCobertura(comprasGovId, container, baseUrl, apiKey) {
  container.textContent = "Carregando…";
  try {
    const response = await fetch(`${baseUrl.replace(/\/$/, "")}/api/ingest/comprasgov/cobertura/${encodeURIComponent(comprasGovId)}`, {
      headers: { "X-Api-Key": apiKey },
    });
    if (!response.ok) {
      container.textContent = `Não foi possível carregar (HTTP ${response.status}).`;
      return;
    }
    const cobertura = await response.json();
    container.textContent = "";

    const chatLinha = document.createElement("div");
    chatLinha.className = "cobertura-linha";
    chatLinha.textContent = `Chat — ${formatUltimaCaptura(cobertura.chatUltimaCapturaEm)}`;
    container.appendChild(chatLinha);

    const informativosLinha = document.createElement("div");
    informativosLinha.className = "cobertura-linha";
    informativosLinha.textContent = `Quadro informativo — ${formatUltimaCaptura(cobertura.informativosUltimaCapturaEm)}`;
    container.appendChild(informativosLinha);

    if (cobertura.itensPendentes.length === 0) {
      const ok = document.createElement("div");
      ok.className = "cobertura-linha";
      ok.textContent = "Todos os itens já têm detalhamento e propostas capturados.";
      container.appendChild(ok);
      return;
    }

    const itensTitulo = document.createElement("div");
    itensTitulo.className = "cobertura-linha";
    itensTitulo.textContent = `Itens pendentes (${cobertura.itensPendentes.length}):`;
    container.appendChild(itensTitulo);

    for (const item of cobertura.itensPendentes) {
      const linha = document.createElement("div");
      linha.className = "cobertura-item";

      const label = document.createElement("span");
      const faltando = [item.faltaDetalhamento ? "detalhamento" : null, item.faltaPropostas ? "propostas" : null]
        .filter(Boolean).join(" e ");
      label.textContent = `${item.identificador} — ${item.descricao || "sem descrição"} (falta ${faltando})`;
      linha.appendChild(label);

      const abrirItem = document.createElement("button");
      abrirItem.textContent = "Abrir";
      abrirItem.addEventListener("click", () => {
        chrome.tabs.create({ url: portalItemUrl(comprasGovId, item.numero) });
      });
      linha.appendChild(abrirItem);

      container.appendChild(linha);
    }
  } catch (err) {
    container.textContent = `Erro ao carregar cobertura: ${err?.message ?? err}`;
  }
}

async function carregar() {
  const { baseUrl, apiKey } = await chrome.storage.local.get(["baseUrl", "apiKey"]);
  if (!baseUrl || !apiKey) {
    statusEl.textContent = "Configure a URL e a chave de API primeiro.";
    return;
  }

  try {
    const response = await fetch(`${baseUrl.replace(/\/$/, "")}/api/ingest/comprasgov/fila`, {
      headers: { "X-Api-Key": apiKey },
    });
    if (!response.ok) {
      statusEl.textContent = `Não foi possível carregar a fila (HTTP ${response.status}).`;
      return;
    }

    const fila = await response.json();
    if (fila.length === 0) {
      statusEl.textContent = "Nenhum certame cadastrado com Compras.gov vinculado.";
      return;
    }

    for (const item of fila) {
      const li = document.createElement("li");

      const titulo = document.createElement("div");
      titulo.className = "titulo";
      titulo.textContent = item.title || item.orgaoNome || item.comprasGovId;
      li.appendChild(titulo);

      const meta = document.createElement("div");
      meta.className = "meta";
      meta.textContent = `${item.comprasGovId} · ${formatRelative(item.lastSyncAt)}`;
      li.appendChild(meta);

      const botao = document.createElement("button");
      botao.className = "abrir";
      botao.textContent = "Abrir no portal";
      botao.addEventListener("click", () => {
        chrome.tabs.create({ url: portalUrl(item.comprasGovId) });
      });
      li.appendChild(botao);

      const coberturaContainer = document.createElement("div");
      coberturaContainer.className = "cobertura";

      const botaoCobertura = document.createElement("button");
      botaoCobertura.className = "detalhes";
      botaoCobertura.textContent = "O que falta";
      let carregado = false;
      botaoCobertura.addEventListener("click", () => {
        const abrindo = !coberturaContainer.classList.contains("aberta");
        coberturaContainer.classList.toggle("aberta", abrindo);
        if (abrindo && !carregado) {
          carregado = true;
          carregarCobertura(item.comprasGovId, coberturaContainer, baseUrl, apiKey);
        }
      });
      li.appendChild(botaoCobertura);
      li.appendChild(coberturaContainer);

      lista.appendChild(li);
    }
  } catch (err) {
    statusEl.textContent = `Erro ao carregar a fila: ${err?.message ?? err}`;
  }
}

document.getElementById("abrir-opcoes").addEventListener("click", (e) => {
  e.preventDefault();
  chrome.runtime.openOptionsPage();
});

carregar();
