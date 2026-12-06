/* 命令历史页 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc, rel = SE.rel;
  var HIST_PAGE = 0;

  function renderHistory() {
    var tb = $("histTable").querySelector("tbody");
    var cmds = SE.detail && SE.detail.commands || [];
    $("histCount").textContent = t("req.countV", { n: cmds.length });
    if (!cmds.length) { tb.innerHTML = '<tr><td colspan="6" class="empty">' + t("hist.none") + '</td></tr>'; $("histPager").innerHTML = ""; return; }
    var slice = cmds.slice(HIST_PAGE * SE.PAGE_SIZE, (HIST_PAGE + 1) * SE.PAGE_SIZE);
    tb.innerHTML = slice.map(function (c) {
      var st = c.status === "pending" ? "pending" : (c.status === "done" ? "on" : "");
      return "<tr><td>" + esc(rel(c.createdAt)) + "</td><td>" + esc(t("ct." + c.type)) + "</td>" +
        "<td>" + esc(c.text || "—") + "</td><td>" + esc(c.deviceId === "all" ? t("opt.all") : (c.deviceId || t("opt.all"))) + "</td>" +
        "<td><span class='status-pill " + st + "'><i class='d'></i>" + esc(t("st." + c.status)) + "</span></td>" +
        "<td>" + esc(c.result || "—") + "</td></tr>";
    }).join("");
    SE.renderPager($("histPager"), cmds.length, HIST_PAGE, function (p) { HIST_PAGE = p; renderHistory(); });
  }

  SE.register("history", { render: renderHistory });
})();
