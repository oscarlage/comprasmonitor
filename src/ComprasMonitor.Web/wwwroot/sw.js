// Service worker do app Android (PWA/TWA). Servido na raiz para valer para o site todo.
// Só cuida de notificações Web Push (ver PushEntregaBackgroundService.cs) — sem cache offline de
// páginas: dado de oportunidade velho na tela engana mais do que ajuda.
"use strict";

self.addEventListener("install", () => self.skipWaiting());
self.addEventListener("activate", (event) => event.waitUntil(self.clients.claim()));

// O Chrome exige um handler de fetch para oferecer "instalar app"; passa tudo direto para a rede.
self.addEventListener("fetch", () => {});

self.addEventListener("push", (event) => {
  let dados = {};
  try {
    dados = event.data ? event.data.json() : {};
  } catch {
    dados = { titulo: "ComprasMonitor", corpo: event.data ? event.data.text() : "" };
  }

  event.waitUntil(
    self.registration.showNotification(dados.titulo || "ComprasMonitor", {
      body: dados.corpo || "",
      icon: "/icons/icon-192.png",
      badge: "/icons/badge-96.png",
      tag: dados.tag || undefined,
      data: { link: dados.link || "/Oportunidades/Fortes", deliveryId: dados.deliveryId },
    })
  );
});

self.addEventListener("notificationclick", (event) => {
  event.notification.close();
  const { link, deliveryId } = event.notification.data || {};
  const url = new URL(link || "/Oportunidades/Fortes", self.location.origin).href;

  event.waitUntil((async () => {
    // Abrir a notificação = ciente (mesmo efeito do botão Reconhecer na tela).
    if (deliveryId) {
      fetch(`/api/alertas/${deliveryId}/reconhecer`, { method: "POST", credentials: "include" }).catch(() => {});
    }
    const janelas = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
    for (const janela of janelas) {
      if ("navigate" in janela) {
        await janela.focus();
        return janela.navigate(url);
      }
    }
    return self.clients.openWindow(url);
  })());
});
