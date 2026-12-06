/* 日志审计页 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc, rel = SE.rel, api = SE.api;
  var LOG_PAGE = 0, LOGS_CACHE = [];

  function renderLogs() {
    api("/api/activity?limit=500").then(function (d) {
      LOGS_CACHE = d.logs || [];
      var tb = $("logTable").querySelector("tbody");
      if (!LOGS_CACHE.length) { tb.innerHTML = '<tr><td colspan="6" class="empty">' + t("logs.none") + '</td></tr>'; $("logPager").innerHTML = ""; return; }
      if (LOG_PAGE * SE.PAGE_SIZE >= LOGS_CACHE.length) LOG_PAGE = 0;
      var slice = LOGS_CACHE.slice(LOG_PAGE * SE.PAGE_SIZE, (LOG_PAGE + 1) * SE.PAGE_SIZE);
      tb.innerHTML = slice.map(function (l) {
        return "<tr><td>" + esc(rel(l.time)) + "</td>" +
          "<td><span class='level-tag " + esc(l.level) + "'>" + esc(l.level) + "</span></td>" +
          "<td>" + esc(l.action) + "</td><td>" + esc(l.detail) + "</td>" +
          "<td>" + esc(l.team || "—") + "</td><td>" + esc(l.device || "—") + "</td></tr>";
      }).join("");
      SE.renderPager($("logPager"), LOGS_CACHE.length, LOG_PAGE, function (p) { LOG_PAGE = p; renderLogs(); });
    });
  }

  function mount() {
    $("btnClearLogs").onclick = function () {
      SE.uiConfirm(t("logs.clearTitle"), t("logs.clearBody"), async function () {
        await SE.post("/api/clearlogs", {}); LOG_PAGE = 0; SE.toast(t("msg.cleared"), "ok"); renderLogs();
      });
    };
  }

  SE.register("logs", { mount: mount, render: renderLogs });
})();
