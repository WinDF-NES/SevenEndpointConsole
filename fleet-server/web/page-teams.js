/* 团队管理页 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc, rel = SE.rel, api = SE.api, post = SE.post;

  function renderTeamTable() {
    var tb = $("teamTable").querySelector("tbody");
    $("teamCount").textContent = t("teams.countV", { n: SE.teams.length });
    if (!SE.teams.length) { tb.innerHTML = '<tr><td colspan="7" class="empty">' + t("teams.empty") + '</td></tr>'; return; }
    tb.innerHTML = SE.teams.map(function (tm) {
      return "<tr><td><b>" + esc(tm.name) + "</b></td><td class='code'>" + esc(tm.code) + "</td>" +
        "<td>" + tm.members + "</td><td>" + tm.online + "</td><td>" + tm.pending + "</td>" +
        "<td>" + esc(rel(tm.createdAt)) + "</td><td>" +
        "<button class='btn small' data-act='select' data-code='" + esc(tm.code) + "'>" + t("act.manage") + "</button> " +
        "<button class='btn small danger' data-act='delteam' data-code='" + esc(tm.code) + "'>" + t("act.del") + "</button></td></tr>";
    }).join("");
  }

  function mount() {
    $("teamTable").addEventListener("click", async function (e) {
      var b = e.target.closest("button[data-act]"); if (!b) return;
      if (b.dataset.act === "select") {
        SE.team = b.dataset.code; $("teamSelect").value = SE.team;
        await SE.loadDetail(SE.team); SE.toast(t("msg.switched", { c: SE.team })); SE.goto("devices");
      } else if (b.dataset.act === "delteam") {
        var name = (SE.teams.find(function (tm) { return tm.code === b.dataset.code; }) || {}).name || b.dataset.code;
        SE.uiConfirm(t("teams.delTitle"), t("teams.delBody", { name: name, code: b.dataset.code }), async function () {
          var d = await api("/api/teams/" + b.dataset.code, { method: "DELETE" });
          if (d.ok) { if (SE.team === b.dataset.code) SE.team = ""; SE.toast(t("msg.deleted"), "ok"); await SE.refreshAll(); }
          else SE.toast(d.error || t("msg.delFail"), "err");
        });
      }
    });
    $("btnCreateTeam").onclick = async function () {
      var name = $("newTeamName").value.trim(); if (!name) { SE.toast(t("msg.teamNameReq"), "err"); return; }
      var d = await post("/api/teams", { name: name });
      var box = $("createResult"); box.hidden = false;
      if (d.ok) {
        box.innerHTML = t("teams.created") + "<span class='code'>" + esc(d.code) + "</span>" + t("teams.send");
        $("newTeamName").value = ""; SE.toast(t("msg.teamCreated"), "ok");
        await SE.loadTeams(); SE.team = d.code; $("teamSelect").value = SE.team; await SE.loadDetail(SE.team);
      } else { box.textContent = d.error || t("msg.createFail"); SE.toast(d.error || t("msg.createFail"), "err"); }
    };
    $("newTeamName").addEventListener("keydown", function (e) { if (e.key === "Enter") $("btnCreateTeam").click(); });
  }

  SE.register("teams", { mount: mount, render: renderTeamTable });
})();
