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
    if (!raw) return "/";
    // 仅允许站内绝对路径，禁止协议相对地址与登录页自身（防开放重定向/循环）
    if (raw.charAt(0) !== "/" || raw.charAt(1) === "/") return "/";
    if (/(^|\/)login\.html/.test(raw)) return "/";
    return raw;
  }
  var NEXT = safeNext(qs.get("next"));
  var REASON = qs.get("reason") || "";

  function showErr(msg) {
    var err = $("loginErr");
    if (msg) { err.textContent = msg; err.hidden = false; }
    else err.hidden = true;
  }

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
    var b = $("loginThemeBtn");
    if (b) { b.textContent = THEME_ICON[mode]; b.title = t("th.title", { t: THEME_NAME[mode] }); }
  }
  function cycleTheme() {
    var cur = themeMode();
    var next = THEME_ORDER[(THEME_ORDER.indexOf(cur) + 1) % THEME_ORDER.length];
    localStorage.setItem(THEME_KEY, next); applyTheme();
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
      location.replace("/web/login.html?" + p.toString());
    };
  })();

  // ---------- 会话 / 登录 ----------
  async function tryAuto() {
    var token = localStorage.getItem("se_token") || "";
    if (!token) { if (REASON) showErr(t("msg." + REASON) || REASON); return; }
    try {
      var r = await fetch(apiBase() + "/api/auth/me", { headers: { "X-Auth-Token": token } });
      var d = await r.json();
      if (d.ok) { location.replace(NEXT); return; }
    } catch (e) { /* 忽略，落回登录表单 */ }
    localStorage.removeItem("se_token"); localStorage.removeItem("se_user");
    if (REASON) showErr(t("msg." + REASON) || REASON);
  }

  async function doLogin() {
    var u = $("loginUser").value.trim(), p = $("loginPwd").value;
    if (!u || !p) { showErr(t("msg.fillLogin")); return; }
    showErr("");
    var btn = $("btnLogin"); btn.disabled = true; btn.textContent = t("msg.loggingIn");
    try {
      var r = await fetch(apiBase() + "/api/auth/login", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ username: u, password: p })
      });
      var d = await r.json();
      if (d.ok) {
        localStorage.setItem("se_token", d.token);
        localStorage.setItem("se_user", d.username);
        location.replace(NEXT);
        return;
      }
      showErr(d.error || t("msg.loginFail"));
    } catch (e) {
      showErr(t("msg.connFail", { e: e.message }));
    }
    btn.disabled = false; btn.textContent = t("login.btn");
  }

  $("btnLogin").onclick = doLogin;
  $("loginPwd").addEventListener("keydown", function (e) { if (e.key === "Enter") doLogin(); });
  $("loginUser").addEventListener("keydown", function (e) { if (e.key === "Enter") $("loginPwd").focus(); });

  tryAuto();
  setTimeout(function () { $("loginUser").focus(); }, 50);
})();
