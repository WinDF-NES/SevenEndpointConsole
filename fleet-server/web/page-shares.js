/* 我的分享：列表 / 绑定者 / 权限 / 解除 / 删除 / 重置密码 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc;
  var CUR = null;

  function pct(v) { return v ? "是" : "否"; }

  function render() {
    var m = SE.mine; if (!m) return;
    var shares = (m.shares || []);
    if ($("shareCount")) $("shareCount").textContent = shares.length ? shares.length + " 条" : "";
    $("shareRows").innerHTML = shares.length ? shares.map(function (s) {
      return "<tr><td><strong>" + esc(s.deviceName) + "</strong></td><td>" + esc(s.deviceName ? (m.space.name + "（我的设备）") : "—") + "</td>" +
        "<td><span class='pill blue'>" + (s.bindings || 0) + " 人</span></td>" +
        "<td>" + (s.active ? "<span class='pill ok'>生效中</span>" : "<span class='pill off'>已删除</span>") + "</td>" +
        "<td>" + esc(s.createdAt) + "</td>" +
        "<td class='ops'><button class='btn small ghost' data-detail='" + esc(s.id) + "'>查看绑定</button>" +
        "<button class='btn small ghost' data-pwd='" + esc(s.id) + "'>重置密码</button>" +
        "<button class='btn small ghost' data-copy='" + esc(s.url) + "'>复制链接</button>" +
        "<button class='btn small danger' data-del='" + esc(s.id) + "'>删除</button></td></tr>";
    }).join("") : "<tr><td colspan='6' class='empty'>还没有分享。去「我的设备」点某台设备的「分享」按钮生成链接。</td></tr>";

    document.querySelectorAll("[data-copy]").forEach(function (b) {
      b.onclick = function () {
        navigator.clipboard.writeText(b.getAttribute("data-copy")).then(function () { SE.toast(t("msg.copied"), "ok"); },
          function () { SE.toast(b.getAttribute("data-copy")); });
      };
    });
    document.querySelectorAll("[data-detail]").forEach(function (b) {
      b.onclick = function () { openDetail(b.getAttribute("data-detail")); };
    });
    document.querySelectorAll("[data-del]").forEach(function (b) {
      b.onclick = function () {
        var id = b.getAttribute("data-del");
        var sh = shares.filter(function (x) { return x.id === id; })[0] || {};
        SE.uiConfirm(t("shares.delTitle"), t("shares.delTip", { n: sh.bindings || 0 }), async function () {
          var d = await SE.del("/api/shares/" + id);
          if (d.ok) { SE.toast(t("shares.delOk", { n: d.unbound || 0 }), "ok"); $("detailModal").hidden = true; SE.refreshAll(); }
          else SE.toast(d.error || "失败", "err");
        });
      };
    });
    document.querySelectorAll("[data-pwd]").forEach(function (b) {
      b.onclick = function () {
        CUR = b.getAttribute("data-pwd");
        $("newPwd").value = ""; $("pwdErr").hidden = true; $("pwdModal").hidden = false;
      };
    });

    // 别人分享给我的设备
    var shared = m.shared || [];
    var sp = $("sharedMinePanel");
    if (sp) {
      sp.hidden = shared.length === 0;
      if (shared.length) $("sharedRows").innerHTML = shared.map(function (s) {
        var perms = s.perms || {};
        return "<tr><td><strong>" + esc(s.deviceName) + "</strong></td><td>" + esc(s.ownerName || "—") + "</td><td>" +
          (perms.view ? "<span class='pill ok'>可观看</span> " : "") +
          (perms.control ? "<span class='pill blue'>可控制</span> " : "") +
          (perms.command ? "<span class='pill blue'>可命令</span> " : "") +
          (perms.policy ? "<span class='pill blue'>可改策略</span>" : "") +
          "</td><td><button class='btn small ghost' data-shared-rdp='" + esc(s.code) + "' data-dev='" + esc(s.deviceId) + "'>远程桌面</button></td></tr>";
      }).join("");
      document.querySelectorAll("[data-shared-rdp]").forEach(function (b) {
        b.onclick = function () {
          location.href = "/web/rdp.html?code=" + encodeURIComponent(b.getAttribute("data-shared-rdp")) +
            "&device=" + encodeURIComponent(b.getAttribute("data-dev"));
        };
      });
    }
  }

  async function openDetail(id) {
    var d = await SE.api("/api/shares/" + id);
    if (!d.ok) { SE.toast(d.error || "失败", "err"); return; }
    var sh = d.share;
    $("detailTitle").textContent = t("shares.detailTitle") + " · " + sh.deviceName;
    $("detailMeta").innerHTML = "<span>" + t("shares.ownerLabel") + "：" + esc(sh.ownerName || "—") + "</span>" +
      "<span>" + t("shares.urlLabel") + "：<code class='code-inline'>" + esc(sh.url) + "</code></span>" +
      "<span>" + t("shares.createdLabel") + "：" + esc(sh.createdAt) + "</span>";
    var bs = sh.bindings || [];
    $("bindingRows").innerHTML = bs.length ? bs.map(function (b) {
      var perms = b.perms || {};
      function cb(k) {
        return "<label class='perm'><input type='checkbox' data-uid='" + esc(b.uid) + "' data-perm='" + k + "'" +
          (perms[k] ? " checked" : "") + "><span>" + t("perm." + k) + "</span></label>";
      }
      var av = b.avatar ? "<img class='mini-avatar' src='" + esc(b.avatar) + "'>" : "<span class='mini-avatar ph'>" + esc((b.nickname || b.username || "?").slice(0, 1).toUpperCase()) + "</span>";
      var ro = perms.view && !perms.control && !perms.command && !perms.policy;
      return "<tr><td><div class='user-cell'>" + av + "<span>" + esc(b.nickname || b.username) + "</span></div></td>" +
        "<td>" + esc(b.email || "—") + "</td><td>" + esc(b.boundAt || "—") + "</td>" +
        "<td class='perms'>" + (ro ? "<span class='pill blue'>" + t("perm.ro") + "</span>" : "") +
        ["view", "control", "command", "policy"].map(cb).join("") + "</td>" +
        "<td><button class='btn small ghost' data-ro='" + esc(b.uid) + "'>" + t("perm.ro") + "</button>" +
        "<button class='btn small danger' data-unbind='" + esc(b.uid) + "'>解除</button></td></tr>";
    }).join("") : "<tr><td colspan='5' class='empty'>还没有人通过这条分享绑定设备。</td></tr>";
    $("detailModal").hidden = false;
    document.querySelectorAll("#bindingRows input[data-perm]").forEach(function (el) {
      el.onchange = async function () {
        var uid = el.getAttribute("data-uid");
        var b = bs.filter(function (x) { return x.uid === uid; })[0]; if (!b) return;
        b.perms[el.getAttribute("data-perm")] = el.checked;
        var d2 = await SE.post("/api/shares/" + id + "/perms", { uid: uid, perms: b.perms });
        if (!d2.ok) { el.checked = !el.checked; SE.toast(d2.error || "失败", "err"); }
        else SE.toast(t("shares.permOk"), "ok");
      };
    });
    document.querySelectorAll("#bindingRows [data-ro]").forEach(function (btn) {
      btn.onclick = async function () {
        var uid = btn.getAttribute("data-ro");
        var b = bs.filter(function (x) { return x.uid === uid; })[0]; if (!b) return;
        var d2 = await SE.post("/api/shares/" + id + "/perms", { uid: uid, perms: { view: true, control: false, command: false, policy: false } });
        if (d2.ok) { SE.toast(t("shares.permOk"), "ok"); openDetail(id); SE.refreshAll(); }
        else SE.toast(d2.error || "失败", "err");
      };
    });
    document.querySelectorAll("#bindingRows [data-unbind]").forEach(function (b) {
      b.onclick = function () {
        SE.uiConfirm(t("shares.unbindTitle"), t("shares.unbindTip"), async function () {
          var d2 = await SE.post("/api/shares/" + id + "/unbind", { uid: b.getAttribute("data-unbind") });
          if (d2.ok) { SE.toast(t("shares.unbindOk"), "ok"); openDetail(id); SE.refreshAll(); }
          else SE.toast(d2.error || "失败", "err");
        });
      };
    });
  }

  function mount() {
    $("btnDetailClose").onclick = function () { $("detailModal").hidden = true; };
    $("detailModal").addEventListener("click", function (e) { if (e.target === $("detailModal")) $("detailModal").hidden = true; });
    $("btnPwdCancel").onclick = function () { $("pwdModal").hidden = true; };
    $("btnPwdSave").onclick = async function () {
      var pwd = $("newPwd").value.trim();
      if (pwd.length < 4) { $("pwdErr").textContent = t("share.pwdShort"); $("pwdErr").hidden = false; return; }
      var d = await SE.post("/api/shares/" + CUR + "/password", { password: pwd });
      if (d.ok) { $("pwdModal").hidden = true; SE.toast(t("shares.pwdOk"), "ok"); }
      else { $("pwdErr").textContent = d.error || "失败"; $("pwdErr").hidden = false; }
    };
  }

  SE.register("shares", { mount: mount, render: render });
})();
