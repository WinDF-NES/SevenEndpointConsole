/* 管理页（防杀 / 停用时段 / 全量远程配置） */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t;

  function renderManage() {
    var pol = SE.detail && SE.detail.policy ? SE.detail.policy : {};
    $("mgrAntiKill").checked = !!pol.antiKill;
    $("mgrQuietStart").value = pol.quietStart || "";
    $("mgrQuietEnd").value = pol.quietEnd || "";
    var cfg = pol.clientConfig || {};
    $("mgrCfgInterval").value = String(cfg.fleetIntervalSec || 2);
    $("cfgAutoRun").checked = cfg.autoRun === true;
    $("cfgUsbFloat").checked = cfg.usbFloat !== false;
    $("cfgUsbAutoScan").checked = cfg.usbAutoScan === true;
    $("cfgLanguage").value = cfg.language || "";
    $("cfgRegion").value = cfg.region || "";
    $("cfgTheme").value = cfg.theme || "";
    $("cfgBackdrop").value = cfg.backdrop || "";
    $("cfgAccent").value = cfg.accent || "";
    $("cfgCaveVisible").checked = cfg.caveVisible === true;
    $("cfgAccentFollowSystem").checked = cfg.accentFollowSystem === true;
    $("cfgAccentRainbow").checked = cfg.accentRainbow === true;
    $("cfgRainbowSpeed").value = cfg.rainbowSpeed ? String(cfg.rainbowSpeed) : "";
    $("cfgScanModel").value = cfg.scanModel || "";
    $("cfgScanMode").value = cfg.scanMode || "";
    $("cfgDecision").value = cfg.decision || "";
    $("cfgCloudEngine").checked = cfg.cloudEngine !== false;
    $("cfgCloudGuard").checked = cfg.cloudGuard !== false;
    $("cfgContextScan").checked = cfg.contextScan !== false;
    $("cfgDefenseMode").checked = cfg.defenseMode === true;
    $("cfgEnhancedMode").checked = cfg.enhancedMode !== false;
    $("cfgProcessProtect").checked = cfg.processProtect !== false;
    $("cfgFileProtect").checked = cfg.fileProtect !== false;
    $("cfgFileModifyMonitor").checked = cfg.fileModifyMonitor !== false;
    $("cfgPolicyAutoRepair").checked = cfg.policyAutoRepair !== false;
    $("cfgRuleRansom").checked = cfg.ruleRansom !== false;
    $("cfgRuleKeyboard").checked = cfg.ruleKeyboard !== false;
    $("cfgRuleSelfProtect").checked = cfg.ruleSelfProtect !== false;
    $("cfgRuleLockHarden").checked = cfg.ruleLockHarden !== false;
    $("cfgPermCam").checked = cfg.permCam === true;
    $("cfgPermMic").checked = cfg.permMic === true;
    $("cfgPermAutorun").checked = cfg.permAutorun === true;
    $("cfgPermNetwork").checked = cfg.permNetwork === true;
    $("cfgPermSystem").checked = cfg.permSystem === true;
    $("cfgPermAssoc").checked = cfg.permAssoc === true;
    $("cfgPermBrowser").checked = cfg.permBrowser === true;
    $("cfgPermTasks").checked = cfg.permTasks === true;
    $("cfgFailLimit").value = (cfg.failLimit !== undefined && cfg.failLimit !== null) ? String(cfg.failLimit) : "";
    $("cfgLockMinutes").value = (cfg.lockMinutes !== undefined && cfg.lockMinutes !== null) ? String(cfg.lockMinutes) : "";
  }

  function mount() {
    // 彩虹速度 1..20
    var rs = $("cfgRainbowSpeed");
    if (rs && !rs.options.length) for (var i = 1; i <= 20; i++) {
      var o = document.createElement("option"); o.value = String(i); o.textContent = String(i); rs.appendChild(o);
    }
    // 客户端语言下拉
    var lang = $("cfgLanguage");
    if (lang && !lang.options.length) {
      var g1 = document.createElement("optgroup"); g1.label = t("opt.fullLang");
      var g2 = document.createElement("optgroup"); g2.label = t("opt.fallbackLang");
      I18N.CLIENT_LANGS.forEach(function (p, i) {
        var o = document.createElement("option"); o.value = p[0]; o.textContent = p[1];
        (i < 18 ? g1 : g2).appendChild(o);
      });
      lang.appendChild(g1); lang.appendChild(g2);
    }
    $("btnSaveManage").onclick = async function () {
      if (!SE.team) { SE.toast(t("msg.selTeam")); return; }
      var qs = $("mgrQuietStart").value, qe = $("mgrQuietEnd").value;
      if ((qs && !qe) || (!qs && qe)) { SE.toast(t("msg.quietPair"), "err"); return; }
      var cfg = { fleetIntervalSec: parseInt($("mgrCfgInterval").value, 10) || 2 };
      cfg.autoRun = $("cfgAutoRun").checked;
      cfg.usbFloat = $("cfgUsbFloat").checked;
      cfg.usbAutoScan = $("cfgUsbAutoScan").checked;
      if ($("cfgLanguage").value) cfg.language = $("cfgLanguage").value;
      if ($("cfgRegion").value.trim()) cfg.region = $("cfgRegion").value.trim();
      if ($("cfgTheme").value) cfg.theme = $("cfgTheme").value;
      if ($("cfgBackdrop").value) cfg.backdrop = $("cfgBackdrop").value;
      if ($("cfgAccent").value.trim()) cfg.accent = $("cfgAccent").value.trim();
      cfg.caveVisible = $("cfgCaveVisible").checked;
      cfg.accentFollowSystem = $("cfgAccentFollowSystem").checked;
      cfg.accentRainbow = $("cfgAccentRainbow").checked;
      if ($("cfgRainbowSpeed").value) cfg.rainbowSpeed = parseInt($("cfgRainbowSpeed").value, 10);
      if ($("cfgScanModel").value) cfg.scanModel = $("cfgScanModel").value;
      if ($("cfgScanMode").value) cfg.scanMode = $("cfgScanMode").value;
      if ($("cfgDecision").value) cfg.decision = $("cfgDecision").value;
      cfg.cloudEngine = $("cfgCloudEngine").checked;
      cfg.cloudGuard = $("cfgCloudGuard").checked;
      cfg.contextScan = $("cfgContextScan").checked;
      cfg.defenseMode = $("cfgDefenseMode").checked;
      cfg.enhancedMode = $("cfgEnhancedMode").checked;
      cfg.processProtect = $("cfgProcessProtect").checked;
      cfg.fileProtect = $("cfgFileProtect").checked;
      cfg.fileModifyMonitor = $("cfgFileModifyMonitor").checked;
      cfg.policyAutoRepair = $("cfgPolicyAutoRepair").checked;
      cfg.ruleRansom = $("cfgRuleRansom").checked;
      cfg.ruleKeyboard = $("cfgRuleKeyboard").checked;
      cfg.ruleSelfProtect = $("cfgRuleSelfProtect").checked;
      cfg.ruleLockHarden = $("cfgRuleLockHarden").checked;
      cfg.permCam = $("cfgPermCam").checked;
      cfg.permMic = $("cfgPermMic").checked;
      cfg.permAutorun = $("cfgPermAutorun").checked;
      cfg.permNetwork = $("cfgPermNetwork").checked;
      cfg.permSystem = $("cfgPermSystem").checked;
      cfg.permAssoc = $("cfgPermAssoc").checked;
      cfg.permBrowser = $("cfgPermBrowser").checked;
      cfg.permTasks = $("cfgPermTasks").checked;
      if ($("cfgFailLimit").value !== "") cfg.failLimit = Math.max(0, parseInt($("cfgFailLimit").value, 10) || 0);
      if ($("cfgLockMinutes").value !== "") cfg.lockMinutes = parseInt($("cfgLockMinutes").value, 10) || 0;
      var d = await SE.api("/api/teams/" + SE.team + "/policy", { method: "PUT", body: JSON.stringify({
        antiKill: $("mgrAntiKill").checked, quietStart: qs, quietEnd: qe, clientConfig: cfg }) });
      if (d.ok) { SE.detail.policy = d.policy; $("manageSaved").hidden = false;
        setTimeout(function () { $("manageSaved").hidden = true; }, 2000); SE.toast(t("msg.manageSaved")); }
      else SE.toast(d.error || t("msg.saveFail"), "err");
    };
  }

  SE.register("manage", { mount: mount, render: renderManage });
})();
