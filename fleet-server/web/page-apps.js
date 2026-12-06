/* 软件管控页 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc;

  function renderApps() {
    var box = $("appList");
    var pol = SE.detail && SE.detail.policy ? SE.detail.policy : { blockedApps: [] };
    var apps = pol.blockedApps || [];
    $("appCount").textContent = t("apps.countV", { n: apps.length });
    if (!apps.length) { box.innerHTML = '<span class="empty" style="padding:4px">' + t("apps.none") + '</span>'; return; }
    box.innerHTML = apps.map(function (a) {
      return "<span class='chip'>" + esc(a) + "<span class='x' data-app='" + esc(a) + "'>×</span></span>";
    }).join("");
  }

  function mount() {
    $("appList").addEventListener("click", async function (e) {
      var x = e.target.closest(".x"); if (!x || !SE.team) return;
      var apps = (SE.detail.policy.blockedApps || []).filter(function (a) { return a !== x.dataset.app; });
      var d = await SE.api("/api/teams/" + SE.team + "/policy", { method: "PUT", body: JSON.stringify({ blockedApps: apps }) });
      if (d.ok) { SE.detail.policy = d.policy; renderApps(); SE.toast(t("msg.removed")); }
    });
    $("btnAddApp").onclick = async function () {
      var a = $("newApp").value.trim().toLowerCase().replace(/\.exe$/i, "");
      if (!a) { SE.toast(t("msg.procNameReq"), "err"); return; }
      if (!SE.team) { SE.toast(t("msg.selTeam"), "err"); return; }
      if (!SE.detail) await SE.loadDetail(SE.team);
      var apps = (SE.detail.policy && SE.detail.policy.blockedApps || []).slice();
      if (apps.indexOf(a) >= 0) { SE.toast(t("msg.inList")); return; }
      apps.push(a);
      var d = await SE.api("/api/teams/" + SE.team + "/policy", { method: "PUT", body: JSON.stringify({ blockedApps: apps }) });
      if (d.ok) { SE.detail.policy = d.policy; $("newApp").value = ""; renderApps(); SE.toast(t("msg.added", { a: a }), "ok"); }
      else SE.toast(d.error || t("msg.addFail"), "err");
    };
    $("newApp").addEventListener("keydown", function (e) { if (e.key === "Enter") $("btnAddApp").click(); });
  }

  SE.register("apps", { mount: mount, render: renderApps });
})();
