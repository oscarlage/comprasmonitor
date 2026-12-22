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

// Serializa só as operações de storage — sem isso, duas capturas quase juntas leriam o mesmo
// estado e uma sobrescreveria a outra. O POST fica de fora: não bloqueia novas capturas.
let writeChain = Promise.resolve();
const RECOVERY_ALARM = "recuperar-filas";
const RETRY_MINUTES = 1;
// Servidor respondeu e recusou (ex.: certame não cadastrado): insistir a cada minuto não
// adianta, mas o lote fica guardado — cadastrado o certame, ele é aceito.
const RECUSA_RETRY_MINUTES = 60;

function serialized(fn) {
  const result = writeChain.then(fn);
  writeChain = result.catch(() => {});
  return result;
}

// Preserva parâmetros de paginação e classificação, nunca os tokens de autenticação.
const safeUrl = ComprasMonitorComum.removerTokens;

async function recordError(message, queue) {
  console.warn("[ComprasMonitor]", queue, message);
  await chrome.storage.local.set({ lastError: { message, queue, at: new Date().toISOString() } });
}

async function ensureAlarm(name, delay = FLUSH_DELAY_MINUTES) {
  if (!(await chrome.alarms.get(name))) await chrome.alarms.create(name, { delayInMinutes: delay });
}

/** Resolve true só quando a captura está gravada no storage. */
async function enqueueQueue(key, alarmName, captura, maxPendentes = Infinity) {
  try {
    await serialized(async () => {
      const stored = await chrome.storage.local.get(key);
      const capturas = stored[key] || [];
      if (capturas.length >= maxPendentes)
        throw new Error("Fila local cheia; nova captura não armazenada. Envie as pendências.");
      capturas.push({ ...captura, url: safeUrl(captura.url) });
      await chrome.storage.local.set({ [key]: capturas });
      // Um reenvio distante (recusa) não pode segurar a captura nova.
      const alarme = await chrome.alarms.get(alarmName);
      if (!alarme || alarme.scheduledTime > Date.now() + FLUSH_DELAY_MINUTES * 60000)
        await chrome.alarms.create(alarmName, { delayInMinutes: FLUSH_DELAY_MINUTES });
    });
    return true;
  } catch (err) {
    await recordError("Falha ao registrar captura: " + String(err?.message ?? err), key);
    return false;
  }
}

function queueTarget(key) {
  if (key === DIAG_KEY) return { endpoint: "/api/ingest/comprasgov/diagnostico" };
  if (key === PARTICIPACOES_KEY) return { endpoint: "/api/ingest/comprasgov/participacoes" };
  const comprasGovId = key.slice("pending:".length);
  return /^\d{10,17}$/.test(comprasGovId) ? { endpoint: "/api/ingest/comprasgov", comprasGovId } : null;
}

// Um envio por fila de cada vez; quem pedir durante o envio aguarda o que está em curso.
const inFlight = new Map();

function flushQueue(key) {
  const target = queueTarget(key);
  if (!target) return Promise.resolve();
  if (!inFlight.has(key)) inFlight.set(key, enviarFila(key, target).finally(() => inFlight.delete(key)));
  return inFlight.get(key);
}

