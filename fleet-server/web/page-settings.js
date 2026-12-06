/* 系统设置页 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, api = SE.api;

  function syncServerName() {
    api("/api/settings").then(function (d) { if (d.ok) $("srvName").value = d.serverName || ""; });
  }

  function render() {
    $("apiBase").value = SE.getApi();
    syncServerName();
  }

  function mount() {
    $("btnSaveApi").onclick = function () {
      var v = $("apiBase").value.trim().replace(/\/+$/, "");
      SE.setApi(v); SE.toast(t("msg.savedReconn")); SE.refreshAll();
    };
    $("btnSaveSrv").onclick = async function () {
      var d = await api("/api/settings", { method: "PUT", body: JSON.stringify({ serverName: $("srvName").value.trim() }) });
      SE.toast(d.ok ? t("msg.saved") : t("msg.saveFail"));
    };
  }

  SE.register("settings", { mount: mount, render: render });
})();
