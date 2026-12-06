/* 全局策略页 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t;

  function defaultPolicy() { return { enabled: true, allowScan: true, allowCommands: true, allowView: true, allowControl: true, silentMode: false }; }

  function renderPolicy() {
    var pol = SE.detail && SE.detail.policy ? SE.detail.policy : defaultPolicy();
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
      if (!SE.team) { SE.toast(t("msg.selTeam")); return; }
      var d = await SE.api("/api/teams/" + SE.team + "/policy", { method: "PUT", body: JSON.stringify({
        enabled: $("polEnabled").checked, allowScan: $("polScan").checked,
        allowCommands: $("polCommands").checked, allowView: $("polView").checked,
        allowControl: $("polControl").checked, silentMode: $("polSilent").checked,
        note: $("polNote").value.trim() }) });
      if (d.ok) { SE.detail.policy = d.policy; $("policySaved").hidden = false;
        setTimeout(function () { $("policySaved").hidden = true; }, 2000); SE.toast(t("msg.policySaved")); }
    };
  }

  SE.register("policy", { mount: mount, render: renderPolicy });
})();
