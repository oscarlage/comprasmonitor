(() => {
  "use strict";

  // ---- Colapso da sidebar (desktop), persistido em localStorage ----
  const STORAGE_KEY = "cm-sidebar-collapsed";
  const toggle = document.getElementById("cm-sidebar-toggle");

  if (localStorage.getItem(STORAGE_KEY) === "1") {
    document.body.classList.add("cm-sidebar-collapsed");
  }

  toggle?.addEventListener("click", () => {
    const collapsed = document.body.classList.toggle("cm-sidebar-collapsed");
    localStorage.setItem(STORAGE_KEY, collapsed ? "1" : "0");
  });

  // ---- Toasts a partir de mensagens já renderizadas pelo servidor (TempData) ----
  document.querySelectorAll(".cm-toast").forEach((el) => {
    new bootstrap.Toast(el, { delay: 6000 }).show();
  });
})();
