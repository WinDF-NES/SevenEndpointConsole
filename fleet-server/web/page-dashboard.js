/* 概览页 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc, rel = SE.rel, api = SE.api;

  function renderDashActivity() {
    api("/api/activity?limit=8").then(function (d) {
      var box = $("dashActivity"); if (!box) return;
      var logs = d.logs || [];
      if (!logs.length) { box.innerHTML = '<div class="empty">' + t("dash.none") + "</div>"; return; }
      box.innerHTML = logs.map(function (l) {
        return "<div class='activity-item'><div class='a-time'>" + esc(rel((l.time || "").slice(11))) + "</div>" +
          "<div class='a-body'><div class='a-action'>" + esc(l.action) +
          "<span class='level-tag " + esc(l.level) + "'>" + esc(l.level) + "</span></div>" +
          "<div class='a-detail'>" + esc(l.detail) + (l.device ? " · " + esc(l.device) : "") + "</div></div></div>";
      }).join("");
    });
  }

  function render() {
    var now = new Date(), h = now.getHours();
    var hi = h < 6 ? t("g.night") : h < 11 ? t("g.morning") : h < 13 ? t("g.noon") : h < 18 ? t("g.afternoon") : t("g.evening");
    $("welcomeHi").textContent = t("g.hi", { hi: hi, user: SE.user });
    var wk = t("wk");
    $("welcomeDate").textContent = t("g.date", { y: now.getFullYear(), m: now.getMonth() + 1,
      d: now.getDate(), w: wk[now.getDay()], wk: wk[now.getDay()] });
    renderDashActivity();
  }

  SE.register("dashboard", { render: render });
})();
