// Registro do service worker (PWA/app Android) e inscrição do aparelho no canal Push.
// O botão #cm-push-ativar fica em Usuarios/MeusCanais; a permissão de notificação exige gesto do
// usuário, então a inscrição só acontece no clique. Ver PushEndpoint.cs.
(() => {
  "use strict";

  if (!("serviceWorker" in navigator)) return;
  const registro = navigator.serviceWorker.register("/sw.js");

  const ativarBtn = document.getElementById("cm-push-ativar");
  const desativarBtn = document.getElementById("cm-push-desativar");
  const statusEl = document.getElementById("cm-push-status");
  if (!ativarBtn) return;

  const status = (texto) => { if (statusEl) statusEl.textContent = texto; };

  if (!("PushManager" in window) || !("Notification" in window)) {
    status("Este navegador não suporta notificações push.");
    ativarBtn.disabled = true;
    return;
  }

  function chaveParaBytes(base64url) {
    const b64 = (base64url + "=".repeat((4 - (base64url.length % 4)) % 4)).replace(/-/g, "+").replace(/_/g, "/");
    return Uint8Array.from(atob(b64), (c) => c.charCodeAt(0));
  }

  async function enviar(url, inscricao) {
    const json = inscricao.toJSON();
    const resp = await fetch(url, {
      method: "POST",
      credentials: "include",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ endpoint: json.endpoint, p256dh: json.keys?.p256dh, auth: json.keys?.auth }),
    });
    if (!resp.ok) throw new Error(`HTTP ${resp.status}`);
  }

  async function atualizarTela() {
    const reg = await registro;
    const inscricao = await reg.pushManager.getSubscription();
    const ativo = inscricao && Notification.permission === "granted";
    ativarBtn.hidden = !!ativo;
    if (desativarBtn) desativarBtn.hidden = !ativo;
    if (Notification.permission === "denied") status("Notificações bloqueadas neste aparelho — libere nas configurações do app/navegador.");
    else status(ativo ? "Este aparelho recebe os alertas." : "Este aparelho ainda não recebe alertas.");
    // Mantém o servidor em dia se o navegador renovou a inscrição por conta própria.
    if (ativo) enviar("/api/push/inscrever", inscricao).catch(() => {});
  }

  ativarBtn.addEventListener("click", async () => {
    try {
      const permissao = await Notification.requestPermission();
      if (permissao !== "granted") { await atualizarTela(); return; }
      const resp = await fetch("/api/push/chave-publica", { credentials: "include" });
      if (!resp.ok) { status("Push ainda não configurado no servidor."); return; }
      const { chave } = await resp.json();
      const reg = await registro;
      const inscricao = await reg.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: chaveParaBytes(chave) });
      await enviar("/api/push/inscrever", inscricao);
      await atualizarTela();
    } catch (e) {
      status(`Não foi possível ativar: ${e.message}`);
    }
  });

  desativarBtn?.addEventListener("click", async () => {
    const reg = await registro;
    const inscricao = await reg.pushManager.getSubscription();
    if (inscricao) {
      await enviar("/api/push/cancelar", inscricao).catch(() => {});
      await inscricao.unsubscribe();
    }
    await atualizarTela();
  });

  atualizarTela();
})();
