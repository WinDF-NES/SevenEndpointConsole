/* 新启年 · 官网语言偏好（跨子域 Cookie，全站所有页面统一）
 * 规则：未选择过 → 默认简体中文；用户选过一次 → 所有页面都用该语言。
 * Cookie: xqn_lang（Domain=.newera2625.top），服务端 / 也会读它做默认跳转。
 */
(function () {
  "use strict";
  var KEY = "xqn_lang";
  var DIRS = ["zh", "zh-tw", "en-us", "ja", "ru", "es", "ko", "fr", "de", "it",
              "pt-br", "vi", "th", "id", "pl", "tr", "ar"];

  function readCookie() {
    try {
      var m = document.cookie.match(/(?:^|;\s*)xqn_lang=([^;]+)/);
      return m ? decodeURIComponent(m[1]) : "";
    } catch (e) { return ""; }
  }
  function writeCookie(v) {
    try {
      document.cookie = KEY + "=" + encodeURIComponent(v) +
        "; path=/; domain=.newera2625.top; max-age=31536000; samesite=lax";
    } catch (e) { }
    try { localStorage.setItem(KEY, v); } catch (e) { }
  }

  function curDir() {
    var seg = location.pathname.split("/").filter(Boolean);
    return (seg.length && DIRS.indexOf(seg[0].toLowerCase()) >= 0) ? seg[0].toLowerCase() : "en";
  }
  function toPath(dir) {
    var seg = location.pathname.split("/").filter(Boolean);
    if (seg.length && DIRS.indexOf(seg[0].toLowerCase()) >= 0) seg.shift();
    var tail = seg.join("/");
    if (dir === "en") return "/" + (tail || "index.html");
    return "/" + dir + "/" + tail;
  }

  // 搜索引擎爬虫不做跳转，保证多语言页面可被收录
  var isBot = /bot|crawl|spider|slurp|bingpreview|facebookexternalhit|embedly|preview|headless/i
    .test((navigator.userAgent || "") + " " + (navigator.webdriver ? "headless" : ""));

  function desired() {
    var c = readCookie();
    if (c) return c.toLowerCase();
    try { var s = localStorage.getItem(KEY); if (s) return s.toLowerCase(); } catch (e) { }
    return "zh";
  }

  try {
    if (!isBot && !/^\/(api|web)/.test(location.pathname)) {
      var want = desired();
      var cur = curDir();
      if (want !== cur) {
        var target = toPath(want);
        if (target && target !== location.pathname) {
          location.replace(target + location.search + location.hash);
          return;
        }
      }
      if (!readCookie()) writeCookie(want);   // 首次记下默认，便于其它页面/控制台统一
    }
  } catch (e) { }

  // 用户点击语言切换链接时记住选择
  document.addEventListener("click", function (ev) {
    var a = ev.target && ev.target.closest ? ev.target.closest("a[href]") : null;
    if (!a) return;
    var href = a.getAttribute("href") || "";
    var target = "";
    if (/\.\.\/index\.html(\?|#|$)/.test(href)) {
      target = "en";
    } else {
      var m = href.match(/(?:^|\/)(zh-tw|en-us|pt-br|zh|ja|ru|es|ko|fr|de|it|vi|th|id|pl|tr|ar)\//i);
      if (m) target = m[1].toLowerCase();
    }
    if (target) writeCookie(target);
  }, true);

  // 暴露给控制台等页面复用
  window.XQNLang = { read: readCookie, write: writeCookie, desired: desired, dirs: DIRS };
})();
