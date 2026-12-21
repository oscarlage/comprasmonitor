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

importScripts("comum.js");

const FLUSH_DELAY_MINUTES = 0.5; // mínimo prático para alarms de curto prazo no MV3
const FLUSH_ALARM_PREFIX = "flush:";

// Capturas do modo diagnóstico (ver page-hook.js/options.html) não pertencem a um certame
// conhecido — vão para uma fila própria, achatada num único lote, nunca misturada com as
// filas por comprasGovId abaixo.
const DIAG_KEY = "pending:diagnostico";
const DIAG_ALARM = FLUSH_ALARM_PREFIX + "diagnostico";
const DIAG_MAX_PENDENTES = 300; // limite local — ferramenta de mapeamento, não storage geral

// Listagem "minhas participações" (descoberta de processos vinculados à empresa via login
// gov.br — mapeada em docs/descoberta-processos-empresa.md) — endpoint conhecido desde
// 21/09/2026, tem fila e destino próprios, nunca passa pelo diagnóstico.
const PARTICIPACOES_KEY = "pending:participacoes";
const PARTICIPACOES_ALARM = FLUSH_ALARM_PREFIX + "participacoes";
const PARTICIPACOES_URL_PATTERN = /\/compras\/participacoes(?:[/?]|$)/;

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

/** Resolve true quando a captura está gravada no storage. */
function enqueue(comprasGovId, captura) {
  const gravacao = writeChain.then(async () => {
    const key = pendingKey(comprasGovId);
    const stored = await chrome.storage.local.get(key);
    const capturas = stored[key] || [];
    capturas.push(captura);
    await chrome.storage.local.set({ [key]: capturas });
    await chrome.alarms.create(FLUSH_ALARM_PREFIX + comprasGovId, { delayInMinutes: FLUSH_DELAY_MINUTES });
    return true;
  }).catch((err) => {
    console.debug("[ComprasMonitor] falha ao enfileirar captura:", err);
    return false;
  });
  writeChain = gravacao;
  return gravacao;
}

// Retira o lote da fila dentro da mesma cadeia de escritas do enqueue — fora dela, uma
// captura chegando entre o "get" e o "remove" seria apagada sem envio.
function retirarLote(comprasGovId) {
  const key = pendingKey(comprasGovId);
  const retirada = writeChain.then(async () => {
    const stored = await chrome.storage.local.get(key);
    await chrome.storage.local.remove(key);
    return stored[key] || [];
  });
  writeChain = retirada.then(() => {}, () => {});
  return retirada;
}

// Falha passageira (rede, ComprasMonitor reiniciando no deploy): o painel já disse ao usuário
// "pode seguir", então o lote volta para a fila e é reenviado mais tarde.
const REENVIO_DELAY_MINUTES = 5;
const MAX_PENDENTES_CERTAME = 500;

function devolverLote(comprasGovId, lote) {
  const key = pendingKey(comprasGovId);
  writeChain = writeChain
    .then(async () => {
      const stored = await chrome.storage.local.get(key);
      const capturas = [...lote, ...(stored[key] || [])].slice(-MAX_PENDENTES_CERTAME);
      await chrome.storage.local.set({ [key]: capturas });
      await chrome.alarms.create(FLUSH_ALARM_PREFIX + comprasGovId, { delayInMinutes: REENVIO_DELAY_MINUTES });
    })
    .catch((err) => console.debug("[ComprasMonitor] falha ao devolver lote à fila:", err));
  return writeChain;
}

async function registrarErro(comprasGovId, message) {
  await chrome.storage.local.set({ lastError: { message, at: new Date().toISOString() } });
  await avisarAbas(comprasGovId, { type: "ENVIO", comprasGovId, erro: message });
}

