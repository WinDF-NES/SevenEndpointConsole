/* SevenEndpoint 集控管理平台 — 公共框架（多页面版 shell）
 * 负责：登录/会话、主题、语言、团队切换、导航、toast、确认弹窗、
 *       API 封装、团队数据加载与 10s 自动刷新。
 * 暴露 window.SE 给各页面脚本；页面脚本用 SE.register(page, {mount, render}) 注册。
 */
(function () {
  "use strict";

  var API = localStorage.getItem("se_api") || "";
  var TOKEN = localStorage.getItem("se_token") || "";
  var USER = localStorage.getItem("se_user") || "";
  var PREVIEW = new URLSearchParams(location.search).get("preview") === "1";
  var TEAM = "";
  var TEAMS = [];
  var DETAIL = null;

  function $(id) { return document.getElementById(id); }
  var t = function (key, vars) { return window.t ? window.t(key, vars) : key; };
  function esc(s) { return String(s == null ? "" : s).replace(/[&<>"']/g, function (c) {
    return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]; }); }
  function apiBase() { return API || location.origin; }

  // 当前页面：由 body[data-page] 决定（多页面）
  var PAGE = document.body.getAttribute("data-page") || "dashboard";

  // 相对时间
  function rel(s) {
    if (!s) return "—";
    var d = new Date(s.replace(/-/g, "/"));
    if (isNaN(d)) return s;
    var now = new Date(), pad = function (x) { return (x < 10 ? "0" : "") + x; };
    var hm = pad(d.getHours()) + ":" + pad(d.getMinutes());
    var sameDay = d.toDateString() === now.toDateString();
    if (sameDay) return s.length <= 8 ? s : hm + (s.length > 8 ? ":" + s.slice(6, 8) : "");
    var md = pad(d.getMonth() + 1) + "-" + pad(d.getDate());
    if (d.getFullYear() === now.getFullYear()) return md + " " + hm;
    return d.getFullYear() + "-" + md + " " + hm;
  }

  function toast(msg, type) {
    var t = $("toast"); if (!t) return;
    t.textContent = msg; t.className = "toast" + (type ? " " + type : ""); t.hidden = false;
    clearTimeout(t._t); t._t = setTimeout(function () { t.hidden = true; }, 2200);
  }

  var _confirmCb = null;
  function uiConfirm(title, text, cb) {
    $("confirmTitle").textContent = title || t("m.confirm");
    $("confirmText").textContent = text || "";
    _confirmCb = cb; $("confirmModal").hidden = false;
  }

  async function api(path, opts) {
    opts = opts || {};
    opts.headers = Object.assign({ "Content-Type": "application/json", "X-Auth-Token": TOKEN }, opts.headers || {});
    try {
      var r = await fetch(apiBase() + path, opts);
      var d = await r.json();
      if (r.status === 401 && d.error === "auth_required" && !path.startsWith("/api/auth/") && !PREVIEW) {
        showLogin(t("msg.expired"));
        return { ok: false, error: t("msg.notLogin") };
      }
      return d;
    } catch (e) {
      setConn(false);
      return { ok: false, error: t("msg.connFail", { e: e.message }) };
    }
  }
  function post(path, body) { return api(path, { method: "POST", body: JSON.stringify(body || {}) }); }

  function setConn(on) {
    var dot = $("connDot"), txt = $("connText");
    if (dot) dot.className = "dot " + (on ? "on" : "off");
    if (txt) txt.textContent = on ? t("conn.ok") : t("conn.fail");
  }

  // ---------- 登录 / 会话 ----------
  function showLogin(msg) {
    clearInterval(window._seTimer); window._seTimer = null;
    $("app").hidden = true;
    $("loginPage").style.display = "flex";
    var err = $("loginErr");
    if (msg) { err.textContent = msg; err.hidden = false; } else err.hidden = true;
    $("loginPwd").value = "";
    setTimeout(function () { $("loginUser").focus(); }, 50);
  }
  function showApp() {
    $("loginPage").style.display = "none";
    $("app").hidden = false;
    $("adminName").textContent = USER;
    $("menuUser").textContent = USER;
    $("adminAvatar").textContent = USER.charAt(0).toUpperCase();
    $("menuAvatar").textContent = USER.charAt(0).toUpperCase();
    var about = $("aboutUser"); if (about) about.textContent = USER;
    // 高亮当前导航项 + 面包屑
    document.querySelectorAll(".nav-item").forEach(function (n) {
      n.classList.toggle("active", n.getAttribute("data-page") === PAGE);
    });
    var crumb = $("crumbPage");
    if (crumb) crumb.textContent = t("nav." + PAGE);
    // 挂载当前页
    mountPage();
    if (!PREVIEW) {
      refreshAll();
      if (!window._seTimer) window._seTimer = setInterval(refreshAll, 10000);
    }
  }
  async function tryResume() {
    if (PREVIEW) { USER = localStorage.getItem("se_user") || "admin";
      // 让后续 page-*.js 的同步 register 先执行，再挂载页面
      await Promise.resolve(); showApp(); return; }
    if (!TOKEN) { showLogin(); return; }
    var d = await api("/api/auth/me");
    if (d.ok) { USER = d.username; showApp(); }
    else { TOKEN = ""; USER = ""; localStorage.removeItem("se_token"); showLogin(); }
  }
  async function doLogin() {
    var u = $("loginUser").value.trim(), p = $("loginPwd").value;
    var err = $("loginErr");
    if (!u || !p) { err.textContent = t("msg.fillLogin"); err.hidden = false; return; }
    err.hidden = true;
    var btn = $("btnLogin"); btn.disabled = true; btn.textContent = t("msg.loggingIn");
    try {
      var r = await fetch(apiBase() + "/api/auth/login", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ username: u, password: p })
      });
      var d = await r.json();
      if (d.ok) {
        TOKEN = d.token; USER = d.username;
        localStorage.setItem("se_token", TOKEN); localStorage.setItem("se_user", USER);
        showApp();
      } else { err.textContent = d.error || t("msg.loginFail"); err.hidden = false; }
    } catch (e) {
      err.textContent = t("msg.connFail", { e: e.message }); err.hidden = false;
    }
    btn.disabled = false; btn.textContent = t("login.btn");
  }

  // ---------- 数据加载（公共） ----------
  var _lastPolicyStamp = "";
  var _refreshing = false;

  async function refreshAll() {
    if (_refreshing) return;
    _refreshing = true;
    var rb = $("btnRefresh"); if (rb) rb.classList.add("refreshing");
    try {
      var h = await api("/api/health");
      setConn(!!h.ok);
      await loadTeams();
      if (TEAM) await loadDetail(TEAM);
      // 表单页不随轮询重渲染，避免覆盖正在编辑的内容
      var isFormPage = ["manage", "policy", "features", "apps"].indexOf(PAGE) >= 0;
      var stamp = DETAIL && DETAIL.policy ? (DETAIL.policy.updatedAt || "") : "";
      if (!isFormPage || stamp !== _lastPolicyStamp) renderPage();
      _lastPolicyStamp = stamp;
    } finally {
      _refreshing = false;
      if (rb) rb.classList.remove("refreshing");
    }
  }
  async function loadTeams() {
    var d = await api("/api/teams");
    TEAMS = Array.isArray(d) ? d : [];
    var sel = $("teamSelect");
    if (sel) {
      var old = TEAM;
      sel.innerHTML = '<option value="">' + t("top.noTeam") + "</option>" + TEAMS.map(function (tm) {
        return '<option value="' + esc(tm.code) + '">' + esc(tm.name) + " · " + esc(tm.code) + "</option>";
      }).join("");
      if (old && TEAMS.some(function (tm) { return tm.code === old; })) TEAM = old;
      else TEAM = TEAMS.length ? TEAMS[0].code : "";
      sel.value = TEAM;
    }
    var pending = TEAMS.reduce(function (s, tm) { return s + (tm.pending || 0); }, 0);
    var pendingLeave = TEAMS.reduce(function (s, tm) { return s + (tm.pendingLeave || 0); }, 0);
    var rb = $("navReqBadge"), lb = $("navLeaveBadge");
    if (rb) { rb.hidden = pending === 0; rb.textContent = pending; }
    if (lb) { lb.hidden = pendingLeave === 0; lb.textContent = pendingLeave; }
    var st = $("stTeams");
    if (st) {
      st.textContent = TEAMS.length;
      $("stDevices").textContent = TEAMS.reduce(function (s, tm) { return s + (tm.members || 0); }, 0);
      $("stOnline").textContent = TEAMS.reduce(function (s, tm) { return s + (tm.online || 0); }, 0);
      $("stPending").textContent = pending;
    }
  }
  async function loadDetail(code) {
    var d = await api("/api/teams/" + encodeURIComponent(code));
    DETAIL = d.ok ? d : null;
    return DETAIL;
  }

  // ---------- 页面注册 ----------
  var PAGES = {};
  function register(name, mod) { PAGES[name] = mod; }
  function mountPage() {
    var mod = PAGES[PAGE];
    if (mod && typeof mod.mount === "function") mod.mount();
    if (mod && typeof mod.render === "function") mod.render();
  }
  function renderPage() {
    var mod = PAGES[PAGE];
    if (mod && typeof mod.render === "function") mod.render();
  }

  // ---------- 公共事件 ----------
  $("btnConfirmOk").onclick = function () { $("confirmModal").hidden = true; if (_confirmCb) _confirmCb(); _confirmCb = null; };
  $("btnConfirmCancel").onclick = function () { $("confirmModal").hidden = true; _confirmCb = null; };
  $("confirmModal").addEventListener("click", function (e) { if (e.target === $("confirmModal")) { $("confirmModal").hidden = true; _confirmCb = null; } });
  $("btnLogin").onclick = doLogin;
  $("loginPwd").addEventListener("keydown", function (e) { if (e.key === "Enter") doLogin(); });
  $("loginUser").addEventListener("keydown", function (e) { if (e.key === "Enter") $("loginPwd").focus(); });
  $("adminMenuBtn").onclick = function (e) { var m = $("adminMenu"); m.hidden = !m.hidden; e.stopPropagation(); };
  document.addEventListener("click", function (e) { if (!$("adminMenuBtn").contains(e.target)) $("adminMenu").hidden = true; });
  // data-goto 磁贴/链接跳转（多页面）
  document.addEventListener("click", function (e) {
    var g = e.target.closest("[data-goto]"); if (!g) return;
    var p = g.getAttribute("data-goto");
    location.href = (p === "dashboard" ? "/" : "/web/" + p + ".html");
  });
  $("btnLogout").onclick = async function () {
    $("adminMenu").hidden = true;
    await post("/api/auth/logout", {});
    TOKEN = ""; USER = ""; localStorage.removeItem("se_token"); localStorage.removeItem("se_user");
    clearInterval(window._seTimer); window._seTimer = null;
    showLogin(t("msg.loggedOut"));
  };
  $("btnChangePwd").onclick = function () {
    $("adminMenu").hidden = true;
    $("pwdOld").value = ""; $("pwdNew").value = ""; $("pwdNew2").value = ""; $("pwdErr").hidden = true;
    $("pwdModal").hidden = false;
    setTimeout(function () { $("pwdOld").focus(); }, 50);
  };
  $("btnPwdCancel").onclick = function () { $("pwdModal").hidden = true; };
  $("btnPwdSave").onclick = async function () {
    var err = $("pwdErr");
    if (!$("pwdNew").value || $("pwdNew").value.length < 6) { err.textContent = t("msg.pwdShort"); err.hidden = false; return; }
    if ($("pwdNew").value !== $("pwdNew2").value) { err.textContent = t("msg.pwdMismatch"); err.hidden = false; return; }
    var d = await post("/api/auth/changepwd", { oldPassword: $("pwdOld").value, newPassword: $("pwdNew").value });
    if (d.ok) { $("pwdModal").hidden = true; toast(t("msg.pwdOk")); }
    else { err.textContent = d.error || t("msg.pwdFail"); err.hidden = false; }
  };
  $("pwdModal").addEventListener("keydown", function (e) { if (e.key === "Enter") $("btnPwdSave").click(); });

  var rb = $("btnRefresh");
  if (rb) rb.onclick = function () { refreshAll(); toast(t("msg.refreshed")); };
  var ts = $("teamSelect");
  if (ts) ts.onchange = async function (e) {
    TEAM = e.target.value;
    if (TEAM) await loadDetail(TEAM); else DETAIL = null;
    renderPage();
  };

  // 顶栏语言选择器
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

  // ---------- 主题 ----------
  var THEME_KEY = "se_theme";
  var THEME_ORDER = ["light", "dark", "auto"];
  var THEME_NAME = { light: t("th.light"), dark: t("th.dark"), auto: t("th.auto") };
  var THEME_ICON = { light: "☀", dark: "☾", auto: "◐" };
  var mq = window.matchMedia ? matchMedia("(prefers-color-scheme: dark)") : null;
  function themeMode() { return window.__themeParam || localStorage.getItem(THEME_KEY) || "auto"; }
  function applyTheme() {
    var mode = themeMode();
    var dark = mode === "dark" || (mode === "auto" && mq && mq.matches);
    document.documentElement.classList.toggle("dark", dark);
    var icon = THEME_ICON[mode];
    ["themeBtn", "loginThemeBtn"].forEach(function (id) {
      var b = $(id); if (b) { b.textContent = icon; b.title = t("th.title", { t: THEME_NAME[mode] }); }
    });
  }
  function cycleTheme() {
    var cur = themeMode();
    var next = THEME_ORDER[(THEME_ORDER.indexOf(cur) + 1) % THEME_ORDER.length];
    localStorage.setItem(THEME_KEY, next); applyTheme();
    toast(t("msg.switchedTheme", { t: THEME_NAME[next] }), "ok");
  }
  ["themeBtn", "loginThemeBtn"].forEach(function (id) { var b = $(id); if (b) b.onclick = cycleTheme; });
  if (mq) {
    var onScheme = mq.addEventListener ? mq.addEventListener.bind(mq) : mq.addListener.bind(mq);
    onScheme("change", function () { if ((localStorage.getItem(THEME_KEY) || "auto") === "auto") applyTheme(); });
  }
  applyTheme();

  // ---------- 通用分页 ----------
  var PAGE_SIZE = 20;
  function renderPager(el, total, page, cb) {
    if (!el) return;
    var pages = Math.max(1, Math.ceil(total / PAGE_SIZE));
    if (pages <= 1) { el.innerHTML = ""; return; }
    var html = "<button class='btn small' data-pg='" + (page - 1) + "'" + (page <= 0 ? " disabled" : "") + ">" + t("pg.prev") + "</button>" +
      "<span class='pager-info'>" + t("pg.info", { p: page + 1, pages: pages, n: total }) + "</span>" +
      "<button class='btn small' data-pg='" + (page + 1) + "'" + (page >= pages - 1 ? " disabled" : "") + ">" + t("pg.next") + "</button>";
    el.innerHTML = html;
    el.querySelectorAll("button[data-pg]").forEach(function (b) {
      b.onclick = function () { var p = parseInt(b.dataset.pg, 10); if (!isNaN(p) && p >= 0) cb(p); };
    });
  }

  // ---------- 暴露给页面 ----------
  window.SE = {
    page: PAGE, $: $,
    t: t, esc: esc, rel: rel, api: api, post: post, apiBase: apiBase,
    toast: toast, uiConfirm: uiConfirm, setConn: setConn,
    renderPager: renderPager, PAGE_SIZE: PAGE_SIZE,
    loadTeams: loadTeams, loadDetail: loadDetail, refreshAll: refreshAll,
    register: register,
    goto: function (page) { location.href = (page === "dashboard" ? "index" : page) + ".html"; },
    get team() { return TEAM; }, set team(v) { TEAM = v; },
    get teams() { return TEAMS; },
    get detail() { return DETAIL; }, set detail(v) { DETAIL = v; },
    get user() { return USER; },
    get token() { return TOKEN; },
    setApi: function (v) { API = v; localStorage.setItem("se_api", v); },
    getApi: function () { return API; }
  };

  // 启动：等所有脚本（含 page-*.js 的 register）执行完毕再恢复会话
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", tryResume);
  else setTimeout(tryResume, 0);
})();
