/* 退出审批页 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc, rel = SE.rel;

  function renderLeaves() {
    var tb = $("leaveTable").querySelector("tbody");
    var reqs = SE.detail && (SE.detail.requests || []).filter(function (r) { return r.status === "pending" && r.type === "leave"; }) || [];
    $("leaveCount").textContent = t("req.countV", { n: reqs.length });
    if (!SE.team) { tb.innerHTML = '<tr><td colspan="5" class="empty">' + t("devices.emptySel") + '</td></tr>'; return; }
    if (!reqs.length) { tb.innerHTML = '<tr><td colspan="5" class="empty">' + t("leaves.none") + '</td></tr>'; return; }
    tb.innerHTML = reqs.map(function (r) {
      return "<tr><td><b>" + esc(r.deviceName) + "</b></td>" +
        "<td class='verify-code'>" + esc(r.verificationCode) + "</td>" +
        "<td>" + esc(r.ip || "—") + "</td><td>" + esc(rel(r.createdAt)) + "</td>" +
        "<td><button class='btn small' data-rej='" + esc(r.id) + "'>" + t("act.dismiss") + "</button></td></tr>";
    }).join("");
  }

  function mount() {
    $("leaveTable").addEventListener("click", async function (e) {
      var b = e.target.closest("button[data-rej]"); if (!b) return;
      await SE.post("/api/teams/" + SE.team + "/reject", { requestId: b.dataset.rej });
      SE.toast(t("msg.rejected"), "ok");
      await SE.loadDetail(SE.team); await SE.loadTeams();
      renderLeaves();
    });
  }

  SE.register("leaves", { mount: mount, render: renderLeaves });
})();
