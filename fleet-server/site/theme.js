(() => {
  const root = document.documentElement;
  const media = matchMedia('(prefers-color-scheme: dark)');
  const key = 'sevenendpoint-theme';
  let choice;
  try { choice = localStorage.getItem(key); } catch {}
  function render() {
    const dark = choice ? choice === 'dark' : media.matches;
    root.dataset.theme = dark ? 'dark' : 'light';
    const button = document.querySelector('.theme-toggle');
    if (button) {
      button.hidden = false;
      button.setAttribute('aria-pressed', String(dark));
    }
  }
  render();
  document.addEventListener('DOMContentLoaded', () => {
    render();
    document.querySelector('.theme-toggle')?.addEventListener('click', () => {
      choice = root.dataset.theme === 'dark' ? 'light' : 'dark';
      try { localStorage.setItem(key, choice); } catch {}
      render();
    });
  });
  media.addEventListener('change', render);
})();

/* 站内无路径切换：原地替换正文，不刷新文档、地址栏保持不变；
   语言切换链接跨目录，仍然走正常跳转。 */
(function () {
  if (location.protocol !== "http:" && location.protocol !== "https:") return;
  var TITLE = "SevenEndpoint-新启年工作室 NES";
  document.title = TITLE;
  function dirOf(p) { return p.slice(0, p.lastIndexOf("/") + 1); }
  function setActive(pathname) {
    var here = pathname.split("/").pop() || "index.html";
    document.querySelectorAll("header nav a").forEach(function (a) {
      var href = (a.getAttribute("href") || "").split("#")[0];
      var on = href === here || (here === "index.html" && (href === "index.html" || href === "./"));
      a.classList.toggle("active", on);
      if (on) a.setAttribute("aria-current", "page"); else a.removeAttribute("aria-current");
    });
  }
  function openPage(url) {
    var clean = url.split("#")[0];
    fetch(clean, { credentials: "same-origin" }).then(function (r) {
      if (!r.ok) throw new Error("http " + r.status);
      return r.text();
    }).then(function (html) {
      var doc = new DOMParser().parseFromString(html, "text/html");
      // 目标页独有的样式表补进来（手册页依赖 manual.css）
      Array.prototype.forEach.call(doc.querySelectorAll('link[rel="stylesheet"]'), function (l) {
        var raw = l.getAttribute("href") || "";
        if (!raw) return;
        var abs = new URL(raw, new URL(clean, location.href)).href;
        var exists = Array.prototype.some.call(document.querySelectorAll('link[rel="stylesheet"]'), function (x) { return x.href === abs; });
        if (exists) return;
        var nl = document.createElement("link"); nl.rel = "stylesheet"; nl.href = abs; document.head.appendChild(nl);
      });
      var src = doc.querySelector("main#main");
      var dst = document.querySelector("main#main");
      if (!src || !dst) throw new Error("no main");
      dst.innerHTML = src.innerHTML;
      setActive(new URL(clean, location.href).pathname);
      var hash = url.split("#")[1];
      if (hash) {
        var el = document.getElementById(decodeURIComponent(hash));
        if (el) el.scrollIntoView(); else window.scrollTo(0, 0);
      } else window.scrollTo(0, 0);
      document.title = TITLE;
    }).catch(function () { location.href = url; });
  }
  document.addEventListener("click", function (e) {
    if (e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
    var a = e.target.closest && e.target.closest("a");
    if (!a || a.target || a.hasAttribute("download")) return;
    var href = a.getAttribute("href") || "";
    if (!href || href.charAt(0) === "#" || /^(javascript:|mailto:|tel:)/i.test(href)) return;
    var u;
    try { u = new URL(href, location.href); } catch (err) { return; }
    if (u.origin !== location.origin || !/\.html?$/.test(u.pathname)) return;
    var here = dirOf(location.pathname);
    if (dirOf(u.pathname) !== here) return;
    if (u.pathname === location.pathname && u.hash) {
      var el0 = document.getElementById(decodeURIComponent(u.hash.slice(1)));
      if (el0) { e.preventDefault(); el0.scrollIntoView(); }
      return;
    }
    e.preventDefault();
    openPage(u.pathname + (u.hash || ""));
  }, true);
})();
