// Roda no mundo MAIN da página (mesmo contexto JS da SPA do Compras.gov.br).
// Único objetivo: observar as respostas que a própria SPA já recebeu de chamadas
// legitimamente autenticadas (token captcha emitido pelo fluxo real do portal) e
// repassá-las para a extensão. NUNCA dispara requisição própria, nunca altera o que a
// SPA recebe (view-only tee) — ver COMPRASGOV_API_MAPEADA.md §7 e ADENDO 3: esta extensão
// existe justamente para não precisar automatizar nada.
(() => {
  const MARKER = "comprasmonitor-ext";

  // Prefiltro barato só para não gerar ruído (analytics, assets etc.) — a classificação
  // real de qual endpoint é qual acontece no backend (ComprasGovIngestion.ClassifyUrl).
  const RELEVANT_SUBSTRINGS = ["comprasnet-fase-externa", "comprasnet-mensagem"];

  function isRelevant(url) {
    return RELEVANT_SUBSTRINGS.some((s) => url.includes(s));
  }

  function relay(url, httpStatus, body) {
    try {
      console.debug("[ComprasMonitor] captura relevante:", httpStatus, url);
      window.postMessage(
        {
          source: MARKER,
          url,
          httpStatus,
          body,
          capturedAt: new Date().toISOString(),
        },
        window.location.origin
      );
    } catch (err) {
      console.debug("[ComprasMonitor] falha ao repassar captura:", err);
    }
  }

  const originalFetch = window.fetch;
  window.fetch = async function (...args) {
    const response = await originalFetch.apply(this, args);

    try {
      const url = typeof args[0] === "string" ? args[0] : args[0]?.url ?? "";
      if (isRelevant(url)) {
        // Clona a Response antes de repassar a original intacta — a SPA recebe
        // exatamente o que receberia sem a extensão.
        const clone = response.clone();
        clone
          .text()
          .then((body) => relay(url, response.status, body))
          .catch(() => {});
      }
    } catch {
      // Observação passiva — qualquer erro aqui não deve afetar a SPA.
    }

    return response;
  };

  const OriginalXhrOpen = XMLHttpRequest.prototype.open;
  const OriginalXhrSend = XMLHttpRequest.prototype.send;

  XMLHttpRequest.prototype.open = function (method, url, ...rest) {
    this.__comprasmonitor_url = url;
    return OriginalXhrOpen.call(this, method, url, ...rest);
  };

  XMLHttpRequest.prototype.send = function (...args) {
    const url = this.__comprasmonitor_url || "";
    if (isRelevant(url)) {
      this.addEventListener("loadend", () => {
        try {
          relay(url, this.status, this.responseText);
        } catch {
          // idem — observação passiva, nunca interfere no XHR real.
        }
      });
    }
    return OriginalXhrSend.apply(this, args);
  };
})();
