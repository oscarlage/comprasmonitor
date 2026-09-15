// Service worker — único lugar da extensão que fala com o backend do ComprasMonitor.
// Bufferiza as capturas por comprasGovId (debounce curto) para mandar um lote por
// carregamento de página, em vez de uma requisição por captura.

const DEBOUNCE_MS = 2000;

// Limitação conhecida do MV3: o service worker pode ser suspenso em inatividade mesmo
// com um setTimeout pendente. Para o escopo desta v1 (MVP, sem fila de retry) isso só
// significa que uma captura isolada pode ocasionalmente não ser enviada — aceitável,
// já que o objetivo é ganho incremental sobre "zero coleta automatizada", não paridade
// com o coletor. Se isso se mostrar um problema real, trocar por chrome.alarms.

/** @type {Map<string, { capturas: Array<object>, timer: number }>} */
const buffers = new Map();

function extractComprasGovId(url) {
  const match = url.match(/\/compras\/([0-9]{10,17})(?:[/?]|$)/) || url.match(/\/chat\/([0-9]{10,17})(?:[/?]|$)/);
  return match ? match[1] : null;
}

async function flush(comprasGovId) {
  const buffer = buffers.get(comprasGovId);
  if (!buffer || buffer.capturas.length === 0) return;

  buffers.delete(comprasGovId);
  console.debug("[ComprasMonitor] enviando lote:", comprasGovId, buffer.capturas.length, "captura(s)");

  const { baseUrl, apiKey } = await chrome.storage.local.get(["baseUrl", "apiKey"]);
  if (!baseUrl || !apiKey) {
    console.debug("[ComprasMonitor] extensão não configurada — baseUrl/apiKey ausentes");
    await chrome.storage.local.set({
      lastError: { message: "Extensão não configurada (base URL / chave de API ausentes).", at: new Date().toISOString() },
    });
    return;
  }

  try {
    const response = await fetch(`${baseUrl.replace(/\/$/, "")}/api/ingest/comprasgov`, {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-Api-Key": apiKey },
      body: JSON.stringify({ comprasGovId, capturas: buffer.capturas }),
    });

    const responseBody = await response.text();
    console.debug("[ComprasMonitor] resposta do backend:", response.status, responseBody);

    if (!response.ok) {
      await chrome.storage.local.set({
        lastError: { message: `HTTP ${response.status} ao enviar captura: ${responseBody}`, at: new Date().toISOString() },
      });
      return;
    }

    await chrome.storage.local.set({ lastSuccess: { comprasGovId, at: new Date().toISOString(), resposta: responseBody } });
  } catch (err) {
    console.debug("[ComprasMonitor] erro de rede ao enviar lote:", err);
    await chrome.storage.local.set({
      lastError: { message: String(err?.message ?? err), at: new Date().toISOString() },
    });
  }
}

chrome.runtime.onMessage.addListener((message) => {
  if (message?.type !== "CAPTURE") return;

  const comprasGovId = extractComprasGovId(message.url);
  if (!comprasGovId) {
    console.debug("[ComprasMonitor] URL capturada mas sem comprasGovId reconhecível:", message.url);
    return;
  }
  console.debug("[ComprasMonitor] captura recebida para certame", comprasGovId, ":", message.url);

  let buffer = buffers.get(comprasGovId);
  if (!buffer) {
    buffer = { capturas: [], timer: 0 };
    buffers.set(comprasGovId, buffer);
  }

  buffer.capturas.push({
    url: message.url,
    httpStatus: message.httpStatus,
    body: message.body,
    capturedAt: message.capturedAt,
  });

  clearTimeout(buffer.timer);
  buffer.timer = setTimeout(() => flush(comprasGovId), DEBOUNCE_MS);
});
