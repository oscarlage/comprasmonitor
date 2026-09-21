// Service worker — único lugar da extensão que fala com o backend do ComprasMonitor.
// Persiste as capturas pendentes em chrome.storage.local (nunca em memória) e agenda o
// envio via chrome.alarms (nunca setTimeout): um service worker MV3 pode ser suspenso pelo
// Chrome a qualquer momento — inclusive com um setTimeout pendente ainda não disparado —
// e isso perdia capturas silenciosamente sempre que o usuário fechava a página logo após
// abri-la (confirmado em produção: page-hook.js e bridge.js repassavam a captura de
// "responsavel-operacao-compra" certinho, mas ela nunca chegava ao backend). chrome.alarms
// é agendado pelo navegador, fora do processo do service worker, e sobrevive à suspensão;
// e como o worker pode reiniciar do zero antes do alarme disparar, os dados da captura em
// si também precisam estar em storage, nunca só numa variável em memória.

const FLUSH_DELAY_MINUTES = 0.5; // mínimo prático para alarms de curto prazo no MV3
const FLUSH_ALARM_PREFIX = "flush:";

// Capturas do modo diagnóstico (ver page-hook.js/options.html) não pertencem a um certame
// conhecido — vão para uma fila própria, achatada num único lote, nunca misturada com as
// filas por comprasGovId abaixo.
const DIAG_KEY = "pending:diagnostico";
const DIAG_ALARM = FLUSH_ALARM_PREFIX + "diagnostico";
const DIAG_MAX_PENDENTES = 300; // limite local — ferramenta de mapeamento, não storage geral

function pendingKey(comprasGovId) {
  return `pending:${comprasGovId}`;
}

function extractComprasGovId(url) {
  const match = url.match(/\/compras\/([0-9]{10,17})(?:[/?]|$)/) || url.match(/\/chat\/([0-9]{10,17})(?:[/?]|$)/);
  return match ? match[1] : null;
}

// Serializa as escritas em chrome.storage.local dentro desta instância do service worker
// — sem isso, duas capturas chegando quase juntas (comum: itens + detalhamento +
// informativos no carregamento de uma página) fariam um "get" ler o mesmo estado antes do
// outro "set" gravar, e uma sobrescreveria a outra.
let writeChain = Promise.resolve();

function enqueue(comprasGovId, captura) {
  writeChain = writeChain
    .then(async () => {
      const key = pendingKey(comprasGovId);
      const stored = await chrome.storage.local.get(key);
      const capturas = stored[key] || [];
      capturas.push(captura);
      await chrome.storage.local.set({ [key]: capturas });
      await chrome.alarms.create(FLUSH_ALARM_PREFIX + comprasGovId, { delayInMinutes: FLUSH_DELAY_MINUTES });
    })
    .catch((err) => console.debug("[ComprasMonitor] falha ao enfileirar captura:", err));
  return writeChain;
}

