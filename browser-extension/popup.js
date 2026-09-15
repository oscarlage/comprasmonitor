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
