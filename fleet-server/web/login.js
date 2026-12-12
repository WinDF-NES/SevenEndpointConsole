/* SevenEndpoint 集控管理平台 — 独立登录页逻辑
 * 负责：会话校验、登录提交、主题切换、语言切换、登录后回跳。
 */
(function () {
  "use strict";

  function $(id) { return document.getElementById(id); }
  var t = function (key, vars) { return window.t ? window.t(key, vars) : key; };
  var API = localStorage.getItem("se_api") || "";
  function apiBase() { return API || location.origin; }

  var qs = new URLSearchParams(location.search);
  function safeNext(raw) {
    var home = "/web/index.html";
    if (!raw) return home;
    var target;
    try { target = new URL(raw, location.origin); } catch (err) { return home; }
    if (target.origin !== location.origin || !/^\/web\/[a-z]+\.html$/.test(target.pathname)) return home;
    if (target.pathname === "/web/login.html") return home;
    return target.pathname + target.search + target.hash;
  }
  var NEXT = safeNext(qs.get("next"));
  var REASON = qs.get("reason") || "";

  function showErr(msg) {
    var err = $("loginErr");
    if (msg) { err.textContent = msg; err.hidden = false; }
    else err.hidden = true;
  }

  // ---------- 主题 ----------
  var THEME_KEY = "sevenendpoint-theme";
  var THEME_ORDER = ["light", "dark", "auto"];
  var THEME_NAME = { light: t("th.light"), dark: t("th.dark"), auto: t("th.auto") };
  var mq = window.matchMedia ? matchMedia("(prefers-color-scheme: dark)") : null;
  function themeMode() { return window.__themeParam || localStorage.getItem(THEME_KEY) || "auto"; }
  function applyTheme() {
    var mode = themeMode();
    var dark = mode === "dark" || (mode === "auto" && mq && mq.matches);
    document.documentElement.classList.toggle("dark", dark);
    var b = $("loginThemeBtn");
    if (b) { b.dataset.mode = mode; b.title = t("th.title", { t: THEME_NAME[mode] }); b.setAttribute("aria-label", b.title); }
  }
  function cycleTheme() {
    var cur = themeMode();
    var next = THEME_ORDER[(THEME_ORDER.indexOf(cur) + 1) % THEME_ORDER.length];
    window.__themeParam = null;
    if (next === "auto") localStorage.removeItem(THEME_KEY);
    else localStorage.setItem(THEME_KEY, next);
    applyTheme();
    showErr(t("msg.switchedTheme", { t: THEME_NAME[next] }));
    setTimeout(function () { showErr(""); }, 1800);
  }
  var tb = $("loginThemeBtn"); if (tb) tb.onclick = cycleTheme;
  if (mq) {
    var onScheme = mq.addEventListener ? mq.addEventListener.bind(mq) : mq.addListener.bind(mq);
    onScheme("change", function () { if ((localStorage.getItem(THEME_KEY) || "auto") === "auto") applyTheme(); });
  }
  applyTheme();

  // ---------- 语言 ----------
  (function () {
    var sel = $("langSel"); if (!sel) return;
    var full = [], fb = [];
    I18N.LANGS.forEach(function (l) { (l.full ? full : fb).push(l); });
    function group(list, label) {
      if (!list.length) return;
      var g = document.createElement("optgroup"); g.label = label;
      list.forEach(function (l) {
        var o = document.createElement("option"); o.value = l.id; o.textContent = l.name; g.appendChild(o);
      });
      sel.appendChild(g);
    }
    group(full, t("opt.fullLang"));
    group(fb, t("opt.fallbackLang"));
    sel.value = I18N.lang;
    sel.onchange = function () { I18N.setLang(sel.value);
      // 保留 next / reason，重新渲染文案
      var p = new URLSearchParams(location.search);
      p.delete("lang");
      location.replace("/web/index.html");
    };
  })();

  // ---------- 会话 / 登录（新启年 SSO 统一认证）----------
  var SSO_BASE = "https://sso.newera2625.top";
  function ssoLogin(next) {
    var abs = location.origin + (next || "/web/index.html");
    return SSO_BASE + "/login?redirect=" + encodeURIComponent(abs);
  }
  async function tryAuto() {
    try {
      var r = await fetch(apiBase() + "/api/auth/me", { credentials: "same-origin" });
      var d = await r.json();
      if (d.ok) { location.replace(NEXT); return; }
      if (d.error === "not_admin") { showErr("当前新启年账号没有管理员权限"); return; }
    } catch (e) { /* 未登录，等待跳转 SSO */ }
    if (REASON) showErr(t("msg." + REASON) || REASON);
  }
  function doLogin() { location.replace(ssoLogin(NEXT)); }
  $("btnLogin").onclick = doLogin;

  // 已登录直接进控制台；未登录交给 SSO 登录页（Cookie 全站共享）
  tryAuto();
  setTimeout(function () { tryAuto(); }, 0);
})();