async function flush(comprasGovId) {
  const key = pendingKey(comprasGovId);
  const stored = await chrome.storage.local.get(key);
  const capturas = stored[key];
  if (!capturas || capturas.length === 0) return;
  await chrome.storage.local.remove(key);

  console.debug("[ComprasMonitor] enviando lote:", comprasGovId, capturas.length, "captura(s)");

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
      body: JSON.stringify({ comprasGovId, capturas }),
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

function enqueueDiagnostico(captura) {
  writeChain = writeChain
    .then(async () => {
      const stored = await chrome.storage.local.get(DIAG_KEY);
      const capturas = stored[DIAG_KEY] || [];
      capturas.push(captura);
      // Descarta as mais antigas em vez de crescer sem limite — ferramenta de mapeamento
      // temporária (ver DiagnosticCaptureEndpoint.MaxCapturasPorEmpresa, mesmo espírito).
      while (capturas.length > DIAG_MAX_PENDENTES) capturas.shift();
      await chrome.storage.local.set({ [DIAG_KEY]: capturas });
      await chrome.alarms.create(DIAG_ALARM, { delayInMinutes: FLUSH_DELAY_MINUTES });
    })
    .catch((err) => console.debug("[ComprasMonitor] falha ao enfileirar captura de diagnóstico:", err));
  return writeChain;
}

async function flushDiagnostico() {
  const stored = await chrome.storage.local.get(DIAG_KEY);
  const capturas = stored[DIAG_KEY];
  if (!capturas || capturas.length === 0) return;
  await chrome.storage.local.remove(DIAG_KEY);

  console.debug("[ComprasMonitor] enviando lote de diagnóstico:", capturas.length, "captura(s)");

  const { baseUrl, apiKey } = await chrome.storage.local.get(["baseUrl", "apiKey"]);
  if (!baseUrl || !apiKey) return;

  try {
    const response = await fetch(`${baseUrl.replace(/\/$/, "")}/api/ingest/comprasgov/diagnostico`, {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-Api-Key": apiKey },
      body: JSON.stringify({ capturas }),
    });
    console.debug("[ComprasMonitor] resposta do backend (diagnóstico):", response.status, await response.text());
  } catch (err) {
    console.debug("[ComprasMonitor] erro de rede ao enviar lote de diagnóstico:", err);
  }
}

chrome.runtime.onMessage.addListener((message) => {
  if (message?.type !== "CAPTURE") return;

  // Tenta sempre o caminho por certame primeiro, mesmo vindo do prefiltro "conhecida" — uma
  // URL pode bater num dos dois serviços já mapeados (comprasnet-fase-externa/
  // comprasnet-mensagem) sem conter um comprasGovId no formato esperado (ex.: a listagem
  // "/compras/participacoes", sem ID nenhum na URL). Isso já aconteceu e a captura era
  // descartada em silêncio em vez de cair no diagnóstico — nunca descartar aqui: se não dá
  // pra rotear por certame, sempre vai para o diagnóstico (com ou sem o modo diagnóstico
  // ligado, já que só chegou até aqui porque passou pelo prefiltro de relevância do
  // page-hook).
  const comprasGovId = extractComprasGovId(message.url);
  if (comprasGovId) {
    console.debug("[ComprasMonitor] captura recebida para certame", comprasGovId, ":", message.url);
    enqueue(comprasGovId, {
      url: message.url,
      httpStatus: message.httpStatus,
      body: message.body,
      capturedAt: message.capturedAt,
    });
    return;
  }

  console.debug("[ComprasMonitor] captura sem comprasGovId reconhecível, indo para diagnóstico:", message.url);
  enqueueDiagnostico({
    url: message.url,
    httpStatus: message.httpStatus,
    body: message.body,
    capturedAt: message.capturedAt,
  });
});

// Badge com a contagem de certames desatualizados (>2 dias sem captura, ou nunca
// capturados) — só consulta o backend do ComprasMonitor, nunca o portal. chrome.alarms é
// usado em vez de setInterval porque sobrevive à suspensão do service worker.
const STALE_DAYS = 2;
const BADGE_ALARM_NAME = "atualizar-badge";

async function atualizarBadge() {
  const { baseUrl, apiKey } = await chrome.storage.local.get(["baseUrl", "apiKey"]);
  if (!baseUrl || !apiKey) return;

  try {
    const response = await fetch(`${baseUrl.replace(/\/$/, "")}/api/ingest/comprasgov/fila`, {
      headers: { "X-Api-Key": apiKey },
    });
    if (!response.ok) return;

    const fila = await response.json();
    const limiar = Date.now() - STALE_DAYS * 24 * 60 * 60 * 1000;
    const desatualizados = fila.filter((item) => !item.lastSyncAt || new Date(item.lastSyncAt).getTime() < limiar).length;

    await chrome.action.setBadgeText({ text: desatualizados > 0 ? String(desatualizados) : "" });
    await chrome.action.setBadgeBackgroundColor({ color: "#c0392b" });
  } catch (err) {
    console.debug("[ComprasMonitor] falha ao atualizar badge:", err);
  }
}

chrome.alarms.create(BADGE_ALARM_NAME, { periodInMinutes: 30 });
chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === BADGE_ALARM_NAME) {
    atualizarBadge();
    return;
  }
  if (alarm.name === DIAG_ALARM) {
    flushDiagnostico();
    return;
  }
  if (alarm.name.startsWith(FLUSH_ALARM_PREFIX)) {
    flush(alarm.name.slice(FLUSH_ALARM_PREFIX.length));
  }
});
chrome.runtime.onStartup.addListener(atualizarBadge);
chrome.runtime.onInstalled.addListener(atualizarBadge);
