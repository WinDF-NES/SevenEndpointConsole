/* 我的设备：绑定码 / 待审批 / 我的设备 + 别人分享的设备 / 详情与权限 / 分享弹窗 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc;
  var curDev = "", detailDev = null;

  function spaceCode() { return SE.space ? SE.space.code : ""; }
  function spaceBase() { return "/api/teams/" + encodeURIComponent(spaceCode()); }

  function listAll(m) {
    var own = (m.members || []).map(function (d) {
      var x = {};
      for (var k in d) x[k] = d[k];
      x._own = true; x.ownerName = m.space.name;
      x.perms = { view: true, control: true, command: true, policy: true };
      return x;
    });
    var shared = (m.shared || []).map(function (s) {
      return { deviceId: s.deviceId, deviceName: s.deviceName, ownerName: s.ownerName || "—",
        _own: false, online: !!s.online, ip: s.ip || "", joinedAt: s.joinedAt || s.boundAt || "",
        lastSeen: s.lastSeen || "", perms: s.perms || {}, shareCode: s.code };
    });
    return own.concat(shared);
  }

  function permPills(p) {
    var names = { view: t("perm.view"), control: t("perm.control"), command: t("perm.command"), policy: t("perm.policy") };
    return ["view", "control", "command", "policy"].map(function (k) {
      return "<span class='pill " + (p[k] ? "ok" : "off") + "'>" + esc(names[k]) + "</span>";
    }).join("");
  }

  function openDetail(d) {
    detailDev = d;
    $("dmName").textContent = d.deviceName;
    var rows = [
      (d._own ? t("devices.ownerSelf") : t("devices.ownerShare", { n: d.ownerName })),
      (d.online ? t("st.online") : t("st.offline")) + " · " + (d.ip || "—"),
      t("dev.join") + " " + (d.joinedAt || "—") + " · " + t("dev.last") + " " + esc(SE.rel(d.lastSeen || ""))
    ];
    $("dmMeta").innerHTML = rows.map(function (x) { return "<span>" + esc(x) + "</span>"; }).join("");
    $("dmPerms").innerHTML = permPills(d._own ? { view: true, control: true, command: true, policy: true } : (d.perms || {}));
    $("dmRdp").hidden = !(d._own || (d.perms && d.perms.view));
    $("dmRdp").onclick = function () {
      $("deviceModal").hidden = true;
      if (d._own) location.href = "/web/rdp.html?device=" + encodeURIComponent(d.deviceId);
      else location.href = "/web/rdp.html?code=" + encodeURIComponent(d.shareCode) + "&device=" + encodeURIComponent(d.deviceId);
    };
    $("deviceModal").hidden = false;
  }

  function render() {
    var m = SE.mine; if (!m) return;
    if ($("bindCode")) $("bindCode").textContent = m.space.code;
    if ($("bindPin")) $("bindPin").textContent = m.space.bindPin || "—";
    var pend = (m.requests || []).filter(function (r) { return r.status === "pending" && r.type === "leave"; });
    var pp = $("pendingPanel");
    if (pp) {
      pp.hidden = pend.length === 0;
      if ($("pendCount")) $("pendCount").textContent = pend.length ? pend.length + " 条" : "";
      if (pend.length) $("pendingRows").innerHTML = pend.map(function (r) {
        return "<tr><td><strong>" + esc(r.deviceName) + "</strong></td><td>" +
          (r.type === "leave" ? "<span class='pill off'>退出</span>" : "<span class='pill blue'>加入</span>") +
          "</td><td><code class='code-inline'>" + esc(r.verificationCode) + "</code></td><td>" +
          esc(r.ip || "—") + "</td><td>" + esc(r.createdAt) + "</td><td>" +
          "<button class='btn small ghost' data-reject='" + esc(r.id) + "'>拒绝</button></td></tr>";
      }).join("");
      document.querySelectorAll("[data-reject]").forEach(function (b) {
        b.onclick = function (e) {
          e.stopPropagation();
          SE.uiConfirm(t("devices.rejectTitle"), t("devices.rejectTip"), async function () {
            var d = await SE.post(spaceBase() + "/reject", { requestId: b.getAttribute("data-reject") });
            if (d.ok) { SE.toast(t("msg.okDone"), "ok"); SE.refreshAll(); } else SE.toast(d.error || "失败", "err");
          });
        };
      });
    }

    var all = listAll(m), ownN = (m.members || []).length, sharedN = (m.shared || []).length;
    if ($("devCount")) $("devCount").textContent = all.length ? (ownN + " 台 · 分享 " + sharedN + " 台") : "0 台";
    $("devRows").innerHTML = all.length ? all.map(function (d, i) {
      var owner = d.ownerName || "—";
      var ops = "";
      if (d._own) {
        ops = "<button class='btn small primary' data-share='" + esc(d.deviceId) + "' data-name='" + esc(d.deviceName) + "'>" + t("btn.share") + "</button>" +
          "<button class='btn small ghost' data-rdp='" + esc(d.deviceId) + "'>" + t("nav.rdp") + "</button>" +
          "<button class='btn small danger' data-remove='" + esc(d.deviceId) + "' data-name='" + esc(d.deviceName) + "'>" + t("btn.remove") + "</button>";
      } else {
        ops = "<button class='btn small ghost' data-detail='" + i + "'>" + t("devices.detail") + "</button>";
        if (d.perms && d.perms.view) ops += "<button class='btn small ghost' data-rdp-share='" + i + "'>" + t("nav.rdp") + "</button>";
      }
      return "<tr data-di='" + i + "'><td><span class='pill " + (d.online ? "ok" : "off") + "'>" + (d.online ? t("st.online") : t("st.offline")) + "</span></td>" +
        "<td><strong>" + esc(d.deviceName) + "</strong><div class='sub'>" + esc(String(d.deviceId).slice(0, 10)) + "</div></td>" +
        "<td><strong>" + esc(owner) + "</strong><div class='sub'>" + (d._own ? t("devices.ownerSelf") : t("devices.sharedBadge")) + "</div></td>" +
        "<td>" + esc(d.ip || "—") + "</td><td>" + esc(d.joinedAt || "—") + "</td><td>" + esc(SE.rel(d.lastSeen || "")) + "</td>" +
        "<td class='ops'>" + ops + "</td></tr>";
    }).join("") : "<tr><td colspan='7' class='empty'>还没有设备。按上面的步骤把客户端接进来。</td></tr>";

    if ($("mobDevs")) $("mobDevs").innerHTML = all.length ? all.map(function (d, i) {
      var ops = d._own
        ? "<button class='btn small primary' data-share='" + esc(d.deviceId) + "' data-name='" + esc(d.deviceName) + "'>" + t("btn.share") + "</button>" +
          "<button class='btn small ghost' data-rdp='" + esc(d.deviceId) + "'>" + t("nav.rdp") + "</button>" +
          "<button class='btn small danger' data-remove='" + esc(d.deviceId) + "' data-name='" + esc(d.deviceName) + "'>" + t("btn.remove") + "</button>"
        : "<button class='btn small ghost' data-detail='" + i + "'>" + t("devices.detail") + "</button>";
      return "<div class='mob-card' data-di='" + i + "'><div class='mob-card-h'><span class='pill " + (d.online ? "ok" : "off") + "'>" +
        (d.online ? t("st.online") : t("st.offline")) + "</span><strong>" + esc(d.deviceName) + "</strong></div>" +
        "<div class='mob-card-meta'>" + (d._own ? t("devices.ownerSelf") : t("devices.ownerShare", { n: d.ownerName })) + " · " +
        esc(d.ip || "—") + " · " + t("dev.last") + " " + esc(SE.rel(d.lastSeen || "")) + "</div>" +
        "<div class='ops'>" + ops + "</div></div>";
    }).join("") : "";

    // 行点击 -> 详情
    document.querySelectorAll("#devRows tr[data-di]").forEach(function (tr) {
      tr.onclick = function () { openDetail(all[+tr.getAttribute("data-di")]); };
    });
    document.querySelectorAll("#mobDevs .mob-card[data-di]").forEach(function (card) {
      card.onclick = function () { openDetail(all[+card.getAttribute("data-di")]); };
    });
    // 分享设备详情 / 远程桌面
    document.querySelectorAll("[data-detail]").forEach(function (b) {
      b.onclick = function (e) { e.stopPropagation(); openDetail(all[+b.getAttribute("data-detail")]); };
    });
    document.querySelectorAll("[data-rdp-share]").forEach(function (b) {
      b.onclick = function (e) {
        e.stopPropagation();
        var d = all[+b.getAttribute("data-rdp-share")];
        location.href = "/web/rdp.html?code=" + encodeURIComponent(d.shareCode) + "&device=" + encodeURIComponent(d.deviceId);
      };
    });
    // 自己的设备操作
    document.querySelectorAll("[data-share]").forEach(function (b) {
      b.onclick = function (e) { e.stopPropagation(); openShare(b.getAttribute("data-share"), b.getAttribute("data-name")); };
    });
    document.querySelectorAll("[data-rdp]").forEach(function (b) {
      b.onclick = function (e) { e.stopPropagation(); location.href = "/web/rdp.html?device=" + encodeURIComponent(b.getAttribute("data-rdp")); };
    });
    document.querySelectorAll("[data-remove]").forEach(function (b) {
      b.onclick = function (e) {
        e.stopPropagation();
        SE.uiConfirm(t("devices.removeTitle"), t("devices.removeTip", { n: b.getAttribute("data-name") }), async function () {
          var d = await SE.post(spaceBase() + "/remove", { deviceId: b.getAttribute("data-remove") });
          if (d.ok) { SE.toast(t("msg.okDone"), "ok"); SE.refreshAll(); } else SE.toast(d.error || "失败", "err");
        });
      };
    });
  }

  function openShare(did, name) {
    curDev = did;
    $("shareDevName").textContent = name;
    $("shareForm").hidden = false; $("shareResult").hidden = true;
    $("sharePwd").value = ""; $("shareNote").value = ""; $("shareErr").hidden = true;
    $("shareModal").hidden = false;
  }

  function mount() {
    function copyText(value) {
      navigator.clipboard.writeText(value).then(function () { SE.toast(t("msg.copied"), "ok"); },
        function () { SE.toast(value); });
    }
    var cp = $("btnCopyCode");
    if (cp) cp.onclick = function () { copyText(SE.space ? SE.space.code : ""); };
    var cpp = $("btnCopyPin");
    if (cpp) cpp.onclick = function () { copyText(SE.space ? (SE.space.bindPin || "") : ""); };
    $("btnShareCancel").onclick = function () { $("shareModal").hidden = true; };
    $("btnShareDone").onclick = function () { $("shareModal").hidden = true; };
    $("btnShareManage").onclick = function () { location.href = "/web/shares.html"; };
    $("shareModal").addEventListener("click", function (e) { if (e.target === $("shareModal")) $("shareModal").hidden = true; });
    $("btnDevClose").onclick = function () { $("deviceModal").hidden = true; };
    $("deviceModal").addEventListener("click", function (e) { if (e.target === $("deviceModal")) $("deviceModal").hidden = true; });
    $("btnShareCreate").onclick = async function () {
      var pwd = $("sharePwd").value.trim();
      if (pwd.length < 4) { $("shareErr").textContent = t("share.pwdShort"); $("shareErr").hidden = false; return; }
      $("btnShareCreate").disabled = true;
      var d = await SE.post("/api/shares", { deviceId: curDev, password: pwd, note: $("shareNote").value.trim() });
      $("btnShareCreate").disabled = false;
      if (!d.ok) { $("shareErr").textContent = d.error || "生成失败"; $("shareErr").hidden = false; return; }
      $("shareLink").value = d.share.url;
      $("shareForm").hidden = true; $("shareResult").hidden = false;
      SE.refreshAll();
    };
    $("btnShareCopy").onclick = function () {
      var v = $("shareLink").value;
      navigator.clipboard.writeText(v).then(function () { SE.toast(t("msg.copied"), "ok"); }, function () {
        $("shareLink").select(); document.execCommand("copy"); SE.toast(t("msg.copied"), "ok");
      });
    };
  }

  SE.register("devices", { mount: mount, render: render });
})();
