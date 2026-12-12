/* 概览：我的设备统计 + 待审批 + 设备列表 + 最近活动 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc;

  function statusBadge(on) {
    return '<span class="pill ' + (on ? "ok" : "off") + '">' +
      (on ? t("st.online") : t("st.offline")) + "</span>";
  }

  function render() {
    var m = SE.mine; if (!m) return;
    var devs = m.members || [];
    var on = devs.filter(function (d) { return d.online; }).length;
    var shares = (m.shares || []).filter(function (s) { return s.active; });
    var bound = shares.reduce(function (s, x) { return s + (x.bindings || 0); }, 0);

    var h = new Date().getHours();
    var hi = h < 6 ? t("g.night") : h < 11 ? t("g.morning") : h < 13 ? t("g.noon") : h < 18 ? t("g.afternoon") : t("g.evening");
    if ($("welcomeHi")) $("welcomeHi").textContent = t("g.hi", { user: SE.user, hi: hi });
    if ($("welcomeDate")) {
      var d = new Date(), wk = t("wk");
      $("welcomeDate").textContent = t("g.date", { y: d.getFullYear(), m: d.getMonth() + 1,
        d: d.getDate(), w: wk[d.getDay()], wk: wk[d.getDay()] });
    }
    $("stDevices").textContent = devs.length;
    $("stOnline").textContent = on;
    $("stOffline").textContent = devs.length - on;
    $("stBound").textContent = bound;
    if ($("devCount")) $("devCount").textContent = devs.length ? devs.length + " 台" : "";

    var pending = (m.requests || []).filter(function (r) { return r.status === "pending"; });
    var pp = $("pendingPanel");
    if (pp) {
      pp.hidden = pending.length === 0;
      if (pending.length) {
        $("pendingRows").innerHTML = pending.map(function (r) {
          return "<tr><td>" + esc(r.deviceName) + "</td><td>" +
            (r.type === "leave" ? "退出" : "加入") + "</td><td><code class='code-inline'>" +
            esc(r.verificationCode) + "</code></td><td>" + esc(r.ip || "—") + "</td><td>" + esc(r.createdAt) + "</td></tr>";
        }).join("");
      }
    }

    var rows = devs.length ? devs.map(function (d) {
      var sc = shares.filter(function (s) { return s.deviceId === d.deviceId; }).length;
      return "<tr><td>" + statusBadge(d.online) + "</td><td><strong>" + esc(d.deviceName) + "</strong></td><td>" +
        esc(d.ip || "—") + "</td><td>" + esc(SE.rel(d.lastSeen)) + "</td><td>" +
        (sc ? "<span class='pill blue'>" + sc + " 个分享</span>" : "<span class='muted'>—</span>") +
        "</td><td><button class='btn small ghost' data-goto='devices'>管理</button></td></tr>";
    }).join("") : "<tr><td colspan='6' class='empty'>还没有设备，去「我的设备」查看绑定方法</td></tr>";
    $("overviewDevices").innerHTML = rows;
  }

  SE.register("dashboard", { render: render });
})();
