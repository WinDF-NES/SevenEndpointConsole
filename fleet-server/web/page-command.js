/* 远程命令页 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc, rel = SE.rel;

  function renderTargets() {
    var sel = $("cmdTarget");
    var ms = SE.detail && SE.detail.members || [];
    sel.innerHTML = '<option value="all">' + t("cmd.all") + "</option>" + ms.map(function (m) {
      return '<option value="' + esc(m.deviceId) + '">' + esc(m.deviceName) + "</option>";
    }).join("");
  }

  function renderCmdRecent() {
    var box = $("cmdRecent");
    var cmds = SE.detail && SE.detail.commands || [];
    if (!cmds.length) { box.innerHTML = '<div class="empty">' + t("cmd.none") + "</div>"; return; }
    box.innerHTML = cmds.slice(0, 8).map(function (c) {
      var ct = t("ct." + c.type);
      if (!ct || ct.indexOf("ct.") === 0) ct = c.type || "";
      return "<div class='activity-item'><div class='a-time'>" + esc(rel(c.createdAt)) + "</div>" +
        "<div class='a-body'><div class='a-action'>" + esc(ct) +
        "<span class='badge-inline'>" + esc(t("st." + c.status)) + "</span></div>" +
        "<div class='a-detail'>" + esc(c.text || "") + "</div></div></div>";
    }).join("");
  }

  function render() { renderTargets(); renderCmdRecent(); }

  var NEED_TEXT = { message: 1, exec: 1, openurl: 1 };

  function normalizeUrl(v) {
    v = String(v || "").trim();
    if (!v) return "";
    if (/^[a-z][a-z0-9+.-]*:\/\//i.test(v)) return v;
    return "https://" + v;
  }

  function validHttpUrl(v) {
    var a = document.createElement("a");
    a.href = v;
    return (a.protocol === "http:" || a.protocol === "https:") &&
      !!a.hostname && a.hostname.indexOf(".") > 0;
  }

  function showErr(msg) {
    var box = $("cmdResult"); box.hidden = false; box.textContent = msg;
    SE.toast(msg, "err");
  }

  function mount() {
    $("btnSendCmd").onclick = async function () {
      if (!SE.team) { SE.toast(t("msg.selTeam"), "err"); return; }
      var type = $("cmdType").value, target = $("cmdTarget").value, text = $("cmdText").value.trim();
      if (NEED_TEXT[type] && !text) { showErr(t("cmd.needText")); $("cmdText").focus(); return; }
      if (type === "openurl") {
        text = normalizeUrl(text);
        if (!validHttpUrl(text)) { showErr(t("cmd.badUrl")); $("cmdText").focus(); return; }
        $("cmdText").value = text;
      }
      var d = await SE.post("/api/teams/" + SE.team + "/commands", { type: type, deviceId: target, text: text, payload: {} });
      var box = $("cmdResult"); box.hidden = false;
      if (d.ok) { box.textContent = t("cmd.sentV", { t: t("ct." + type) });
        $("cmdText").value = ""; SE.toast(t("msg.sent"), "ok"); await SE.loadDetail(SE.team); renderCmdRecent(); }
      else { box.textContent = d.error || t("msg.sendFail"); SE.toast(d.error || t("msg.sendFail"), "err"); }
    };
    $("cmdText").addEventListener("keydown", function (e) { if (e.key === "Enter") $("btnSendCmd").click(); });
    document.querySelectorAll(".preset").forEach(function (p) {
      p.onclick = function () { $("cmdType").value = p.dataset.type; $("cmdText").value = p.dataset.text; };
    });
  }

  SE.register("command", { mount: mount, render: render });
})();
