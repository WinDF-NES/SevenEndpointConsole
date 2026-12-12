/* 全局策略页（按设备独立保存） */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t;
  var curDid = "";

  function renderPolicy() {
    curDid = SE.devicePicker("policy", "devSel", function () { renderPolicy(); });
    var pol = SE.policyOf(curDid) || {};
    $("polEnabled").checked = pol.enabled !== false;
    $("polScan").checked = pol.allowScan !== false;
    $("polCommands").checked = pol.allowCommands !== false;
    $("polView").checked = pol.allowView !== false;
    $("polControl").checked = pol.allowControl !== false;
    $("polSilent").checked = !!pol.silentMode;
    $("polNote").value = pol.note || "";
  }

  function mount() {
    $("btnSavePolicy").onclick = async function () {
      if (!curDid) { SE.toast(t("devSel.none"), "err"); return; }
      var d = await SE.api("/api/teams/" + encodeURIComponent(SE.team) + "/policy", { method: "PUT", body: JSON.stringify({
        deviceId: curDid,
        enabled: $("polEnabled").checked, allowScan: $("polScan").checked,
        allowCommands: $("polCommands").checked, allowView: $("polView").checked,
        allowControl: $("polControl").checked, silentMode: $("polSilent").checked,
        note: $("polNote").value.trim() }) });
      if (d.ok) {
        if (SE.mine && SE.mine.policies) SE.mine.policies[curDid] = d.policy;
        $("policySaved").hidden = false;
        setTimeout(function () { $("policySaved").hidden = true; }, 2000);
        SE.toast(t("msg.policySaved"));
      } else SE.toast(d.error || t("msg.saveFail"), "err");
    };
  }

  SE.register("policy", { mount: mount, render: renderPolicy });
})();
