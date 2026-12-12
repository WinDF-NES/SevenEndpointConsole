/* 后台管理（/admin）：用户与设备总览、远程会话监控、终止操作 */
(function () {
  "use strict";
  var $ = function (id) { return document.getElementById(id); };
  var OV = null, Q = "";

  function esc(s) { return String(s == null ? "" : s).replace(/[&<>"']/g, function (c) {
    return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]; }); }
  function toast(msg, type) {
    var el = $("toast"); if (!el) return;
    el.textContent = msg; el.className = "toast" + (type ? " " + type : ""); el.hidden = false;
    clearTimeout(el._t); el._t = setTimeout(function () { el.hidden = true; }, 2200);
  }
  var _lastNetErr = 0;
  async function api(path, opts) {
    opts = opts || {};
    opts.headers = Object.assign({ "Content-Type": "application/json" }, opts.headers || {});
    // 网络出错不能让整页轮询悄悄停掉：统一返回 {ok:false}，并由调用方提示
    try {
      var r = await fetch(path, opts);
      var d = await r.json().catch(function () { return {}; });
      if (!r.ok && !d.error) d.error = "HTTP " + r.status;
      return d;
    } catch (e) {
      var now = Date.now();
      if (now - _lastNetErr > 15000) { _lastNetErr = now; toast("网络连接失败：" + (e && e.message ? e.message : e), "err"); }
      return { ok: false, error: "网络连接失败", network: true };
    }
  }
  function post(p, b) { return api(p, { method: "POST", body: JSON.stringify(b || {}) }); }

  function pill(on, txt) { return "<span class='pill " + (on ? "ok" : "off") + "'>" + txt + "</span>"; }
  function rel(s) {
    if (!s) return "—";
    var d = new Date(s.replace(/-/g, "/")); if (isNaN(d)) return s;
    var now = new Date(), pad = function (x) { return (x < 10 ? "0" : "") + x; };
    var hm = pad(d.getHours()) + ":" + pad(d.getMinutes());
    if (d.toDateString() === now.toDateString()) return s.length <= 8 ? s : hm;
    return pad(d.getMonth() + 1) + "-" + pad(d.getDate()) + " " + hm;
  }

  function renderStats() {
    var s = (OV && OV.stats) || {};
    var items = [
      ["用户", s.users || 0, ""], ["设备", s.devices || 0, ""], ["在线", s.online || 0, "good"],
      ["正在观看", s.viewing || 0, s.viewing ? "warn" : ""], ["正在操控", s.controlling || 0, s.controlling ? "warn" : ""],
      ["生效分享", s.shares || 0, ""]
    ];
    $("stats").innerHTML = items.map(function (x) {
      return "<div class='st " + x[2] + "'><div class='v'>" + x[1] + "</div><div class='l'>" + x[0] + "</div></div>";
    }).join("");
  }

  var EXP = {};
  function openRdp(code, dev) {
    location.href = "/web/rdp.html?code=" + encodeURIComponent(code) + "&device=" + encodeURIComponent(dev) + "&admin=1";
  }
  function renderRows() {
    var spaces = (OV && OV.spaces) || [];
    var rows = [], visible = 0;
    spaces.forEach(function (sp) {
      var devs = sp.devices || [];
      var q = Q;
      var userHay = (sp.ownerName + " " + sp.ownerEmail + " " + sp.code).toLowerCase();
      var devHit = q ? devs.filter(function (d) {
        return (d.deviceName + " " + (d.ip || "") + " " + (d.deviceId || "")).toLowerCase().indexOf(q) >= 0;
      }) : [];
      if (q && userHay.indexOf(q) < 0 && !devHit.length) return;
      visible++;
      var open = !!EXP[sp.code] || (q && devHit.length > 0);
      rows.push("<tr class='user-row' data-user='" + esc(sp.code) + "'>" +
        "<td class='u-name'><span class='u-caret'>" + (open ? "▾" : "▸") + "</span><strong>" + esc(sp.ownerName || "—") + "</strong>" +
        (sp.ownerEmail ? "<div class='sub'>" + esc(sp.ownerEmail) + "</div>" : "") + "</td>" +
        "<td><code class='code-inline'>" + esc(sp.code) + "</code></td>" +
        "<td>" + sp.online + " / " + sp.deviceCount + " 在线" + (sp.pending ? " <span class='pill warn'>" + sp.pending + " 待审</span>" : "") + "</td>" +
        "<td><span class='muted'>—</span></td>" +
        "<td><span class='muted'>" + (open ? "已展开设备" : "点击展开设备") + "</span></td>" +
        "<td class='ops'><button class='btn small ghost' data-copycode='" + esc(sp.code) + "'>复制绑定码</button>" +
        "<button class='btn small ghost' data-toggle='" + esc(sp.code) + "'>" + (open ? "收起设备" : "查看设备") + "</button></td></tr>");
      devs.forEach(function (d) {
        if (q && userHay.indexOf(q) < 0 && devHit.indexOf(d) < 0) return;
        var ses = d.session;
        rows.push("<tr class='dev-row" + (d.online ? " clickable" : "") + "' data-owner='" + esc(sp.code) + "' data-dev='" + esc(d.deviceId) + "' data-online='" + (d.online ? "1" : "0") + "'" + (open ? "" : " hidden") + ">" +
          "<td class='dev-name'>↳ " + esc(d.deviceName) + "</td>" +
          "<td>" + esc(sp.ownerName || "—") + "<div class='sub'>所有者</div></td>" +
          "<td>" + pill(d.online, d.online ? "在线" : "离线") + (d.suspended ? " <span class='pill warn'>已暂停</span>" : "") + "</td>" +
          "<td>" + esc(d.ip || "—") + "<div class='sub'>" + esc(rel(d.lastSeen)) + (d.res ? " · " + esc(d.res) : "") + "</div></td>" +
          "<td>" + (ses ? (ses.kind === "control" ? "<span class='pill warn'>" : "<span class='pill blue'>") + esc(ses.name) + " · " + (ses.kind === "control" ? "操控中" : "观看中") + " " + ses.age + "s</span>" : "<span class='muted'>" + (d.online ? "点击设备远程控制" : "离线") + "</span>") + "</td>" +
          "<td class='ops'>" +
          (d.online ? "<button class='btn small primary' data-rdp='" + esc(sp.code) + "' data-dev='" + esc(d.deviceId) + "'>远程操控</button>" : "") +
          (ses ? "<button class='btn small danger' data-stop='" + esc(sp.code) + "' data-dev='" + esc(d.deviceId) + "'>终止操作</button>" : "") +
          (d.suspended ? "<button class='btn small ghost' data-resume='" + esc(sp.code) + "' data-dev='" + esc(d.deviceId) + "'>恢复访问</button>" : "") +
          (d.bindings ? "<button class='btn small ghost' data-kick='" + esc(sp.code) + "' data-dev='" + esc(d.deviceId) + "'>撤销全部绑定</button>" : "") +
          "</td></tr>");
      });
    });
    $("rows").innerHTML = rows.length ? rows.join("") : "<tr><td colspan='6' class='empty'>没有匹配的数据</td></tr>";
    $("userCount").textContent = visible + " 个用户";

    document.querySelectorAll("[data-copycode]").forEach(function (b) {
      b.onclick = function (e) { e.stopPropagation(); navigator.clipboard.writeText(b.getAttribute("data-copycode")); toast("绑定码已复制", "ok"); };
    });
    document.querySelectorAll("[data-toggle]").forEach(function (b) {
      b.onclick = function (e) { e.stopPropagation(); var c = b.getAttribute("data-toggle"); EXP[c] = !EXP[c]; renderRows(); };
    });
    document.querySelectorAll(".user-row").forEach(function (tr) {
      tr.onclick = function () { var c = tr.getAttribute("data-user"); EXP[c] = !EXP[c]; renderRows(); };
    });
    document.querySelectorAll(".dev-row").forEach(function (tr) {
      tr.onclick = function (e) {
        if (e.target.closest("button")) return;
        if (tr.getAttribute("data-online") !== "1") { toast("设备离线，无法远程控制", "err"); return; }
        openRdp(tr.getAttribute("data-owner"), tr.getAttribute("data-dev"));
      };
    });
    document.querySelectorAll("[data-rdp]").forEach(function (b) {
      b.onclick = function (e) { e.stopPropagation(); openRdp(b.getAttribute("data-rdp"), b.getAttribute("data-dev")); };
    });
    document.querySelectorAll("[data-stop]").forEach(function (b) {
      b.onclick = function (e) {
        e.stopPropagation();
        if (!confirm("终止这台设备当前的远程操作，并暂停其他人访问 10 分钟？")) return;
        post("/api/admin/stop", { code: b.getAttribute("data-stop"), deviceId: b.getAttribute("data-dev") })
          .then(function (d) { if (d.ok) { toast("已终止并暂停访问", "ok"); load(); } else toast(d.error || "失败", "err"); });
      };
    });
    document.querySelectorAll("[data-resume]").forEach(function (b) {
      b.onclick = function (e) {
        e.stopPropagation();
        post("/api/admin/resume", { code: b.getAttribute("data-resume"), deviceId: b.getAttribute("data-dev") })
          .then(function (d) { if (d.ok) { toast("已恢复访问", "ok"); load(); } else toast(d.error || "失败", "err"); });
      };
    });
    document.querySelectorAll("[data-kick]").forEach(function (b) {
      b.onclick = function (e) {
        e.stopPropagation();
        if (!confirm("撤销这台设备的所有分享绑定？已绑定的人会立即失去访问。")) return;
        post("/api/admin/kick", { code: b.getAttribute("data-kick"), deviceId: b.getAttribute("data-dev") })
          .then(function (d) { if (d.ok) { toast("已撤销 " + (d.unbound || 0) + " 个绑定", "ok"); load(); } else toast(d.error || "失败", "err"); });
      };
    });
  }

  function renderShares() {
    var sh = (OV && OV.shares) || [];
    $("shareCount").textContent = sh.length + " 条";
    $("shareRows").innerHTML = sh.length ? sh.map(function (x) {
      return "<tr><td><strong>" + esc(x.deviceName) + "</strong></td><td>" + esc(x.ownerName || "—") + "</td><td>" +
        "<span class='pill blue'>" + x.bindings + " 人</span></td><td>" +
        (x.active ? "<span class='pill ok'>生效中</span>" : "<span class='pill off'>已删除</span>") + "</td><td>" + esc(x.createdAt) + "</td></tr>";
    }).join("") : "<tr><td colspan='5' class='empty'>还没有分享</td></tr>";
  }

  async function renderLogs() {
    var d = await api("/api/activity?limit=100");
    var logs = d.logs || [];
    $("logRows").innerHTML = logs.length ? logs.map(function (l) {
      return "<tr><td>" + esc(l.time) + "</td><td><span class='level-tag " + esc(l.level) + "'>" + esc(l.level) + "</span></td><td>" +
        esc(l.action) + "</td><td>" + esc(l.detail) + "</td><td>" + esc(l.device || "—") + "</td></tr>";
    }).join("") : "<tr><td colspan='5' class='empty'>暂无日志</td></tr>";
  }

  async function loadSettings() {
    var d = await api("/api/settings");
    if (d.ok) { $("serverName").value = d.serverName || ""; $("maxLogs").value = d.maxLogs || 2000; }
  }

  var _busy = false;
  async function load() {
    // 上一轮还没回来就不再叠一轮：网络慢时重叠的请求只会越积越多
    if (_busy) return;
    _busy = true;
    try {
      var me = await api("/api/auth/me");
      if (!me.ok) {
        if (me.error === "auth_required") location.href = "/web/index.html";
        return;
      }
      $("who").textContent = (me.nickname || me.username) + (me.is_admin ? " · 管理员" : "");
      if (!me.is_admin) { location.href = "/web/index.html"; return; }
      var d = await api("/api/admin/overview");
      if (!d.ok) { if (!d.network) toast(d.error || "无权限", "err"); return; }
      OV = d; renderStats(); renderRows(); renderShares(); renderLogs();
    } finally {
      _busy = false;
    }
  }

  $("btnRefresh").onclick = function () { load(); toast("已刷新"); };
  $("q").oninput = function () { Q = this.value.trim().toLowerCase(); renderRows(); };
  $("btnSave").onclick = async function () {
    var d = await api("/api/settings", { method: "PUT", body: JSON.stringify({
      serverName: $("serverName").value.trim(), maxLogs: parseInt($("maxLogs").value, 10) || 2000 }) });
    toast(d.ok ? "已保存" : (d.error || "失败"), d.ok ? "ok" : "err");
  };
  // 后台标签页不轮询；切回来立即刷新一次
  loadSettings(); load();
  setInterval(function () { if (!document.hidden) load(); }, 10000);
  document.addEventListener("visibilitychange", function () { if (!document.hidden) load(); });
})();
