const baseUrlInput = document.getElementById("baseUrl");
const apiKeyInput = document.getElementById("apiKey");
const diagnosticModeInput = document.getElementById("diagnosticMode");
const statusEl = document.getElementById("status");

async function load() {
  const { baseUrl, apiKey, diagnosticMode, lastSuccess, lastError } = await chrome.storage.local.get([
    "baseUrl",
    "apiKey",
    "diagnosticMode",
    "lastSuccess",
    "lastError",
  ]);
  baseUrlInput.value = baseUrl ?? "";
  apiKeyInput.value = apiKey ?? "";
  diagnosticModeInput.checked = !!diagnosticMode;
  renderStatus(lastSuccess, lastError);
}

function renderStatus(lastSuccess, lastError) {
  const lines = [];
  if (lastSuccess) {
    lines.push(`<div class="ok">Última captura enviada: certame ${lastSuccess.comprasGovId} em ${new Date(lastSuccess.at).toLocaleString("pt-BR")}</div>`);
  }
  if (lastError) {
    lines.push(`<div class="err">Último erro: ${lastError.message} em ${new Date(lastError.at).toLocaleString("pt-BR")}</div>`);
  }
  statusEl.innerHTML = lines.join("") || "Nenhuma captura enviada ainda.";
}

document.getElementById("save").addEventListener("click", async () => {
  const baseUrl = baseUrlInput.value.trim().replace(/\/$/, "");
  const apiKey = apiKeyInput.value.trim();

  if (!baseUrl || !apiKey) {
    statusEl.innerHTML = '<div class="err">Preencha os dois campos.</div>';
    return;
  }

  try {
    const origin = new URL(baseUrl).origin + "/*";
    const granted = await chrome.permissions.request({ origins: [origin] });
    if (!granted) {
      statusEl.innerHTML = '<div class="err">Permissão necessária para enviar dados a essa URL não foi concedida.</div>';
      return;
    }
  } catch {
    statusEl.innerHTML = '<div class="err">URL inválida.</div>';
    return;
  }

  await chrome.storage.local.set({ baseUrl, apiKey, diagnosticMode: diagnosticModeInput.checked });
  statusEl.innerHTML = '<div class="ok">Configuração salva.</div>';
});

load();
