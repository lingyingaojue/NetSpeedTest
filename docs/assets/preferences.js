// Apply URL overrides and saved preferences before the first paint.
(() => {
  const root = document.documentElement;
  const params = new URLSearchParams(location.search);

  function preference(key, allowed) {
    const value = params.get(key);
    if (allowed.includes(value)) return value;
    try {
      const saved = localStorage.getItem("nst-site-" + key);
      if (allowed.includes(saved)) return saved;
    } catch {
      // Private browsing can disable storage. Keep this page fully usable.
    }
  }

  const theme = preference("theme", ["dark", "light"]);
  if (params.get("motion") === "off") root.dataset.motion = "off";
  root.dataset.theme = theme || (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light");
  root.dataset.lang = preference("lang", ["en", "zh"]) || (/^zh\b/i.test(navigator.language) ? "zh" : "en");
  root.dataset.followSystem = String(!theme);
})();
