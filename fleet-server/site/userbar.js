/* 新启年 · 官网右上角用户区（头像 / 登录 / 个人中心 / 控制台 / 退出）
 * - 已登录：显示 SSO 头像 + 昵称，点击弹出「个人中心 / 控制台 / 退出登录」
 * - 未登录：显示「登录」按钮，点击跳 SSO 登录并回跳当前页
 * - 文档导航后会追加「控制台」入口，仅登录后显示
 */
(function () {
  "use strict";
  var SSO = "https://sso.newera2625.top";

  var LANG = (document.documentElement.lang || "zh-CN").toLowerCase();
  var TXT = (LANG.indexOf("zh") === 0)
    ? (LANG.indexOf("tw") >= 0
      ? { login: "登入", console: "控制台", profile: "個人中心", logout: "登出" }
      : { login: "登录", console: "控制台", profile: "个人中心", logout: "退出登录" })
    : { login: "Sign in", console: "Console", profile: "Profile", logout: "Sign out" };

  var CSS = [
    ".xqn-user{position:relative;display:inline-flex;align-items:center;margin-left:10px}",
    ".xqn-user-btn{display:inline-flex;align-items:center;gap:8px;background:none;border:1px solid var(--line,#d7dfd6);border-radius:999px;padding:3px 11px 3px 4px;cursor:pointer;color:inherit;font:inherit;line-height:1}",
    ".xqn-user-btn:hover{border-color:var(--green,#188a4c)}",
    ".xqn-avatar{width:26px;height:26px;border-radius:50%;overflow:hidden;background:linear-gradient(135deg,var(--green,#188a4c),#0f6b3a);display:inline-flex;align-items:center;justify-content:center;color:#fff;flex:0 0 auto}",
    ".xqn-avatar img{width:100%;height:100%;object-fit:cover;display:block}",
    ".xqn-avatar svg{width:62%;height:62%;opacity:.95}",
    ".xqn-name{font-size:.85rem;font-weight:600;max-width:8.5em;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}",
    ".xqn-menu{position:absolute;right:0;top:calc(100% + 9px);background:#fff;border:1px solid var(--line,#d7dfd6);border-radius:12px;min-width:198px;padding:7px;box-shadow:0 14px 34px rgba(15,25,20,.16);z-index:90}",
    ".xqn-menu[hidden]{display:none}",
    "html[data-theme=dark] .xqn-menu{background:#16211b;border-color:#344239;color:#e8efe9;box-shadow:0 14px 34px rgba(0,0,0,.5)}",
    ".xqn-head{display:flex;gap:10px;align-items:center;padding:9px 9px 11px;border-bottom:1px solid var(--line,#d7dfd6)}",
    "html[data-theme=dark] .xqn-head{border-color:#2a3a30}",
    ".xqn-head .xqn-avatar{width:38px;height:38px}",
    ".xqn-head-name{font-size:.92rem;font-weight:700;line-height:1.25}",
    ".xqn-head-sub{font-size:.74rem;color:var(--muted,#526158);margin-top:2px}",
    ".xqn-item{display:block;padding:9px 10px;border-radius:8px;font-size:.87rem;color:inherit;text-decoration:none;cursor:pointer;background:none;border:0;width:100%;text-align:left;font-family:inherit;margin:2px 0}",
    ".xqn-item:hover{background:rgba(24,138,76,.12)}",
    ".xqn-item.danger{color:#c0392b}",
    ".xqn-login{display:inline-block;padding:6px 15px;border:1px solid var(--green,#188a4c);border-radius:999px;color:var(--green,#188a4c);font-size:.85rem;font-weight:700;text-decoration:none;white-space:nowrap}",
    ".xqn-login:hover{background:var(--green,#188a4c);color:#fff}",
    ".xqn-console{font-weight:700;color:var(--green,#188a4c);text-decoration:none;font-size:.89rem;white-space:nowrap;margin-left:2px}",
    ".xqn-console:hover{text-decoration:underline;text-underline-offset:4px}",
    "@media(max-width:700px){.xqn-name{display:none}.xqn-user-btn{padding:3px}}"
  ].join("");

  function addStyle() {
    if (document.getElementById("xqn-user-css")) return;
    var s = document.createElement("style");
    s.id = "xqn-user-css";
    s.textContent = CSS;
    (document.head || document.documentElement).appendChild(s);
  }

  function avatarNode(user, big) {
    var a = document.createElement("span");
    a.className = "xqn-avatar" + (big ? " xqn-avatar-big" : "");
    if (user && user.avatar) {
      var img = document.createElement("img");
      img.src = user.avatar;
      img.alt = (user.nickname || user.username || "");
      a.appendChild(img);
    } else {
      a.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" d="M12 11.4a4.2 4.2 0 1 0 0-8.4 4.2 4.2 0 0 0 0 8.4zm0 2.1c-4.1 0-7.4 2.05-7.4 4.6V20h14.8v-1.9c0-2.55-3.3-4.6-7.4-4.6z"/></svg>';
    }
    return a;
  }

  function closeAll(except) {
    document.querySelectorAll(".xqn-menu").forEach(function (m) {
      if (m !== except) m.hidden = true;
    });
  }

  function buildMenu(user) {
    var box = document.createElement("div");
    box.className = "xqn-user";

    var btn = document.createElement("button");
    btn.type = "button";
    btn.className = "xqn-user-btn";
    btn.setAttribute("aria-label", TXT.profile);
    btn.appendChild(avatarNode(user, false));
    var nm = document.createElement("span");
    nm.className = "xqn-name";
    nm.textContent = user.nickname || user.username || "";
    btn.appendChild(nm);
    box.appendChild(btn);

    var menu = document.createElement("div");
    menu.className = "xqn-menu";
    menu.hidden = true;

    var head = document.createElement("div");
    head.className = "xqn-head";
    head.appendChild(avatarNode(user, true));
    var info = document.createElement("div");
    var n1 = document.createElement("div"); n1.className = "xqn-head-name"; n1.textContent = user.nickname || user.username || "";
    var n2 = document.createElement("div"); n2.className = "xqn-head-sub"; n2.textContent = user.username ? ("@" + user.username) : "";
    info.appendChild(n1); info.appendChild(n2);
    head.appendChild(info);
    menu.appendChild(head);

    var profile = document.createElement("a");
    profile.className = "xqn-item";
    profile.href = "/web/profile.html";
    profile.textContent = TXT.profile;
    menu.appendChild(profile);

    if (user.is_admin) {
      var consoleItem = document.createElement("a");
      consoleItem.className = "xqn-item";
      consoleItem.href = "/web/";
      consoleItem.textContent = TXT.console;
      menu.appendChild(consoleItem);
    }

    var out = document.createElement("button");
    out.type = "button";
    out.className = "xqn-item danger";
    out.textContent = TXT.logout;
    out.onclick = function () {
      out.disabled = true;
      fetch(SSO + "/api/logout", { method: "POST", credentials: "include" })
        .catch(function () { })
        .then(function () { location.reload(); });
    };
    menu.appendChild(out);

    btn.onclick = function (e) {
      e.stopPropagation();
      var willOpen = menu.hidden;
      closeAll(menu);
      menu.hidden = !willOpen;
    };
    box.appendChild(menu);
    return box;
  }

  function buildLogin() {
    var a = document.createElement("a");
    a.className = "xqn-login";
    a.href = SSO + "/login?redirect=" + encodeURIComponent(location.href);
    a.textContent = TXT.login;
    var box = document.createElement("div");
    box.className = "xqn-user";
    box.appendChild(a);
    return box;
  }

  function render(data) {
    var logged = !!(data && data.logged_in && data.user);
    var user = logged ? data.user : null;

    document.querySelectorAll(".nav-end").forEach(function (nav) {
      var old = nav.querySelector(".web-console-link");
      if (old) old.style.display = "none";
      if (nav.querySelector(".xqn-user")) return;
      nav.appendChild(logged ? buildMenu(user) : buildLogin());
    });

    // 导航「文档」之后追加控制台入口（仅登录后显示）
    document.querySelectorAll('nav[aria-label="主导航"], header nav').forEach(function (nav) {
      if (nav.querySelector(".xqn-console")) return;
      var link = document.createElement("a");
      link.className = "xqn-console";
      link.href = "/web/";
      link.textContent = TXT.console;
      link.hidden = !logged;
      nav.appendChild(link);
    });

    document.addEventListener("click", function () { closeAll(); });
    document.addEventListener("keydown", function (e) { if (e.key === "Escape") closeAll(); });
  }

  function start() {
    addStyle();
    fetch("/api/whoami", { credentials: "same-origin" })
      .then(function (r) { return r.json(); })
      .then(function (d) { render(d); })
      .catch(function () { render(null); });
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", start);
  } else {
    start();
  }
})();
