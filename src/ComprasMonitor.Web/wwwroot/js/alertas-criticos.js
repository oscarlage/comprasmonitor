// Alerta crítico em tempo real (polling do canal Sistema — ver AlertasEndpoint.cs).
// Som sintetizado via Web Audio API (sem arquivo de áudio); navegadores exigem um gesto do
// usuário antes de tocar áudio, por isso o botão "Ativar alertas sonoros" existe.
(() => {
  "use strict";

  const overlay = document.getElementById("cm-alerta-critico-overlay");
  if (!overlay) return;

  const tituloEl = document.getElementById("cm-alerta-titulo");
  const corpoEl = document.getElementById("cm-alerta-corpo");
  const abrirEl = document.getElementById("cm-alerta-abrir-processo");
  const reconhecerBtn = document.getElementById("cm-alerta-reconhecer");
  const ativarBtn = document.getElementById("cm-ativar-alertas");

  const AUDIO_KEY = "cm-alertas-audio-ativado";
  const POLL_MS = 5000;
  const BEEP_REPEAT_MS = 4000;

  let audioCtx = null;
  let beepInterval = null;
  let atual = null;

  function audioAtivado() {
    try {
      return localStorage.getItem(AUDIO_KEY) === "1";
    } catch {
      return false;
    }
  }

  function beep() {
    try {
      audioCtx ??= new (window.AudioContext || window.webkitAudioContext)();
      const osc = audioCtx.createOscillator();
      const gain = audioCtx.createGain();
      osc.type = "square";
      osc.frequency.value = 880;
      gain.gain.value = 0.15;
      osc.connect(gain).connect(audioCtx.destination);
      osc.start();
      osc.stop(audioCtx.currentTime + 0.3);
    } catch {
      // Autoplay bloqueado ou API indisponível — segue só com o alerta visual.
    }
  }

  if (!audioAtivado() && ativarBtn) {
    ativarBtn.hidden = false;
    ativarBtn.addEventListener("click", () => {
      beep();
      try {
        localStorage.setItem(AUDIO_KEY, "1");
      } catch {
        /* localStorage indisponível — som só nesta visita */
      }
      ativarBtn.hidden = true;
    });
  }

  function mostrarAlerta(item) {
    atual = item;
    tituloEl.textContent = item.titulo;
    corpoEl.textContent = item.corpo;
    abrirEl.hidden = !item.link;
    abrirEl.href = item.link ?? "#";
    abrirEl.textContent = item.linkTexto ?? "";
    overlay.hidden = false;

    if (audioAtivado()) {
      beep();
      clearInterval(beepInterval);
      beepInterval = setInterval(beep, BEEP_REPEAT_MS);
    }
  }

  function esconderAlerta() {
    overlay.hidden = true;
    clearInterval(beepInterval);
    atual = null;
  }

  reconhecerBtn.addEventListener("click", async () => {
    if (!atual) return;
    reconhecerBtn.disabled = true;
    try {
      await fetch(`/api/alertas/${atual.deliveryId}/reconhecer`, { method: "POST" });
    } catch {
      // Falha de rede — o próximo ciclo de polling mostra de novo se ainda pendente.
    } finally {
      reconhecerBtn.disabled = false;
      esconderAlerta();
    }
  });

  async function verificar() {
    try {
      const resp = await fetch("/api/alertas/pendentes");
      if (!resp.ok) return;
      const pendentes = await resp.json();

      if (pendentes.length === 0) {
        if (!overlay.hidden) esconderAlerta();
        return;
      }

      if (!atual || !pendentes.some((p) => p.deliveryId === atual.deliveryId)) {
        mostrarAlerta(pendentes[0]);
      }
    } catch {
      // Falha de rede — tenta de novo no próximo ciclo.
    }
  }

  verificar();
  setInterval(verificar, POLL_MS);
})();
