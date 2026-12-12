/* 功能限制页（按设备保存） */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc;
  var curDid = "";
  var FEATURES = [
    { tag: "dash", name: "概览仪表盘" }, { tag: "notis", name: "通知中心" },
    { tag: "events", name: "事件记录" }, { tag: "inter", name: "拦截记录" },
    { tag: "quar", name: "隔离区" }, { tag: "chains", name: "攻击链" },
    { tag: "logs", name: "日志" }, { tag: "fleet", name: "集控中心" },
    { tag: "scan", name: "病毒扫描" }, { tag: "cloud", name: "云端扫描" },
    { tag: "perm", name: "权限管理" }, { tag: "cleanup", name: "垃圾清理" },
    { tag: "boost", name: "性能优化" }, { tag: "store", name: "插件商店" },
    { tag: "plugins", name: "插件管理" }, { tag: "set", name: "设置" },
    { tag: "about", name: "关于" }
  ];

  function renderFeatures() {
    curDid = SE.devicePicker("features", "devSel", function () { renderFeatures(); });
    if ($("policyLockBar")) $("policyLockBar").hidden = true;
    var grid = $("featureGrid");
    var pol = SE.policyOf(curDid) || {};
    var dis = pol.disabledFeatures || [];
    grid.innerHTML = FEATURES.map(function (f) {
      var off = dis.indexOf(f.tag) >= 0;
      return "<div class='feature-item " + (off ? "disabled" : "") + "'>" +
        "<div><div class='f-name'>" + esc(t("f." + f.tag)) + "</div><div class='f-tag'>" + esc(f.tag) + "</div></div>" +
        "<input type='checkbox' class='switch' data-feat='" + f.tag + "' " + (off ? "" : "checked") + "></div>";
    }).join("");
  }

  async function saveFeatures() {
    if (!curDid) return;
    var dis = [];
    $("featureGrid").querySelectorAll("input[data-feat]").forEach(function (i) { if (!i.checked) dis.push(i.dataset.feat); });
    var d = await SE.api("/api/teams/" + encodeURIComponent(SE.team) + "/policy", { method: "PUT", body: JSON.stringify({ deviceId: curDid, disabledFeatures: dis }) });
    if (d.ok) {
      if (SE.mine && SE.mine.policies) SE.mine.policies[curDid] = d.policy;
      SE.toast(t("msg.featSaved", { n: dis.length })); renderFeatures();
    } else SE.toast(d.error || t("msg.saveFail"));
  }

  function mount() { $("featureGrid").addEventListener("change", saveFeatures); }

  SE.register("features", { mount: mount, render: renderFeatures });
})();
