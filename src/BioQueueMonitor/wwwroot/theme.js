// Dark/light theme toggle. The initial data-theme attribute is set by a blocking
// inline script in _Layout.cshtml (before first paint, to avoid a flash of the
// wrong theme) — this file only wires the toggle button's click behavior.

(function () {
  const button = document.getElementById("theme-toggle-btn");
  if (!button) return;

  button.addEventListener("click", () => {
    const root = document.documentElement;
    const next = root.getAttribute("data-theme") === "dark" ? "light" : "dark";
    root.setAttribute("data-theme", next);
    localStorage.setItem("theme", next);
  });

  // Follow the OS theme live only until the user makes an explicit choice.
  if (!localStorage.getItem("theme") && window.matchMedia) {
    window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", (e) => {
      if (localStorage.getItem("theme")) return;
      document.documentElement.setAttribute("data-theme", e.matches ? "dark" : "light");
    });
  }
})();
