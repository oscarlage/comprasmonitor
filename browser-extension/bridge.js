// Mundo isolado (padrão) — única peça com acesso a chrome.runtime/chrome.storage. Recebe as
// capturas que page-hook.js observou no mundo MAIN da página e repassa ao background; também
// repassa o estado do "modo diagnóstico" (options.html) para page-hook.js, que roda num mundo
// sem acesso a chrome.storage.
(() => {
  const MARKER = "comprasmonitor-ext";

  window.addEventListener("message", (event) => {
    if (event.source !== window) return;
    if (!event.data || event.data.source !== MARKER || event.data.type !== "CAPTURE") return;

    const { url, httpStatus, body, diagnostic, capturedAt } = event.data;
    try {
      chrome.runtime.sendMessage({ type: "CAPTURE", url, httpStatus, body, diagnostic, capturedAt })
        .then((result) => {
          if (!result?.ok) console.warn("[ComprasMonitor] captura não confirmada no armazenamento local");
        })
        .catch(() => console.warn("[ComprasMonitor] não foi possível comunicar com a extensão; recarregue a página."));
    } catch (err) {
      // Contexto da extensão pode ter sido invalidado (ex.: extensão recarregada) —
      // não há nada a fazer além de descartar esta captura.
      console.debug("[ComprasMonitor] contexto da extensão inválido, captura descartada:", err);
    }
  });

  function pushDiagnosticMode(diagnosticMode) {
    window.postMessage({ source: MARKER, type: "CONFIG", diagnosticMode: !!diagnosticMode }, window.location.origin);
  }

  chrome.storage.local.get("diagnosticMode").then((v) => pushDiagnosticMode(v.diagnosticMode)).catch(() => {});
  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === "local" && "diagnosticMode" in changes) pushDiagnosticMode(changes.diagnosticMode.newValue);
  });
})();