async function flush(comprasGovId) {
  const capturas = await retirarLote(comprasGovId);
  if (capturas.length === 0) return;

  console.debug("[ComprasMonitor] enviando lote:", comprasGovId, capturas.length, "captura(s)");

  const { baseUrl, apiKey } = await chrome.storage.local.get(["baseUrl", "apiKey"]);
  if (!baseUrl || !apiKey) {
    console.debug("[ComprasMonitor] extensão não configurada — baseUrl/apiKey ausentes");
    await registrarErro(comprasGovId, "Extensão não configurada (base URL / chave de API ausentes).");
    return;
  }

  let response, responseBody;
  try {
    response = await fetch(`${baseUrl.replace(/\/$/, "")}/api/ingest/comprasgov`, {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-Api-Key": apiKey },
      body: JSON.stringify({ comprasGovId, capturas }),
    });
    responseBody = await response.text();
  } catch (err) {
    console.debug("[ComprasMonitor] erro de rede ao enviar lote:", err);
    await devolverLote(comprasGovId, capturas);
    await registrarErro(comprasGovId, `Falha de rede no envio, nova tentativa em ${REENVIO_DELAY_MINUTES} min: ${err?.message ?? err}`);
    return;
  }

  console.debug("[ComprasMonitor] resposta do backend:", response.status, responseBody);

  if (!response.ok) {
    // 500 não é reenviado: costuma ser conteúdo que o parser rejeita, e falharia para sempre.
    if ([429, 502, 503, 504].includes(response.status)) {
      await devolverLote(comprasGovId, capturas);
      await registrarErro(comprasGovId, `ComprasMonitor indisponível (HTTP ${response.status}), nova tentativa em ${REENVIO_DELAY_MINUTES} min.`);
    } else {
      await registrarErro(comprasGovId, `Envio recusado, captura não gravada (HTTP ${response.status}): ${responseBody.slice(0, 200)}`);
    }
    return;
  }

  await chrome.storage.local.set({ lastSuccess: { comprasGovId, at: new Date().toISOString(), resposta: responseBody } });
  await avisarAbas(comprasGovId, { type: "ENVIO", comprasGovId });
}

// Painel (painel.js) das abas do portal que mostram este certame.
async function avisarAbas(comprasGovId, mensagem) {
  const abas = await chrome.tabs.query({ url: "https://cnetmobile.estaleiro.serpro.gov.br/*" });
  for (const aba of abas) {
    if (ComprasMonitorComum.lerPagina(aba.url)?.comprasGovId === comprasGovId)
      chrome.tabs.sendMessage(aba.id, mensagem, { frameId: 0 }).catch(() => {});
  }
}

async function buscarCobertura(comprasGovId) {
  const { baseUrl, apiKey } = await chrome.storage.local.get(["baseUrl", "apiKey"]);
  if (!baseUrl || !apiKey) return { erro: "Configure a URL e a chave de API nas opções da extensão." };
  try {
    const response = await fetch(`${baseUrl.replace(/\/$/, "")}/api/ingest/comprasgov/cobertura/${encodeURIComponent(comprasGovId)}`, {
      headers: { "X-Api-Key": apiKey },
    });
    if (response.status === 404) return { erro: "Certame não cadastrado no ComprasMonitor — nada desta página será gravado." };
    if (!response.ok) return { erro: `Não foi possível consultar o que falta (HTTP ${response.status}).` };
    const cobertura = await response.json();
    // Extensão instalada antes de o servidor ser atualizado: não dizer que "não falta nada".
    if (!Array.isArray(cobertura.chatLacunas)) return { erro: "Atualize o ComprasMonitor para ver o que falta." };
    return { cobertura };
  } catch (err) {
    return { erro: `Erro ao consultar o que falta: ${err?.message ?? err}` };
  }
}

// Resposta a UM clique do usuário (painel ou popup): leva a aba a UM item. Nunca é chamado por
// alarme nem encadeado — a extensão não percorre os itens sozinha.
async function abrirProximo({ comprasGovId, itemAtual, tabId }) {
  // Envia antes o que está na fila, senão o item recém-capturado ainda constaria como pendente.
  await flush(comprasGovId);
  const { erro, cobertura } = await buscarCobertura(comprasGovId);
  if (erro) return { erro };
  const item = ComprasMonitorComum.proximoPendente(cobertura.itensPendentes, itemAtual ?? null);
  if (!item) return { item: null, aviso: ComprasMonitorComum.avisoListaItens(cobertura) };
  const url = ComprasMonitorComum.portalItemUrl(comprasGovId, item.numero);
  if (tabId) await chrome.tabs.update(tabId, { url });
  else await chrome.tabs.create({ url });
  return { item: item.numero };
}

