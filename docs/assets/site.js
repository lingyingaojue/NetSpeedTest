(() => {
  "use strict";
  const root = document.documentElement;
  const byId = id => document.getElementById(id);
  const all = selector => [...document.querySelectorAll(selector)];
  const { en } = JSON.parse(byId("i18n-data").textContent);
  const translations = [];
  for (const [suffix, attr] of [["", ""], ["-aria", "aria-label"], ["-alt", "alt"]]) {
    const data = "data-i18n" + suffix;
    for (const element of all("[" + data + "]")) {
      const key = element.getAttribute(data);
      const original = attr ? element.getAttribute(attr) : element.textContent;
      translations.push(english => {
        const value = english && en[key] ? en[key] : original;
        if (attr) element.setAttribute(attr, value);
        else element.textContent = value;
      });
    }
  }
  const title = document.title;
  const description = document.querySelector('meta[name="description"]');
  const originalDescription = description?.content;
  const language = byId("languageToggle");
  const theme = byId("themeToggle");
  const dark = matchMedia("(prefers-color-scheme: dark)");
  const tabs = all("[data-view]");
  const screen = document.querySelector(".gallery-screen");
  const viewer = byId("viewer");
  const preview = byId("largeImage");
  let current = 0;
  let viewed = 0;

  function applyLanguage() {
    const english = root.dataset.lang === "en";
    root.lang = english ? "en" : "zh-CN";
    translations.forEach(update => update(english));
    const target = language.querySelector("span");
    target.lang = english ? "zh-CN" : "en";
    target.textContent = english ? "中" : "EN";
    document.title = english ? en["meta.title"] || en["error.title"] + " · NetSpeedTest" : title;
    if (description) description.content = english ? en["meta.description"] : originalDescription;
    for (const link of all("[data-readme]")) {
      link.href = link.href.replace(/README(?:\.en)?\.md$/, english ? "README.en.md" : "README.md");
    }
    for (const link of all("[data-guide]")) {
      if (!link.dataset.source) link.dataset.source = link.href;
      link.href = english ? document.querySelector("[data-readme]").href : link.dataset.source;
    }
  }

  function shot(page) {
    return "assets/screenshots/" + page + "-" + root.dataset.lang + "-" + root.dataset.theme + ".png";
  }

  function updateScreens() {
    if (!tabs.length) return;
    tabs.forEach(tab => { tab.href = shot(tab.dataset.view); });
    for (const link of all("[data-screen]")) {
      const url = shot(link.dataset.screen);
      link.href = url;
      link.querySelector("img").src = url;
    }
    screen.querySelector("img").alt = tabs[current].textContent;
    if (viewer.open) showImage(viewed);
  }

  function applyTheme() {
    const isDark = root.dataset.theme === "dark";
    document.querySelector('meta[name="theme-color"]').content = isDark ? "#10141c" : "#fafbfe";
    theme.setAttribute("aria-pressed", String(isDark));
  }

  function store(key) {
    const value = root.dataset[key];
    try { localStorage.setItem("nst-site-" + key, value); } catch { /* Session only. */ }
    const url = new URL(location.href);
    if (url.searchParams.has(key)) {
      url.searchParams.set(key, value);
      try { history.replaceState(history.state, "", url); } catch { /* Local file. */ }
    }
  }

  language.addEventListener("click", () => {
    root.dataset.lang = root.dataset.lang === "en" ? "zh" : "en";
    store("lang");
    applyLanguage();
    updateScreens();
  });
  theme.addEventListener("click", () => {
    root.dataset.followSystem = "false";
    root.dataset.theme = root.dataset.theme === "dark" ? "light" : "dark";
    store("theme");
    applyTheme();
    updateScreens();
  });
  dark.addEventListener?.("change", () => {
    if (root.dataset.followSystem !== "true") return;
    root.dataset.theme = dark.matches ? "dark" : "light";
    applyTheme();
    updateScreens();
  });
  applyLanguage();
  applyTheme();
  updateScreens();
  root.classList.add("js");
  if (!byId("siteNav")) return; // The 404 page shares only the preferences.

  const header = byId("siteHeader");
  const menu = byId("navToggle");
  const nav = byId("siteNav");
  const more = nav.querySelector("details");
  const links = all("#siteNav a");
  const sections = all("section[data-section]");

  function setMenu(open) {
    menu.setAttribute("aria-expanded", String(open));
    if (!open) more.open = false;
  }
  menu.addEventListener("click", () => setMenu(menu.getAttribute("aria-expanded") !== "true"));
  matchMedia("(max-width: 1000px)").addEventListener?.("change", () => setMenu(false));
  for (const type of ["click", "focusin"]) {
    document.addEventListener(type, event => {
      if (!nav.contains(event.target) && !menu.contains(event.target)) setMenu(false);
      else if (!more.contains(event.target)) more.open = false;
    });
  }
  document.addEventListener("keydown", event => {
    if (event.key !== "Escape" || viewer.open) return;
    if (more.open) {
      more.open = false;
      more.querySelector("summary").focus();
    } else if (menu.getAttribute("aria-expanded") === "true") {
      setMenu(false);
      menu.focus();
    }
  });

  function reveal(hash) {
    const section = byId(hash.slice(1));
    if (section?.matches(".reference")) section.querySelector("details").open = true;
  }
  function ordinaryClick(event) {
    return event.button === 0 && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey;
  }
  for (const link of all('a[href^="#"]')) {
    link.addEventListener("click", event => {
      if (!ordinaryClick(event)) return;
      setMenu(false);
      reveal(link.hash);
    });
  }
  window.addEventListener("hashchange", () => reveal(location.hash));
  reveal(location.hash);

  let lastSection;
  function syncHeader() {
    header.classList.toggle("is-scrolled", scrollY > 16);
    let active = "";
    for (const section of sections) {
      if (section.getBoundingClientRect().top > 120) break;
      active = "#" + section.id;
    }
    if (lastSection === active) return;
    lastSection = active;
    for (const link of links) {
      if (link.hash === active) link.setAttribute("aria-current", "location");
      else link.removeAttribute("aria-current");
    }
    more.classList.toggle("active", !!more.querySelector("[aria-current]"));
  }
  window.addEventListener("scroll", syncHeader, { passive: true });
  window.addEventListener("resize", syncHeader);
  document.addEventListener("toggle", syncHeader, true);
  syncHeader();

  const glass = byId("navGlass");
  glass.dataset.glass = "fallback";
  try {
    const glassMode = new URLSearchParams(location.search).get("glass");
    if (glassMode !== "off" && window.Hyalite?.supported() && !matchMedia("(prefers-reduced-transparency: reduce)").matches) {
      window.Hyalite.attach(glass, {
        bevel: 18, thickness: 16, slope: 2.2, blur: 6, dispersion: 1.1, shade: 0.42,
        rim: 1.25, edgeW: 7, sat: 0.92, light: -100, materialize: 0, settle: 0
      });
      glass.dataset.glass = "hyalite";
    }
  } catch { /* CSS provides the frosted background on unsupported systems. */ }

  // Leave ordinary image links intact until the gallery is ready.
  const panel = byId("viewPanel");
  byId("views").setAttribute("role", "tablist");
  panel.setAttribute("role", "tabpanel");
  function select(index) {
    current = (index + tabs.length) % tabs.length;
    tabs.forEach((tab, i) => {
      tab.tabIndex = i === current ? 0 : -1;
      tab.setAttribute("aria-selected", String(i === current));
    });
    const tab = tabs[current];
    panel.setAttribute("aria-labelledby", tab.id);
    screen.dataset.screen = tab.dataset.view;
    screen.href = tab.href;
    const img = screen.querySelector("img");
    img.src = tab.href;
    img.alt = tab.textContent;
  }
  tabs.forEach((tab, index) => {
    tab.setAttribute("role", "tab");
    tab.setAttribute("aria-controls", panel.id);
    tab.addEventListener("click", event => {
      if (!ordinaryClick(event)) return;
      event.preventDefault();
      select(index);
    });
    tab.addEventListener("keydown", event => {
      const keys = { ArrowLeft: index - 1, ArrowRight: index + 1, Home: 0, End: tabs.length - 1, " ": index };
      if (!Object.hasOwn(keys, event.key)) return;
      event.preventDefault();
      select(keys[event.key]);
      tabs[current].focus();
    });
  });
  select(0);

  const zoom = byId("zoom");
  const frame = viewer.querySelector(".viewer-body");
  function setZoom(expanded) {
    zoom.setAttribute("aria-pressed", String(expanded));
    frame.classList.toggle("expanded", expanded);
    frame.scrollLeft = Math.max(0, (frame.scrollWidth - frame.clientWidth) / 2);
    frame.scrollTop = Math.max(0, (frame.scrollHeight - frame.clientHeight) / 2);
  }
  function showImage(index) {
    viewed = (index + tabs.length) % tabs.length;
    const tab = tabs[viewed];
    byId("viewerTitle").textContent = tab.textContent;
    byId("viewCount").textContent = (viewed + 1) + " / " + tabs.length;
    byId("original").href = tab.href;
    preview.src = tab.href;
    preview.alt = tab.textContent;
    setZoom(false);
  }

  if (typeof viewer.showModal === "function") {
    for (const link of all("[data-screen]")) {
      link.setAttribute("aria-haspopup", "dialog");
      link.addEventListener("click", event => {
        if (!ordinaryClick(event)) return;
        event.preventDefault();
        showImage(tabs.findIndex(tab => tab.dataset.view === link.dataset.screen));
        viewer.showModal();
        root.classList.add("viewing");
      });
    }
    byId("viewPrev").addEventListener("click", () => showImage(viewed - 1));
    byId("viewNext").addEventListener("click", () => showImage(viewed + 1));
    byId("closeViewer").addEventListener("click", () => viewer.close());
    viewer.addEventListener("click", event => {
      if (event.target === viewer) viewer.close();
    });
    viewer.addEventListener("close", () => root.classList.remove("viewing"));
    viewer.addEventListener("keydown", event => {
      if (frame.classList.contains("expanded") && frame.contains(event.target)) return;
      if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
      event.preventDefault();
      showImage(viewed + (event.key === "ArrowRight" ? 1 : -1));
    });
    function toggleZoom() { setZoom(!frame.classList.contains("expanded")); }
    zoom.addEventListener("click", toggleZoom);
    preview.addEventListener("click", toggleZoom);
  }

  let timeout;
  byId("copyEmailBtn").addEventListener("click", async () => {
    const email = byId("email");
    const status = byId("copyStatus");
    clearTimeout(timeout);
    try {
      await navigator.clipboard.writeText(email.textContent.trim());
      status.textContent = byId("copied").textContent;
    } catch {
      const range = document.createRange();
      range.selectNodeContents(email);
      window.getSelection().removeAllRanges();
      window.getSelection().addRange(range);
      status.textContent = byId("manualCopy").textContent;
    }
    timeout = setTimeout(() => { status.textContent = ""; }, 3000);
  });
})();
