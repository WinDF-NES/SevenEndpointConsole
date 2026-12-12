/* 软件管控页（按设备保存） */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc;
  var curDid = "";

  function renderApps() {
    curDid = SE.devicePicker("apps", "devSel", function () { renderApps(); });
    var box = $("appList");
    var pol = SE.policyOf(curDid) || {};
    var apps = pol.blockedApps || [];
    $("appCount").textContent = t("apps.countV", { n: apps.length });
    if (!apps.length) { box.innerHTML = '<span class="empty" style="padding:4px">' + t("apps.none") + '</span>'; return; }
    box.innerHTML = apps.map(function (a) {
      return "<span class='chip'>" + esc(a) + "<span class='x' data-app='" + esc(a) + "'>×</span></span>";
    }).join("");
  }

  function mount() {
    $("appList").addEventListener("click", async function (e) {
      var x = e.target.closest(".x"); if (!x || !curDid) return;
      var pol = SE.policyOf(curDid) || {};
      var apps = (pol.blockedApps || []).filter(function (a) { return a !== x.dataset.app; });
      var d = await SE.api("/api/teams/" + encodeURIComponent(SE.team) + "/policy", { method: "PUT", body: JSON.stringify({ deviceId: curDid, blockedApps: apps }) });
      if (d.ok) { if (SE.mine && SE.mine.policies) SE.mine.policies[curDid] = d.policy; renderApps(); SE.toast(t("msg.removed")); }
    });
    $("btnAddApp").onclick = async function () {
      var a = $("newApp").value.trim().toLowerCase().replace(/\.exe$/i, "");
      if (!a) { SE.toast(t("msg.procNameReq"), "err"); return; }
      if (!curDid) { SE.toast(t("devSel.none"), "err"); return; }
      var pol = SE.policyOf(curDid) || {};
      var apps = (pol.blockedApps || []).slice();
      if (apps.indexOf(a) >= 0) { SE.toast(t("msg.inList")); return; }
      apps.push(a);
      var d = await SE.api("/api/teams/" + encodeURIComponent(SE.team) + "/policy", { method: "PUT", body: JSON.stringify({ deviceId: curDid, blockedApps: apps }) });
      if (d.ok) {
        if (SE.mine && SE.mine.policies) SE.mine.policies[curDid] = d.policy;
        $("newApp").value = ""; renderApps(); SE.toast(t("msg.added", { a: a }), "ok");
      } else SE.toast(d.error || t("msg.addFail"), "err");
    };
    $("newApp").addEventListener("keydown", function (e) { if (e.key === "Enter") $("btnAddApp").click(); });
  }

  SE.register("apps", { mount: mount, render: renderApps });
})();