// Par genérico usado pelas duas filas "achatadas" (sem comprasGovId): diagnóstico e
// participações. Cada uma tem sua própria storage key, alarme e endpoint — nunca misturadas.
function enqueueFlat(storageKey, alarmName, captura, maxPendentes) {
  writeChain = writeChain
    .then(async () => {
      const stored = await chrome.storage.local.get(storageKey);
      const capturas = stored[storageKey] || [];
      capturas.push(captura);
      // Descarta as mais antigas em vez de crescer sem limite.
      while (capturas.length > maxPendentes) capturas.shift();
      await chrome.storage.local.set({ [storageKey]: capturas });
      await chrome.alarms.create(alarmName, { delayInMinutes: FLUSH_DELAY_MINUTES });
    })
    .catch((err) => console.debug(`[ComprasMonitor] falha ao enfileirar captura (${storageKey}):`, err));
  return writeChain;
}

async function flushFlat(storageKey, endpointPath, logLabel) {
  const stored = await chrome.storage.local.get(storageKey);
  const capturas = stored[storageKey];
  if (!capturas || capturas.length === 0) return;
  await chrome.storage.local.remove(storageKey);

  console.debug(`[ComprasMonitor] enviando lote (${logLabel}):`, capturas.length, "captura(s)");

  const { baseUrl, apiKey } = await chrome.storage.local.get(["baseUrl", "apiKey"]);
  if (!baseUrl || !apiKey) return;

  try {
    const response = await fetch(`${baseUrl.replace(/\/$/, "")}${endpointPath}`, {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-Api-Key": apiKey },
      body: JSON.stringify({ capturas }),
    });
    console.debug(`[ComprasMonitor] resposta do backend (${logLabel}):`, response.status, await response.text());
  } catch (err) {
    console.debug(`[ComprasMonitor] erro de rede ao enviar lote (${logLabel}):`, err);
  }
}

chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  if (message?.type === "COBERTURA" || message?.type === "PROXIMO") {
    const resposta = message.type === "COBERTURA"
      ? buscarCobertura(message.comprasGovId)
      : abrirProximo({ ...message, tabId: "tabId" in message ? message.tabId : sender.tab?.id });
    resposta.then(sendResponse, (err) => sendResponse({ erro: String(err?.message ?? err) }));
    return true; // resposta assíncrona
  }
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
    }).then((gravada) => {
      // Só depois de gravada no storage: a partir daqui sair da página não perde a captura.
      const descricao = ComprasMonitorComum.descreverCaptura(message.url);
      const temDados = message.httpStatus >= 200 && message.httpStatus < 300 && message.httpStatus !== 204;
      if (gravada && temDados && descricao && sender.tab?.id)
        chrome.tabs.sendMessage(sender.tab.id, { type: "CAPTURADO", comprasGovId, descricao }, { frameId: 0 }).catch(() => {});
    });
    return;
  }

  if (PARTICIPACOES_URL_PATTERN.test(message.url)) {
    console.debug("[ComprasMonitor] captura da listagem de participações:", message.url);
    enqueueFlat(PARTICIPACOES_KEY, PARTICIPACOES_ALARM, {
      url: message.url,
      httpStatus: message.httpStatus,
      body: message.body,
      capturedAt: message.capturedAt,
    }, DIAG_MAX_PENDENTES);
    return;
  }

  console.debug("[ComprasMonitor] captura sem comprasGovId reconhecível, indo para diagnóstico:", message.url);
  enqueueFlat(DIAG_KEY, DIAG_ALARM, {
    url: message.url,
    httpStatus: message.httpStatus,
    body: message.body,
    capturedAt: message.capturedAt,
  }, DIAG_MAX_PENDENTES);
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
    flushFlat(DIAG_KEY, "/api/ingest/comprasgov/diagnostico", "diagnóstico");
    return;
  }
  if (alarm.name === PARTICIPACOES_ALARM) {
    flushFlat(PARTICIPACOES_KEY, "/api/ingest/comprasgov/participacoes", "participações");
    return;
  }
  if (alarm.name.startsWith(FLUSH_ALARM_PREFIX)) {
    flush(alarm.name.slice(FLUSH_ALARM_PREFIX.length));
  }
});
chrome.runtime.onStartup.addListener(atualizarBadge);
chrome.runtime.onInstalled.addListener(atualizarBadge);
