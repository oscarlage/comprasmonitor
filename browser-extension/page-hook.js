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

  // Modo diagnóstico (opt-in, via options.html — ver bridge.js): quando ligado, amplia a
  // observação para qualquer chamada de API que pareça ser do próprio Compras.gov, ainda que
  // não mapeada nos classificadores conhecidos. Objetivo: mapear endpoints novos (ex.: a
  // listagem de processos vinculados à empresa, hoje inexistente em COMPRASGOV_API_MAPEADA.md)
  // a partir da navegação normal do usuário já logado via gov.br — nunca dispara requisição
  // própria, só observa o que a SPA já recebeu (mesmo princípio do modo padrão).
  let diagnosticMode = false;
  const ASSET_EXTENSIONS = /\.(js|css|map|png|jpg|jpeg|svg|gif|ico|woff2?|ttf|eot)(\?|$)/i;

  window.addEventListener("message", (event) => {
    if (event.source !== window) return;
    if (!event.data || event.data.source !== MARKER || event.data.type !== "CONFIG") return;
    diagnosticMode = !!event.data.diagnosticMode;
  });

  function relevance(url) {
    if (RELEVANT_SUBSTRINGS.some((s) => url.includes(s))) return "conhecida";
    if (diagnosticMode && (url.includes("/comprasnet-") || /\/v[12]\//.test(url)) && !ASSET_EXTENSIONS.test(url))
      return "diagnostico";
    return null;
  }

  function relay(url, httpStatus, body, tipo) {
    try {
      console.debug("[ComprasMonitor] captura", tipo, ":", httpStatus, url);
      window.postMessage(
        {
          source: MARKER,
          type: "CAPTURE",
          url,
          httpStatus,
          body,
          diagnostic: tipo === "diagnostico",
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
      const tipo = relevance(url);
      if (tipo) {
        // Clona a Response antes de repassar a original intacta — a SPA recebe
        // exatamente o que receberia sem a extensão.
        const clone = response.clone();
        clone
          .text()
          .then((body) => relay(url, response.status, body, tipo))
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
    const tipo = relevance(url);
    if (tipo) {
      this.addEventListener("loadend", () => {
        try {
          relay(url, this.status, this.responseText, tipo);
        } catch {
          // idem — observação passiva, nunca interfere no XHR real.
        }
      });
    }
    return OriginalXhrSend.apply(this, args);
  };
})();
