/* SevenEndpoint 控制台 — 个人空间版 shell
 * 每个 SSO 账号一个个人空间（绑定码），设备、分享、策略均按账号隔离。
 */
(function () {
  "use strict";

  var API = localStorage.getItem("se_api") || "";
  var USER = "", AVATAR = "", IS_ADMIN = false;
  var PREVIEW = new URLSearchParams(location.search).get("preview") === "1";
  var SPACE = null;     // {code,name,...}
  var MINE = null;      // /api/my 全量
  var PAGE = document.body.getAttribute("data-page") || "dashboard";
  var BRAND_TITLE = "SevenEndpoint-新启年工作室 NES";
  document.title = BRAND_TITLE;

  function $(id) { return document.getElementById(id); }
  var t = function (key, vars) { return window.t ? window.t(key, vars) : key; };
  function esc(s) { return String(s == null ? "" : s).replace(/[&<>"']/g, function (c) {
    return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]; }); }
  function apiBase() { return API || location.origin; }

  function rel(s) {
    if (!s) return "—";
    var d = new Date(s.replace(/-/g, "/"));
    if (isNaN(d)) return s;
    var now = new Date(), pad = function (x) { return (x < 10 ? "0" : "") + x; };
    var hm = pad(d.getHours()) + ":" + pad(d.getMinutes());
    var sameDay = d.toDateString() === now.toDateString();
    if (sameDay) return s.length <= 8 ? s : hm;
    var md = pad(d.getMonth() + 1) + "-" + pad(d.getDate());
    if (d.getFullYear() === now.getFullYear()) return md + " " + hm;
    return d.getFullYear() + "-" + md + " " + hm;
  }

  function toast(msg, type) {
    var el = $("toast"); if (!el) return;
    el.textContent = msg; el.className = "toast" + (type ? " " + type : ""); el.hidden = false;
    clearTimeout(el._t); el._t = setTimeout(function () { el.hidden = true; }, 2200);
  }

  var _confirmCb = null;
  function uiConfirm(title, text, cb) {
    $("confirmTitle").textContent = title || t("m.confirm");
    $("confirmText").textContent = text || "";
    _confirmCb = cb; $("confirmModal").hidden = false;
  }

  var API_TIMEOUT_MS = 20000;
  async function api(path, opts) {
    opts = opts || {};
    opts.headers = Object.assign({ "Content-Type": "application/json" }, opts.headers || {});
    // 请求必须超时。连接半开时 fetch 可能挂上几分钟，期间 refreshing 标志一直
    // 卡在 true，整页轮询就停摆了。
    var ac = typeof AbortController === "function" ? new AbortController() : null;
    if (ac) opts.signal = ac.signal;
    var kill = ac ? setTimeout(function () { ac.abort(); }, API_TIMEOUT_MS) : null;
    try {
      var r = await fetch(apiBase() + path, opts);
      var d = await r.json();
      if (r.status === 401 && d.error === "auth_required" && !PREVIEW) {
        goLogin("expired");
        return { ok: false, error: t("msg.notLogin") };
      }
      return d;
    } catch (e) {
      setConn(false);
      return { ok: false, error: t("msg.connFail", { e: e.message }) };
    } finally {
      clearTimeout(kill);
    }
  }
  function post(path, body) { return api(path, { method: "POST", body: JSON.stringify(body || {}) }); }
  function del(path) { return api(path, { method: "DELETE" }); }

  function setConn(on) {
    var dot = $("connDot"), txt = $("connText");
    if (dot) dot.className = "dot " + (on ? "on" : "off");
    if (txt) txt.textContent = on ? t("conn.ok") : t("conn.fail");
  }

  var SSO_BASE = "https://sso.newera2625.top";
  function ssoLoginUrl(nextPath) {
    var abs = location.origin + (nextPath || (location.pathname + location.search));
    return SSO_BASE + "/login?redirect=" + encodeURIComponent(abs);
  }
  function goLogin() {
    clearInterval(window._seTimer); window._seTimer = null;
    location.replace(ssoLoginUrl());
  }
  var USER_ICON = '<svg viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" d="M12 11.4a4.2 4.2 0 1 0 0-8.4 4.2 4.2 0 0 0 0 8.4zm0 2.1c-4.1 0-7.4 2.05-7.4 4.6V20h14.8v-1.9c0-2.55-3.3-4.6-7.4-4.6z"/></svg>';
  function paintAvatar(el) {
    if (!el) return;
    el.textContent = "";
    if (AVATAR) {
      var img = new Image(); img.src = AVATAR; img.alt = "";
      img.onerror = function () { el.innerHTML = USER_ICON; };
      el.appendChild(img);
    } else el.innerHTML = USER_ICON;
  }
  function paintSpaceChip() {
    var chip = $("spaceChip");
    if (!chip || !SPACE) return;
    chip.innerHTML = '<svg viewBox="0 0 24 24" width="14" height="14" style="opacity:.7"><path fill="currentColor" d="M4 7h16v2H4zm0 4h16v2H4zm0 4h10v2H4z"/></svg>' +
      '<span data-i18n="top.mySpace">我的空间</span><code>' + esc(SPACE.code) + "</code>";
    chip.title = t("top.copyCode");
    chip.onclick = function () {
      try { navigator.clipboard.writeText(SPACE.code); toast(t("msg.copied")); } catch (e) { toast(SPACE.code); }
    };
  }
  function showApp() {
    var app = $("app"); if (app) app.hidden = false;
    if ($("adminName")) $("adminName").textContent = USER;
    if ($("menuUser")) $("menuUser").textContent = USER;
    if ($("menuRole")) $("menuRole").textContent = t(IS_ADMIN ? "top.roleAdmin" : "top.roleUser");
    paintAvatar($("adminAvatar")); paintAvatar($("menuAvatar"));
    paintSpaceChip();
    document.querySelectorAll(".nav-item").forEach(function (n) {
      n.classList.toggle("active", n.getAttribute("data-page") === PAGE);
    });
    var crumb = $("crumbPage"); if (crumb) crumb.textContent = t("nav." + PAGE);
    mountPage();
    if (!PREVIEW) startPolling();
  }
  // 轮询只在页面看得见的时候跑：后台标签页里的定时请求没有任何意义，
  // 切回来时立即刷新一次补上空档。
  function startPolling() {
    refreshAll();
    if (window._seTimer) return;
    window._seTimer = setInterval(function () { if (!document.hidden) refreshAll(); }, 10000);
    if (!window._seVisBound) {
      window._seVisBound = true;
      document.addEventListener("visibilitychange", function () {
        if (!document.hidden && window._seTimer) refreshAll();
      });
    }
  }
  async function tryResume() {
    if (PREVIEW) {
      USER = localStorage.getItem("se_user") || "预览用户";
      SPACE = { code: "DEMO01", name: USER };
      MINE = { ok: true, space: SPACE, members: [], requests: [], shares: [], shared: [], commands: [], policy: {} };
      await Promise.resolve(); showApp(); return;
    }
    var d = await api("/api/auth/me");
    if (d.ok) {
      USER = d.nickname || d.username; AVATAR = d.avatar || ""; IS_ADMIN = !!d.is_admin;
      SPACE = d.space || null; showApp();
    } else { USER = ""; AVATAR = ""; goLogin(); }
  }

  var _refreshing = false, _lastPolicyStamp = "";
  async function refreshAll() {
    if (_refreshing) return;
    _refreshing = true;
    var rb = $("btnRefresh"); if (rb) rb.classList.add("refreshing");
    try {
      var h = await api("/api/health"); setConn(!!h.ok);
      var d = await api("/api/my");
      if (d.ok) { MINE = d; SPACE = d.space; paintSpaceChip(); }
      var isFormPage = ["manage", "policy", "features", "apps"].indexOf(PAGE) >= 0;
      var stamp = MINE ? JSON.stringify(MINE.policies || {}) : "";
      if (!isFormPage || stamp !== _lastPolicyStamp) renderPage();
      _lastPolicyStamp = stamp;
      var pending = MINE ? (MINE.requests || []).filter(function (r) { return r.status === "pending"; }).length : 0;
      var badges = document.querySelectorAll("[data-badge='pending']");
      badges.forEach(function (b) { b.hidden = !pending; b.textContent = pending; });
    } finally {
      _refreshing = false;
      if (rb) rb.classList.remove("refreshing");
    }
  }

  // ---- 每页的设备选择器（策略/功能/软件/历史共用） ----
  function devicePicker(key, selId, onChange, opts) {
    opts = opts || {};
    var sel = $(selId); if (!sel) return "";
    var devs = (MINE && MINE.members) || [];
    if (!devs.length) {
      sel.innerHTML = "<option value=''>" + t("devSel.none") + "</option>";
      sel.disabled = true;
      return "";
    }
    sel.disabled = false;
    var lsKey = "se_dev_" + key;
    var saved = localStorage.getItem(lsKey) || "";
    if (opts.all) {
      var curAll = saved === "__all__";
      var cur = curAll ? "__all__" : (devs.some(function (d) { return d.deviceId === saved; }) ? saved : devs[0].deviceId);
      sel.innerHTML = "<option value='__all__'>" + t("devSel.all") + "</option>" +
        devs.map(function (d) { return "<option value='" + esc(d.deviceId) + "'>" + esc(d.deviceName) + "</option>"; }).join("");
      sel.value = cur;
      sel.onchange = function () { localStorage.setItem(lsKey, sel.value); onChange && onChange(sel.value); };
      return cur;
    }
    var cur2 = devs.some(function (d) { return d.deviceId === saved; }) ? saved : devs[0].deviceId;
    sel.innerHTML = devs.map(function (d) {
      return "<option value='" + esc(d.deviceId) + "'>" + esc(d.deviceName) + "</option>";
    }).join("");
    sel.value = cur2;
    sel.onchange = function () { localStorage.setItem(lsKey, sel.value); onChange && onChange(sel.value); };
    return cur2;
  }
  function policyOf(did) {
    if (!MINE) return {};
    if (did && MINE.policies && MINE.policies[did]) return MINE.policies[did];
    return MINE.policy || {};
  }

  var PAGES = {};
  var MOUNTED = "";
  function register(name, mod) { PAGES[name] = mod; }
  function unmountPage() {
    // 旧页面的定时器、长连接、解码器不会随 DOM 一起消失，必须由页面自己收尾。
    var m = PAGES[MOUNTED];
    MOUNTED = "";
    if (m && m.unmount) { try { m.unmount(); } catch (e) { } }
  }
  function mountPage() {
    var m = PAGES[PAGE];
    MOUNTED = PAGE;
    if (m && m.mount) m.mount();
    if (m && m.render) m.render();
  }
  function renderPage() { var m = PAGES[PAGE]; if (m && m.render) m.render(); }

  // ---- 无路径切换：左侧导航原地换内容，不刷新文档、地址栏保持不变 ----
  function currentVer() {
    var sc = document.querySelector("script[src*='/web/shell.js?v=']");
    var m = sc && sc.getAttribute("src").match(/[?&]v=([^&]+)/);
    return m ? m[1] : "20261213a";
  }
  function loadPageScript(name) {
    return new Promise(function (resolve) {
      if (PAGES[name]) return resolve();
      var ver = currentVer();
      var s = document.createElement("script");
      s.src = "/web/page-" + name + ".js?v=" + ver;
      s.setAttribute("data-se-page", name);
      s.onload = function () { resolve(); };
      s.onerror = function () { resolve(); };
      document.body.appendChild(s);
      setTimeout(resolve, 2500);
    });
  }
  var _navSeq = 0;
  async function openConsole(path) {
    path = path || "/web/index.html";
    // 连点导航时只认最后一次：先发的请求后回来，不能把页面换成旧目标
    var seq = ++_navSeq;
    try {
      var r = await fetch(path, { credentials: "same-origin" });
      if (seq !== _navSeq) return;
      if (!r.ok) throw new Error("http " + r.status);
      var html = await r.text();
      if (seq !== _navSeq) return;
      var doc = new DOMParser().parseFromString(html, "text/html");
      var srcMain = doc.querySelector(".content");
      var dstMain = document.querySelector(".content");
      if (!srcMain || !dstMain) throw new Error("no content");
      // 旧页面先收尾：关掉它的画面连接、解码器和定时器，再换内容
      unmountPage();
      // 把目标页独有的弹窗（分享/密码等，位于 #app 之外）一并带过来
      Array.prototype.forEach.call(doc.body.children, function (el) {
        if (!el.id || !el.classList || !el.classList.contains("modal-mask")) return;
        if (!$(el.id)) document.body.appendChild(document.importNode(el, true));
      });
      dstMain.innerHTML = srcMain.innerHTML;
      PAGE = doc.body.getAttribute("data-page") || PAGE;
      document.body.setAttribute("data-page", PAGE);
      document.querySelectorAll(".nav-item").forEach(function (n) {
        n.classList.toggle("active", n.getAttribute("data-page") === PAGE);
      });
      var crumb = $("crumbPage"); if (crumb) crumb.textContent = t("nav." + PAGE);
      document.title = BRAND_TITLE;
      window.scrollTo(0, 0);
      await loadPageScript(PAGE);
      if (seq !== _navSeq) return;      // 加载脚本期间又切了页
      mountPage();
      startPolling();
    } catch (err) { if (seq === _navSeq) { if (window.console) console.warn("[se-open] fail", err && err.message); location.href = path; } }
  }
  window.addEventListener("pagehide", unmountPage);
  // 浏览器"后退"可能从往返缓存整页还原：DOM 还在，但页面模块已被收尾，需要重新挂载
  window.addEventListener("pageshow", function (e) {
    if (e.persisted && !MOUNTED && !PREVIEW) { mountPage(); startPolling(); }
  });
  window.__seOpen = openConsole;
  if (location.pathname.indexOf("/web/") === 0) {
    document.addEventListener("click", function (e) {
      if (e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
      var a = e.target.closest && e.target.closest("a.nav-item");
      if (a && a.getAttribute("href")) {
        e.preventDefault(); e.stopPropagation();
        openConsole(a.getAttribute("href")); return;
      }
      var g = e.target.closest && e.target.closest("[data-goto]");
      if (g) {
        e.preventDefault(); e.stopPropagation();
        var p2 = g.getAttribute("data-goto");
        openConsole(p2 === "dashboard" ? "/web/index.html" : "/web/" + p2 + ".html");
      }
    }, true);
  }

  // 确认框 / 用户菜单 / 跳转
  if ($("btnConfirmOk")) $("btnConfirmOk").onclick = function () { $("confirmModal").hidden = true; if (_confirmCb) _confirmCb(); _confirmCb = null; };
  if ($("btnConfirmCancel")) $("btnConfirmCancel").onclick = function () { $("confirmModal").hidden = true; _confirmCb = null; };
  if ($("confirmModal")) $("confirmModal").addEventListener("click", function (e) { if (e.target === $("confirmModal")) { $("confirmModal").hidden = true; _confirmCb = null; } });
  if ($("adminMenuBtn")) $("adminMenuBtn").onclick = function (e) {
    var m = $("adminMenu"); m.hidden = !m.hidden; e.stopPropagation();
  };
  document.addEventListener("click", function (e) {
    var menu = $("adminMenu"), btn = $("adminMenuBtn");
    if (menu && btn && !btn.contains(e.target)) menu.hidden = true;
    var g = e.target.closest("[data-goto]"); if (!g) return;
    var p = g.getAttribute("data-goto");
    openConsole(p === "dashboard" ? "/web/index.html" : "/web/" + p + ".html");
  });

  // 移动端抽屉
  var navToggle = $("navToggle");
  if (navToggle) {
    var sidebarEl = document.querySelector(".sidebar");
    var navMask = document.createElement("div");
    navMask.className = "sidebar-mask"; document.body.appendChild(navMask);
    var closeNav = function () { if (sidebarEl) sidebarEl.classList.remove("open"); navMask.classList.remove("show"); };
    navToggle.onclick = function () {
      if (!sidebarEl) return;
      sidebarEl.classList.toggle("open");
      navMask.classList.toggle("show", sidebarEl.classList.contains("open"));
    };
    navMask.onclick = closeNav;
    document.querySelectorAll(".nav-item").forEach(function (n) { n.addEventListener("click", closeNav); });
    window.addEventListener("resize", function () { if (window.innerWidth > 860) closeNav(); });
  }

  if ($("btnLogout")) $("btnLogout").onclick = async function () {
    $("adminMenu").hidden = true;
    try { await fetch(SSO_BASE + "/api/logout", { method: "POST", credentials: "include" }); } catch (e) { }
    USER = ""; clearInterval(window._seTimer); window._seTimer = null;
    location.replace("/");
  };
  if ($("btnProfile")) $("btnProfile").onclick = function () { $("adminMenu").hidden = true; location.href = "/web/profile.html"; };

  // 头像菜单里的语言切换（顶栏只留刷新/主题/头像，语言收进菜单）
  (function () {
    var menu = $("adminMenu"); if (!menu || menu.querySelector("[data-lang-toggle]")) return;
    var item = document.createElement("div");
    item.className = "admin-menu-item";
    item.setAttribute("data-lang-toggle", "1");
    var cur = (window.I18N && I18N.lang) || "zh";
    item.textContent = "语言 · " + (cur === "zh" ? "简体中文" : "English");
    item.onclick = function () {
      var next = cur === "zh" ? "en" : "zh";
      if (window.I18N) I18N.setLang(next);
      location.reload();
    };
    var prof = $("btnProfile");
    if (prof && prof.parentNode === menu) menu.insertBefore(item, prof); else menu.appendChild(item);
  })();

  var rb = $("btnRefresh"); if (rb) rb.onclick = function () { refreshAll().then(function () { toast(t("msg.refreshed")); }); };

  // 语言
  (function () {
    var sel = $("langSel"); if (!sel) return;
    var full = [], fb = [];
    I18N.LANGS.forEach(function (l) { (l.full ? full : fb).push(l); });
    if (full.length) {
      var g1 = document.createElement("optgroup"); g1.label = t("opt.fullLang");
      full.forEach(function (l) { var o = document.createElement("option"); o.value = l.id; o.textContent = l.name; g1.appendChild(o); });
      sel.appendChild(g1);
    }
    if (fb.length) {
      var g2 = document.createElement("optgroup"); g2.label = t("opt.fallbackLang");
      fb.forEach(function (l) { var o = document.createElement("option"); o.value = l.id; o.textContent = l.name; g2.appendChild(o); });
      sel.appendChild(g2);
    }
    sel.value = I18N.lang;
    sel.onchange = function () { I18N.setLang(sel.value); location.reload(); };
  })();

  // 主题
  var THEME_KEY = "sevenendpoint-theme";
  var THEME_ORDER = ["light", "dark", "auto"];
  var THEME_NAME = { light: t("th.light"), dark: t("th.dark"), auto: t("th.auto") };
  var mq = window.matchMedia ? matchMedia("(prefers-color-scheme: dark)") : null;
  function themeMode() { return window.__themeParam || localStorage.getItem(THEME_KEY) || "auto"; }
  function applyTheme() {
    var mode = themeMode();
    document.documentElement.classList.toggle("dark", mode === "dark" || (mode === "auto" && mq && mq.matches));
    ["themeBtn"].forEach(function (id) {
      var b = $(id); if (b) { b.dataset.mode = mode; b.title = t("th.title", { t: THEME_NAME[mode] }); }
    });
  }
  function cycleTheme() {
    var cur = themeMode();
    var next = THEME_ORDER[(THEME_ORDER.indexOf(cur) + 1) % THEME_ORDER.length];
    window.__themeParam = null;
    if (next === "auto") localStorage.removeItem(THEME_KEY); else localStorage.setItem(THEME_KEY, next);
    applyTheme(); toast(t("msg.switchedTheme", { t: THEME_NAME[next] }), "ok");
  }
  if ($("themeBtn")) $("themeBtn").onclick = cycleTheme;
  applyTheme();

  function renderPager(el, total, page, cb) {
    if (!el) return;
    var pages = Math.max(1, Math.ceil(total / PAGE_SIZE));
    if (pages <= 1) { el.innerHTML = ""; return; }
    el.innerHTML = "<button class='btn small' data-pg='" + (page - 1) + "'" + (page <= 0 ? " disabled" : "") + ">" + t("pg.prev") + "</button>" +
      "<span class='pager-info'>" + t("pg.info", { p: page + 1, pages: pages, n: total }) + "</span>" +
      "<button class='btn small' data-pg='" + (page + 1) + "'" + (page >= pages - 1 ? " disabled" : "") + ">" + t("pg.next") + "</button>";
    el.querySelectorAll("button[data-pg]").forEach(function (b) {
      b.onclick = function () { var p = parseInt(b.dataset.pg, 10); if (!isNaN(p) && p >= 0) cb(p); };
    });
  }
  var PAGE_SIZE = 20;

  window.SE = {
    get page() { return PAGE; }, $: $, t: t, esc: esc, rel: rel, api: api, post: post, del: del, apiBase: apiBase,
    toast: toast, uiConfirm: uiConfirm, setConn: setConn, renderPager: renderPager, PAGE_SIZE: PAGE_SIZE,
    refreshAll: refreshAll, register: register, devicePicker: devicePicker, policyOf: policyOf,
    loadDetail: async function (code) {
      var d = await api("/api/teams/" + encodeURIComponent(code || (SPACE ? SPACE.code : "")));
      if (d && d.ok) MINE = d;
      return d;
    },
    loadTeams: async function () { return []; },
    goto: function (page) { location.href = (page === "dashboard" ? "index" : page) + ".html"; },
    get user() { return USER; },
    get isAdmin() { return IS_ADMIN; },
    get space() { return SPACE; },
    get mine() { return MINE; },
    get detail() { return MINE; },
    get team() { return SPACE ? SPACE.code : ""; }
  };

  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", tryResume);
  else setTimeout(tryResume, 0);
})();
