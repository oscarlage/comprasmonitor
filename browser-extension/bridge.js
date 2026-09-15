// Mundo isolado (padrão) — única peça com acesso a chrome.runtime. Recebe as capturas
// que page-hook.js observou no mundo MAIN da página e repassa ao background.
(() => {
  const MARKER = "comprasmonitor-ext";

  window.addEventListener("message", (event) => {
    if (event.source !== window) return;
    if (!event.data || event.data.source !== MARKER) return;

    const { url, httpStatus, body, capturedAt } = event.data;
    try {
      chrome.runtime.sendMessage({ type: "CAPTURE", url, httpStatus, body, capturedAt });
      console.debug("[ComprasMonitor] repassada ao background:", url);
    } catch (err) {
      // Contexto da extensão pode ter sido invalidado (ex.: extensão recarregada) —
      // não há nada a fazer além de descartar esta captura.
      console.debug("[ComprasMonitor] contexto da extensão inválido, captura descartada:", err);
    }
  });
})();
