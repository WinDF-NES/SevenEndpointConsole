/* 设备管理页 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc, rel = SE.rel;

  function renderDevices() {
    var tb = $("devTable").querySelector("tbody");
    if (!SE.team || !SE.detail) {
      $("devCount").textContent = t("devices.countV", { n: 0 });
      tb.innerHTML = '<tr><td colspan="6" class="empty">' + t("devices.emptySel") + '</td></tr>'; return;
    }
    var ms = SE.detail.members || [];
    $("devCount").textContent = t("devices.countV", { n: ms.length });
    if (!ms.length) { tb.innerHTML = '<tr><td colspan="6" class="empty">' + t("devices.empty") + '</td></tr>'; return; }
    tb.innerHTML = ms.map(function (m) {
      var on = m.online === true;
      return "<tr><td><b>" + esc(m.deviceName) + "</b></td>" +
        "<td><span class='status-pill " + (on ? "on" : "") + "'><i class='d'></i>" + esc(on ? t("stat.online") : t("st.off")) + "</span></td>" +
        "<td>" + esc(m.ip || "—") + "</td><td>" + esc(rel(m.joinedAt)) + "</td><td>" + esc(rel(m.lastSeen)) + "</td>" +
        "<td><button class='btn small danger' data-dev='" + esc(m.deviceId) + "'>" + t("act.remove") + "</button></td></tr>";
    }).join("");
  }

  function mount() {
    $("devTable").addEventListener("click", async function (e) {
      var b = e.target.closest("button[data-dev]"); if (!b) return;
      SE.uiConfirm(t("devices.rmTitle"), t("devices.rmBody"), async function () {
        var d = await SE.post("/api/teams/" + SE.team + "/remove", { deviceId: b.dataset.dev });
        if (d.ok) { SE.toast(t("msg.removed"), "ok"); await SE.loadDetail(SE.team); await SE.loadTeams(); renderDevices(); }
        else SE.toast(d.error || t("msg.rmFail"), "err");
      });
    });
  }

  SE.register("devices", { mount: mount, render: renderDevices });
})();