async function enviarFila(key, target) {
  const { comprasGovId } = target;
  let proximoEnvio = FLUSH_DELAY_MINUTES;
  try {
    const stored = await serialized(() => chrome.storage.local.get([key, "baseUrl", "apiKey"]));
    const capturas = stored[key] || [];
    if (!capturas.length) return;
    const { baseUrl, apiKey } = stored;
    if (!baseUrl || !apiKey) throw new Error("Extensão não configurada (URL/chave de API ausentes).");

    console.debug("[ComprasMonitor] enviando lote:", key, capturas.length);
    const response = await fetch(baseUrl.replace(/\/$/, "") + target.endpoint, {
      method: "POST",
      headers: { "Content-Type": "application/json", "X-Api-Key": apiKey },
      body: JSON.stringify({
        ...(comprasGovId ? { comprasGovId } : {}),
        capturas: capturas.map((c) => ({ ...c, url: safeUrl(c.url) })),
      }),
      redirect: "error",
      signal: AbortSignal.timeout(25000),
    });
    console.debug("[ComprasMonitor] resposta HTTP:", key, response.status);
    if (!response.ok) {
      const err = new Error(comprasGovId && response.status === 404
        ? "Certame não cadastrado no ComprasMonitor. Cadastre-o para a captura ser gravada."
        : `HTTP ${response.status} ao enviar captura.`);
      err.recusa = response.status < 502 && response.status !== 429;
      throw err;
    }
    if ((response.headers.get("content-type") || "").includes("text/html"))
      throw new Error("Servidor retornou HTML em vez da resposta da API.");

    // Só depois da confirmação HTTP remove o prefixo enviado. Capturas acrescentadas durante
    // o POST continuam na fila, e uma suspensão do worker no meio não perde nada.
    await serialized(async () => {
      const latest = await chrome.storage.local.get([key, "lastError"]);
      await chrome.storage.local.set({
        [key]: (latest[key] || []).slice(capturas.length),
        lastSuccess: {
          comprasGovId: comprasGovId || key.slice("pending:".length), at: new Date().toISOString(),
          quantidade: capturas.length, httpStatus: response.status,
        },
      });
      if (latest.lastError?.queue === key) await chrome.storage.local.remove("lastError");
    });
    if (comprasGovId) await avisarAbas(comprasGovId, { type: "ENVIO", comprasGovId });
  } catch (err) {
    proximoEnvio = err?.recusa ? RECUSA_RETRY_MINUTES : RETRY_MINUTES;
    const message = String(err?.message ?? err);
    await recordError(message, key);
    if (comprasGovId)
      await avisarAbas(comprasGovId, { type: "ENVIO", comprasGovId, erro: `${message} A captura continua guardada para reenvio.` });
  } finally {
    await serialized(async () => {
      const stored = await chrome.storage.local.get(key);
      if (stored[key]?.length)
        await chrome.alarms.create(FLUSH_ALARM_PREFIX + key.slice("pending:".length), { delayInMinutes: proximoEnvio });
    }).catch((err) => console.warn("[ComprasMonitor] falha ao reagendar:", err?.message));
  }
}

// Garante alarme para lotes deixados por uma interrupção do worker ou do navegador.
async function recoverQueues(sendNow = false) {
  const stored = await chrome.storage.local.get(null);
  const keys = Object.keys(stored).filter((key) => key.startsWith("pending:") && queueTarget(key) && stored[key]?.length);
  for (const key of keys) {
    if (sendNow) await flushQueue(key);
    else await ensureAlarm(FLUSH_ALARM_PREFIX + key.slice("pending:".length));
  }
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
    cobertura.meusItens ??= [];
    return { cobertura, todos: await percorreTodos(comprasGovId) };
  } catch (err) {
    return { erro: `Erro ao consultar o que falta: ${err?.message ?? err}` };
  }
}

// Preferência por certame, só neste navegador: ignorar "meus itens" e percorrer todos.
const chaveTodos = (comprasGovId) => `todosItens:${comprasGovId}`;

async function percorreTodos(comprasGovId) {
  const chave = chaveTodos(comprasGovId);
  return !!(await chrome.storage.local.get(chave))[chave];
}

async function definirTodos({ comprasGovId, todos }) {
  if (todos) await chrome.storage.local.set({ [chaveTodos(comprasGovId)]: true });
  else await chrome.storage.local.remove(chaveTodos(comprasGovId));
  return {};
}

async function salvarMeusItens({ comprasGovId, itens }) {
  const { baseUrl, apiKey } = await chrome.storage.local.get(["baseUrl", "apiKey"]);
  if (!baseUrl || !apiKey) return { erro: "Configure a URL e a chave de API nas opções da extensão." };
  const response = await fetch(`${baseUrl.replace(/\/$/, "")}/api/ingest/comprasgov/meus-itens/${encodeURIComponent(comprasGovId)}`, {
    method: "PUT",
    headers: { "Content-Type": "application/json", "X-Api-Key": apiKey },
    body: JSON.stringify({ itens }),
    redirect: "error",
    signal: AbortSignal.timeout(15000),
  });
  if (response.ok) return {};
  if (response.status === 400) return { erro: "Não entendi os itens. Use como no exemplo: 1-10, 15, 22." };
  if (response.status === 404) return { erro: "Certame não cadastrado no ComprasMonitor." };
  return { erro: `Não foi possível salvar os itens (HTTP ${response.status}).` };
}

