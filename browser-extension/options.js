const baseUrlInput = document.getElementById("baseUrl");
const apiKeyInput = document.getElementById("apiKey");
const diagnosticModeInput = document.getElementById("diagnosticMode");
const statusEl = document.getElementById("status");

function dataHora(iso) {
  return new Date(iso).toLocaleString("pt-BR");
}

async function refreshStatus(prefix = "") {
  const data = await chrome.storage.local.get(null);
  const queues = Object.entries(data).filter(([key, val]) => key.startsWith("pending:") && Array.isArray(val) && val.length);
  const lines = [prefix, `Capturas pendentes: ${queues.reduce((soma, [, val]) => soma + val.length, 0)}`];
  for (const [key, val] of queues) lines.push(`${key.slice("pending:".length)}: ${val.length}`);
  const { lastSuccess, lastError } = data;
  if (lastSuccess)
    lines.push(`Último envio confirmado: ${lastSuccess.comprasGovId} — ${dataHora(lastSuccess.at)}`
      + (lastSuccess.quantidade ? ` (${lastSuccess.quantidade} capturas)` : ""));
  if (lastError) lines.push(`Último erro: ${lastError.message} — ${dataHora(lastError.at)}`);
  // textContent: as mensagens podem trazer texto vindo do servidor.
  statusEl.textContent = lines.filter(Boolean).join("\n");
}

async function load() {
  const { baseUrl, apiKey, diagnosticMode } = await chrome.storage.local.get(["baseUrl", "apiKey", "diagnosticMode"]);
  baseUrlInput.value = baseUrl ?? "";
  apiKeyInput.value = apiKey ?? "";
  diagnosticModeInput.checked = !!diagnosticMode;
  await refreshStatus();
}

document.getElementById("save").addEventListener("click", async () => {
  const baseUrl = baseUrlInput.value.trim().replace(/\/$/, "");
  const apiKey = apiKeyInput.value.trim();
  if (!baseUrl || !apiKey) return void refreshStatus("Preencha os dois campos.");
  try {
    const url = new URL(baseUrl);
    // A chave de API vai no header: só HTTPS, exceto no desenvolvimento local.
    if (url.protocol !== "https:" && !(url.protocol === "http:" && url.hostname === "localhost")) throw new Error();
    if (url.username || url.password || url.search || url.hash) throw new Error();
    const granted = await chrome.permissions.request({ origins: [url.origin + "/*"] });
    if (!granted) return void refreshStatus("Permissão necessária não concedida.");
    await chrome.storage.local.set({ baseUrl, apiKey, diagnosticMode: diagnosticModeInput.checked });
    await refreshStatus("Configuração salva.");
  } catch {
    await refreshStatus("URL inválida ou falha ao salvar.");
  }
});

document.getElementById("retry").addEventListener("click", async () => {
  statusEl.textContent = "Solicitando envio das pendências...";
  try {
    await chrome.runtime.sendMessage({ type: "FLUSH_PENDING" });
    await refreshStatus("Tentativa concluída. Confira o resultado abaixo.");
  } catch {
    await refreshStatus("Não foi possível confirmar a tentativa de envio.");
  }
});

document.getElementById("test").addEventListener("click", async () => {
  try {
    const { baseUrl, apiKey } = await chrome.storage.local.get(["baseUrl", "apiKey"]);
    if (!baseUrl || !apiKey) return void refreshStatus("Salve a configuração primeiro.");
    const response = await fetch(`${baseUrl.replace(/\/$/, "")}/api/ingest/comprasgov/fila`, {
      headers: { "X-Api-Key": apiKey }, redirect: "error", signal: AbortSignal.timeout(15000),
    });
    if (!response.ok) return void refreshStatus(`Teste de leitura: HTTP ${response.status}`);
    const fila = await response.json();
    await refreshStatus(Array.isArray(fila) ? `Teste de leitura OK. Certames: ${fila.length}` : "Resposta inesperada da API.");
  } catch {
    await refreshStatus("Teste de leitura falhou.");
  }
});

chrome.storage.onChanged.addListener((changes, area) => {
  if (area === "local" && Object.keys(changes).some((key) => key.startsWith("pending:") || key === "lastSuccess" || key === "lastError"))
    void refreshStatus();
});
void load();