// Resposta a UM clique do usuário (painel ou popup): leva a aba a UM item. Nunca é chamado por
// alarme nem encadeado — a extensão não percorre os itens sozinha.
async function abrirProximo({ comprasGovId, itemAtual, naLista, tabId }) {
  // Envia antes o que está na fila, senão o item recém-capturado ainda constaria como pendente.
  await flushQueue(pendingKey(comprasGovId));
  const { erro, cobertura, todos } = await buscarCobertura(comprasGovId);
  if (erro) return { erro };
  const item = ComprasMonitorComum.proximoPendente(cobertura, itemAtual ?? null, todos);
  if (!item && ComprasMonitorComum.soMeus(cobertura, todos)) return { item: null, atualizados: true };
  // Nada a abrir entre os conhecidos, mas a lista está incompleta: o próximo passo é a própria
  // lista. Se a aba já está nela, só o usuário pode expandir os grupos e paginar.
  const listaIncompleta = !item && ComprasMonitorComum.avisoListaItens(cobertura) !== null;
  if (!item && (!listaIncompleta || naLista)) return { item: null, listaIncompleta };
  const url = item ? ComprasMonitorComum.portalItemUrl(comprasGovId, item.numero) : ComprasMonitorComum.portalUrl(comprasGovId);
  if (tabId) await chrome.tabs.update(tabId, { url });
  else await chrome.tabs.create({ url });
  return item ? { item: item.numero } : { item: null, abriuLista: true };
}

chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  const pedido = {
    COBERTURA: () => buscarCobertura(message.comprasGovId),
    PROXIMO: () => abrirProximo({ ...message, tabId: "tabId" in message ? message.tabId : sender.tab?.id }),
    MEUS_ITENS: () => salvarMeusItens(message),
    TODOS: () => definirTodos(message),
  }[message?.type];
  if (pedido) {
    pedido().then(sendResponse, (err) => sendResponse({ erro: String(err?.message ?? err) }));
    return true; // resposta assíncrona
  }
  if (message?.type === "FLUSH_PENDING") {
    recoverQueues(true).then(() => sendResponse({ ok: true }), () => sendResponse({ ok: false }));
    return true;
  }
  if (message?.type !== "CAPTURE" || typeof message.url !== "string" || typeof message.body !== "string") return;

  // Tenta sempre o caminho por certame primeiro, mesmo vindo do prefiltro "conhecida" — uma
  // URL pode bater num dos dois serviços já mapeados (comprasnet-fase-externa/
  // comprasnet-mensagem) sem conter um comprasGovId no formato esperado (ex.: a listagem
  // "/compras/participacoes", sem ID nenhum na URL). Isso já aconteceu e a captura era
  // descartada em silêncio em vez de cair no diagnóstico — nunca descartar aqui: se não dá
  // pra rotear por certame, sempre vai para o diagnóstico (com ou sem o modo diagnóstico
  // ligado, já que só chegou até aqui porque passou pelo prefiltro de relevância do
  // page-hook).
  const { url, httpStatus, body, capturedAt } = message;
  const captura = { url, httpStatus, body, capturedAt };
  const comprasGovId = extractComprasGovId(url);
  const gravacao = comprasGovId
    ? enqueueQueue(pendingKey(comprasGovId), FLUSH_ALARM_PREFIX + comprasGovId, captura)
    : PARTICIPACOES_URL_PATTERN.test(url)
      ? enqueueQueue(PARTICIPACOES_KEY, PARTICIPACOES_ALARM, captura, DIAG_MAX_PENDENTES)
      : enqueueQueue(DIAG_KEY, DIAG_ALARM, captura, DIAG_MAX_PENDENTES);

  gravacao.then((ok) => {
    sendResponse({ ok });
    // Só depois de gravada no storage: a partir daqui sair da página não perde a captura.
    const descricao = ComprasMonitorComum.descreverCaptura(url);
    const temDados = httpStatus >= 200 && httpStatus < 300 && httpStatus !== 204;
    if (ok && comprasGovId && temDados && descricao && sender.tab?.id)
      chrome.tabs.sendMessage(sender.tab.id, { type: "CAPTURADO", comprasGovId, descricao }, { frameId: 0 }).catch(() => {});
  }, () => sendResponse({ ok: false }));
  return true;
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

async function initialize() {
  if (!(await chrome.alarms.get(BADGE_ALARM_NAME))) await chrome.alarms.create(BADGE_ALARM_NAME, { periodInMinutes: 30 });
  if (!(await chrome.alarms.get(RECOVERY_ALARM))) await chrome.alarms.create(RECOVERY_ALARM, { periodInMinutes: 1 });
  await recoverQueues();
}

chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === BADGE_ALARM_NAME) return void atualizarBadge();
  if (alarm.name === RECOVERY_ALARM) return void recoverQueues().catch(console.warn);
  if (alarm.name.startsWith(FLUSH_ALARM_PREFIX))
    void flushQueue("pending:" + alarm.name.slice(FLUSH_ALARM_PREFIX.length)).catch(console.warn);
});
chrome.runtime.onStartup.addListener(() => void atualizarBadge());
chrome.runtime.onInstalled.addListener(() => void atualizarBadge());
// Roda a cada partida do worker (inclui instalação e abertura do navegador).
void initialize().catch(console.warn);
