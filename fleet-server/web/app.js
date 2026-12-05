/* SevenEndpoint 集控管理平台 — 前端逻辑 */
(function () {
  "use strict";

  var API = localStorage.getItem("se_api") || "";
  var TOKEN = localStorage.getItem("se_token") || "";
  var USER = localStorage.getItem("se_user") || "";
  var PREVIEW = false;                  // ?preview=1 外观预览模式
  var TEAM = "";                       // 当前团队 code
  var TEAMS = [];                      // 团队列表
  var DETAIL = null;                   // 当前团队详情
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
  var TYPE_NAME = { message: "消息通知", scan: "立即扫描", lock: "锁定屏幕", openurl: "打开网址",
    refreshpolicy: "刷新策略", restart: "重启客户端", shutdown: "关闭计算机", exec: "执行命令" };

  function $(id) { return document.getElementById(id); }
  function esc(s) { return String(s == null ? "" : s).replace(/[&<>"']/g, function (c) {
    return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]; }); }
  function apiBase() { return API || location.origin; }
  function toast(msg, type) { var t = $("toast"); t.textContent = msg;
    t.className = "toast" + (type ? " " + type : "");
    t.hidden = false;
    clearTimeout(t._t); t._t = setTimeout(function () { t.hidden = true; }, 2200); }

  // 相对时间：今天显示 "HH:MM:SS"，今年显示 "MM-DD HH:MM"，更早显示完整日期
  function rel(s) {
    if (!s) return "—";
    var d = new Date(s.replace(/-/g, "/"));
    if (isNaN(d)) return s;
    var now = new Date(), pad = function (x) { return (x < 10 ? "0" : "") + x; };
    var hm = pad(d.getHours()) + ":" + pad(d.getMinutes());
    var sameDay = d.toDateString() === now.toDateString();
    if (sameDay) return s.length <= 8 ? s : hm + (s.length > 8 ? ":" + s.slice(6, 8) : "");
    var md = pad(d.getMonth() + 1) + "-" + pad(d.getDate());
    if (d.getFullYear() === now.getFullYear()) return s.length <= 8 ? md + " " + hm : md + " " + hm;
    return d.getFullYear() + "-" + md + " " + hm;
  }

  // 统一确认弹窗（替代原生 confirm）
  var _confirmCb = null;
  function uiConfirm(title, text, cb) {
    $("confirmTitle").textContent = title || "确认操作";
    $("confirmText").textContent = text || "";
    _confirmCb = cb;
    $("confirmModal").hidden = false;
  }
  $("btnConfirmOk").onclick = function () { $("confirmModal").hidden = true; if (_confirmCb) _confirmCb(); _confirmCb = null; };
  $("btnConfirmCancel").onclick = function () { $("confirmModal").hidden = true; _confirmCb = null; };
  $("confirmModal").addEventListener("click", function (e) { if (e.target === $("confirmModal")) { $("confirmModal").hidden = true; _confirmCb = null; } });

  async function api(path, opts) {
    opts = opts || {};
    opts.headers = Object.assign({ "Content-Type": "application/json", "X-Auth-Token": TOKEN }, opts.headers || {});
    try {
      var r = await fetch(apiBase() + path, opts);
      var d = await r.json();
      if (r.status === 401 && d.error === "auth_required" && !path.startsWith("/api/auth/") && !PREVIEW) {
        showLogin("登录已过期，请重新登录");
        return { ok: false, error: "未登录" };
      }
      return d;
    } catch (e) {
      setConn(false);
      return { ok: false, error: "无法连接云端：" + e.message };
    }
  }
  function post(path, body) { return api(path, { method: "POST", body: JSON.stringify(body || {}) }); }

  // ---------- 登录 / 会话 ----------
  function showLogin(msg) {
    clearInterval(window._seTimer); window._seTimer = null;   // 会话失效后停掉自动刷新，避免反复打断输入
    $("app").hidden = true;
    $("loginPage").style.display = "flex";
    var err = $("loginErr");
    if (msg) { err.textContent = msg; err.hidden = false; } else err.hidden = true;
    $("loginPwd").value = "";
    setTimeout(function () { $("loginUser").focus(); }, 50);
  }
  function showApp() {
    $("loginPage").style.display = "none";
    $("app").hidden = false;
    $("adminName").textContent = USER;
    $("menuUser").textContent = USER;
    $("adminAvatar").textContent = USER.charAt(0).toUpperCase();
    $("menuAvatar").textContent = USER.charAt(0).toUpperCase();
    $("aboutUser").textContent = USER;
    // 恢复上次访问的页面
    var last = "";
    try { last = localStorage.getItem("se_page") || ""; } catch (e) { }
    go(names_of_nav().indexOf(last) >= 0 ? last : "dashboard");
    if (!PREVIEW) {
      refreshAll();
      if (!window._seTimer) window._seTimer = setInterval(refreshAll, 10000);
    }
  }
  function names_of_nav() {
    return Array.prototype.map.call(document.querySelectorAll(".nav-item"), function (n) { return n.dataset.page; });
  }
  async function tryResume() {
    // ?preview=1：纯外观预览模式（不调任何 API，数据为空壳；真实数据接口仍需登录）
    if (new URLSearchParams(location.search).get("preview") === "1") {
      USER = localStorage.getItem("se_user") || "admin";
      PREVIEW = true;
      showApp();
      return;
    }
    if (!TOKEN) { showLogin(); return; }
    var d = await api("/api/auth/me");
    if (d.ok) { USER = d.username; showApp(); }
    else { TOKEN = ""; USER = ""; localStorage.removeItem("se_token"); showLogin(); }
  }
  async function doLogin() {
    var u = $("loginUser").value.trim(), p = $("loginPwd").value;
    var err = $("loginErr");
    if (!u || !p) { err.textContent = "请输入用户名和密码"; err.hidden = false; return; }
    err.hidden = true;
    var btn = $("btnLogin"); btn.disabled = true; btn.textContent = "登录中…";
    try {
      var r = await fetch(apiBase() + "/api/auth/login", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ username: u, password: p })
      });
      var d = await r.json();
      if (d.ok) {
        TOKEN = d.token; USER = d.username;
        localStorage.setItem("se_token", TOKEN); localStorage.setItem("se_user", USER);
        showApp();
      } else { err.textContent = d.error || "登录失败"; err.hidden = false; }
    } catch (e) {
      err.textContent = "无法连接云端：" + e.message; err.hidden = false;
    }
    btn.disabled = false; btn.textContent = "登 录";
  }
  $("btnLogin").onclick = doLogin;
  $("loginPwd").addEventListener("keydown", function (e) { if (e.key === "Enter") doLogin(); });
  $("loginUser").addEventListener("keydown", function (e) { if (e.key === "Enter") $("loginPwd").focus(); });

  // ---------- 账号菜单 / 改密 ----------
  $("adminMenuBtn").onclick = function (e) {
    var m = $("adminMenu"); m.hidden = !m.hidden;
    e.stopPropagation();
  };
  document.addEventListener("click", function (e) {
    if (!$("adminMenuBtn").contains(e.target)) $("adminMenu").hidden = true;
  });
  $("btnLogout").onclick = async function () {
    $("adminMenu").hidden = true;
    await post("/api/auth/logout", {});
    TOKEN = ""; USER = ""; localStorage.removeItem("se_token"); localStorage.removeItem("se_user");
    clearInterval(window._seTimer); window._seTimer = null;
    showLogin("已退出登录");
  };
  $("btnChangePwd").onclick = function () {
    $("adminMenu").hidden = true;
    $("pwdOld").value = ""; $("pwdNew").value = ""; $("pwdNew2").value = "";
    $("pwdErr").hidden = true;
    $("pwdModal").hidden = false;
    setTimeout(function () { $("pwdOld").focus(); }, 50);
  };
  $("btnPwdCancel").onclick = function () { $("pwdModal").hidden = true; };
  $("btnPwdSave").onclick = async function () {
    var err = $("pwdErr");
    if (!$("pwdNew").value || $("pwdNew").value.length < 6) { err.textContent = "新密码至少 6 位"; err.hidden = false; return; }
    if ($("pwdNew").value !== $("pwdNew2").value) { err.textContent = "两次输入的新密码不一致"; err.hidden = false; return; }
    var d = await post("/api/auth/changepwd", { oldPassword: $("pwdOld").value, newPassword: $("pwdNew").value });
    if (d.ok) { $("pwdModal").hidden = true; toast("密码已修改"); }
    else { err.textContent = d.error || "修改失败"; err.hidden = false; }
  };
  $("pwdModal").addEventListener("keydown", function (e) { if (e.key === "Enter") $("btnPwdSave").click(); });

  function setConn(on) {
    $("connDot").className = "dot " + (on ? "on" : "off");
    $("connText").textContent = on ? "云端已连接" : "连接失败";
  }

  // ---------- 导航 ----------
  function go(page) {
    document.querySelectorAll(".nav-item").forEach(function (n) {
      n.classList.toggle("active", n.dataset.page === page);
    });
    document.querySelectorAll(".page").forEach(function (p) {
      p.hidden = p.dataset.page !== page;
    });
    var names = { dashboard: "概览", teams: "团队管理", devices: "设备管理", requests: "加入审批", leaves: "退出审批",
      features: "功能限制", apps: "软件管控", policy: "全局策略", manage: "管理", command: "远程命令",
      rdp: "远程桌面", history: "命令历史", logs: "日志审计", settings: "系统设置" };
    $("crumbPage").textContent = names[page] || page;
    $("content").scrollTop = 0;
    try { localStorage.setItem("se_page", page); } catch (e) { }
    loadPage(page);
  }
  document.addEventListener("click", function (e) {
    var nav = e.target.closest(".nav-item"); if (nav) { go(nav.dataset.page); return; }
    var g = e.target.closest("[data-goto]"); if (g) { go(g.dataset.goto); }
  });

  // ---------- 数据加载 ----------
  async function refreshAll() {
    var h = await api("/api/health");
    setConn(!!h.ok);
    await loadTeams();
    if (TEAM) await loadDetail(TEAM);
    loadPage(currentPage());
  }
  function currentPage() {
    var a = document.querySelector(".nav-item.active"); return a ? a.dataset.page : "dashboard";
  }
  async function loadTeams() {
    var d = await api("/api/teams");
    TEAMS = Array.isArray(d) ? d : [];
    var sel = $("teamSelect");
    var old = TEAM;
    sel.innerHTML = '<option value="">未选择团队</option>' + TEAMS.map(function (t) {
      return '<option value="' + esc(t.code) + '">' + esc(t.name) + " · " + esc(t.code) + "</option>";
    }).join("");
    if (old && TEAMS.some(function (t) { return t.code === old; })) TEAM = old;
    else TEAM = TEAMS.length ? TEAMS[0].code : "";
    sel.value = TEAM;
    // 待审徽标（加入与退出分开计）
    var pending = TEAMS.reduce(function (s, t) { return s + (t.pending || 0); }, 0);
    var pendingLeave = TEAMS.reduce(function (s, t) { return s + (t.pendingLeave || 0); }, 0);
    $("navReqBadge").hidden = pending === 0; $("navReqBadge").textContent = pending;
    $("navLeaveBadge").hidden = pendingLeave === 0; $("navLeaveBadge").textContent = pendingLeave;
    // 概览统计（工作台欢迎横幅）
    $("stTeams").textContent = TEAMS.length;
    $("stDevices").textContent = TEAMS.reduce(function (s, t) { return s + (t.members || 0); }, 0);
    $("stOnline").textContent = TEAMS.reduce(function (s, t) { return s + (t.online || 0); }, 0);
    $("stPending").textContent = pending;
    renderTeamTable();
    fillTargetSelect();
  }
  async function loadDetail(code) {
    var d = await api("/api/teams/" + encodeURIComponent(code));
    DETAIL = d.ok ? d : null;
    return DETAIL;
  }

  function loadPage(page) {
    if (page === "teams") renderTeamTable();
    else if (page === "devices") renderDevices();
    else if (page === "requests") renderRequests();
    else if (page === "leaves") renderLeaves();
    else if (page === "features") renderFeatures();
    else if (page === "apps") renderApps();
    else if (page === "policy") renderPolicy();
    else if (page === "manage") renderManage();
    else if (page === "command") { renderTargets(); renderCmdRecent(); }
    else if (page === "rdp") renderRdp();
    else if (page === "history") renderHistory();
    else if (page === "logs") renderLogs();
    else if (page === "dashboard") renderWelcome();
    else if (page === "settings") { $("apiBase").value = API; syncServerName(); }
  }

  function renderWelcome() {
    var now = new Date();
    var h = now.getHours();
    var hi = h < 6 ? "凌晨好" : h < 11 ? "早上好" : h < 13 ? "中午好" : h < 18 ? "下午好" : "晚上好";
    $("welcomeHi").textContent = hi + "，" + USER + " — 欢迎回到工作台";
    var week = ["日", "一", "二", "三", "四", "五", "六"][now.getDay()];
    $("welcomeDate").textContent = now.getFullYear() + " 年 " + (now.getMonth() + 1) + " 月 " +
      now.getDate() + " 日 · 星期" + week;
    renderDashActivity();
  }

  // ---------- 渲染 ----------
  function renderTeamTable() {
    var tb = $("teamTable").querySelector("tbody");
    $("teamCount").textContent = TEAMS.length + " 个团队";
    if (!TEAMS.length) { tb.innerHTML = '<tr><td colspan="7" class="empty">还没有团队，先创建一个</td></tr>'; return; }
    tb.innerHTML = TEAMS.map(function (t) {
      return "<tr><td><b>" + esc(t.name) + "</b></td><td class='code'>" + esc(t.code) + "</td>" +
        "<td>" + t.members + "</td><td>" + t.online + "</td><td>" + t.pending + "</td>" +
        "<td>" + esc(rel(t.createdAt)) + "</td><td>" +
        "<button class='btn small' data-act='select' data-code='" + esc(t.code) + "'>管理</button> " +
        "<button class='btn small danger' data-act='delteam' data-code='" + esc(t.code) + "'>删除</button></td></tr>";
    }).join("");
  }
  $("teamTable").addEventListener("click", async function (e) {
    var b = e.target.closest("button[data-act]"); if (!b) return;
    if (b.dataset.act === "select") { TEAM = b.dataset.code; $("teamSelect").value = TEAM;
      await loadDetail(TEAM); toast("已切换到团队 " + TEAM); go("devices"); }
    else if (b.dataset.act === "delteam") {
      var name = (TEAMS.find(function (t) { return t.code === b.dataset.code; }) || {}).name || b.dataset.code;
      uiConfirm("删除团队", "确认删除团队「" + name + "」(" + b.dataset.code + ")？该团队的设备、策略与命令记录将一并清除，此操作不可恢复。", async function () {
        var d = await api("/api/teams/" + b.dataset.code, { method: "DELETE" });
        if (d.ok) { if (TEAM === b.dataset.code) TEAM = ""; toast("已删除", "ok"); await refreshAll(); }
        else toast(d.error || "删除失败", "err");
      });
    }
  });

  function renderDevices() {
    var tb = $("devTable").querySelector("tbody");
    if (!TEAM || !DETAIL) { $("devCount").textContent = "0 台设备";
      tb.innerHTML = '<tr><td colspan="6" class="empty">请选择团队</td></tr>'; return; }
    var ms = DETAIL.members || [];
    $("devCount").textContent = ms.length + " 台设备";
    if (!ms.length) { tb.innerHTML = '<tr><td colspan="6" class="empty">还没有设备加入</td></tr>'; return; }
    tb.innerHTML = ms.map(function (m) {
      var on = m.status === "在线";
      return "<tr><td><b>" + esc(m.deviceName) + "</b></td>" +
        "<td><span class='status-pill " + (on ? "on" : "") + "'><i class='d'></i>" + esc(m.status) + "</span></td>" +
        "<td>" + esc(m.ip || "—") + "</td><td>" + esc(rel(m.joinedAt)) + "</td><td>" + esc(rel(m.lastSeen)) + "</td>" +
        "<td><button class='btn small danger' data-dev='" + esc(m.deviceId) + "'>移除</button></td></tr>";
    }).join("");
  }
  $("devTable").addEventListener("click", async function (e) {
    var b = e.target.closest("button[data-dev]"); if (!b) return;
    uiConfirm("移除设备", "确认移除该设备？移除后其成员凭证立即失效，需重新申请加入。", async function () {
      var d = await post("/api/teams/" + TEAM + "/remove", { deviceId: b.dataset.dev });
      if (d.ok) { toast("已移除", "ok"); await loadDetail(TEAM); renderDevices(); }
      else toast(d.error || "移除失败", "err");
    });
  });

  function renderRequests() {
    var tb = $("reqTable").querySelector("tbody");
    var reqs = DETAIL && (DETAIL.requests || []).filter(function (r) { return r.status === "pending" && r.type !== "leave"; }) || [];
    $("reqCount").textContent = reqs.length + " 条";
    if (!TEAM) { tb.innerHTML = '<tr><td colspan="5" class="empty">请选择团队</td></tr>'; return; }
    if (!reqs.length) { tb.innerHTML = '<tr><td colspan="5" class="empty">暂无待处理加入申请</td></tr>'; return; }
    tb.innerHTML = reqs.map(function (r) {
      return "<tr><td><b>" + esc(r.deviceName) + "</b></td>" +
        "<td class='verify-code'>" + esc(r.verificationCode) + "</td>" +
        "<td>" + esc(r.ip || "—") + "</td><td>" + esc(rel(r.createdAt)) + "</td>" +
        "<td><button class='btn small' data-rej='" + esc(r.id) + "'>拒绝</button></td></tr>";
    }).join("");
  }
  function renderLeaves() {
    var tb = $("leaveTable").querySelector("tbody");
    var reqs = DETAIL && (DETAIL.requests || []).filter(function (r) { return r.status === "pending" && r.type === "leave"; }) || [];
    $("leaveCount").textContent = reqs.length + " 条";
    if (!TEAM) { tb.innerHTML = '<tr><td colspan="5" class="empty">请选择团队</td></tr>'; return; }
    if (!reqs.length) { tb.innerHTML = '<tr><td colspan="5" class="empty">暂无待处理退出申请</td></tr>'; return; }
    tb.innerHTML = reqs.map(function (r) {
      return "<tr><td><b>" + esc(r.deviceName) + "</b></td>" +
        "<td class='verify-code'>" + esc(r.verificationCode) + "</td>" +
        "<td>" + esc(r.ip || "—") + "</td><td>" + esc(rel(r.createdAt)) + "</td>" +
        "<td><button class='btn small' data-rej='" + esc(r.id) + "'>驳回</button></td></tr>";
    }).join("");
  }
  async function rejectRequest(e) {
    var b = e.target.closest("button[data-rej]"); if (!b) return;
    await post("/api/teams/" + TEAM + "/reject", { requestId: b.dataset.rej });
    toast("已拒绝", "ok"); await loadDetail(TEAM); renderRequests(); renderLeaves();
  }
  $("reqTable").addEventListener("click", rejectRequest);
  $("leaveTable").addEventListener("click", rejectRequest);

  function renderFeatures() {
    var grid = $("featureGrid");
    $("policyLockBar").hidden = !!TEAM;
    if (!TEAM) {
      grid.innerHTML = '<div class="empty" style="padding:8px">请先在右上角选择团队，再配置功能限制</div>';
      return;
    }
    var pol = DETAIL && DETAIL.policy ? DETAIL.policy : { disabledFeatures: [] };
    var dis = pol.disabledFeatures || [];
    grid.innerHTML = FEATURES.map(function (f) {
      var off = dis.indexOf(f.tag) >= 0;
      return "<div class='feature-item " + (off ? "disabled" : "") + "'>" +
        "<div><div class='f-name'>" + esc(f.name) + "</div><div class='f-tag'>" + esc(f.tag) + "</div></div>" +
        "<input type='checkbox' class='switch' data-feat='" + f.tag + "' " + (off ? "" : "checked") + "></div>";
    }).join("");
  }
  $("featureGrid").addEventListener("change", saveFeatures);
  async function saveFeatures() {
    if (!TEAM) return;
    var dis = [];
    $("featureGrid").querySelectorAll("input[data-feat]").forEach(function (i) { if (!i.checked) dis.push(i.dataset.feat); });
    var d = await api("/api/teams/" + TEAM + "/policy", { method: "PUT", body: JSON.stringify({ disabledFeatures: dis }) });
    if (d.ok) { DETAIL.policy = d.policy; toast("功能限制已下发 (" + dis.length + " 项禁用)"); renderFeatures(); }
    else toast(d.error || "保存失败");
  }

  function renderApps() {
    var box = $("appList");
    var pol = DETAIL && DETAIL.policy ? DETAIL.policy : { blockedApps: [] };
    var apps = pol.blockedApps || [];
    $("appCount").textContent = apps.length + " 项";
    if (!apps.length) { box.innerHTML = '<span class="empty" style="padding:4px">暂无禁用软件</span>'; return; }
    box.innerHTML = apps.map(function (a) {
      return "<span class='chip'>" + esc(a) + "<span class='x' data-app='" + esc(a) + "'>×</span></span>";
    }).join("");
  }
  $("appList").addEventListener("click", async function (e) {
    var x = e.target.closest(".x"); if (!x || !TEAM) return;
    var pol = DETAIL.policy; var apps = (pol.blockedApps || []).filter(function (a) { return a !== x.dataset.app; });
    var d = await api("/api/teams/" + TEAM + "/policy", { method: "PUT", body: JSON.stringify({ blockedApps: apps }) });
    if (d.ok) { DETAIL.policy = d.policy; renderApps(); toast("已移除"); }
  });

  function renderPolicy() {
    var pol = DETAIL && DETAIL.policy ? DETAIL.policy : defaultPolicy();
    $("polEnabled").checked = pol.enabled !== false;
    $("polScan").checked = pol.allowScan !== false;
    $("polCommands").checked = pol.allowCommands !== false;
    $("polView").checked = pol.allowView !== false;
    $("polControl").checked = pol.allowControl !== false;
    $("polSilent").checked = !!pol.silentMode;
    $("polNote").value = pol.note || "";
  }
  function renderManage() {
    var pol = DETAIL && DETAIL.policy ? DETAIL.policy : {};
    $("mgrAntiKill").checked = !!pol.antiKill;
    $("mgrQuietStart").value = pol.quietStart || "";
    $("mgrQuietEnd").value = pol.quietEnd || "";
    var cfg = pol.clientConfig || {};
    $("mgrCfgInterval").value = String(cfg.fleetIntervalSec || 2);
    // 每个"不调整"控件置空；有值则回填
    $("cfgAutoRun").checked = cfg.autoRun === true;
    $("cfgUsbFloat").checked = cfg.usbFloat !== false;   // 客户端默认开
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
    $("cfgCloudEngine").checked = cfg.cloudEngine !== false;  // 默认开
    $("cfgCloudGuard").checked = cfg.cloudGuard !== false;    // 默认开
    $("cfgContextScan").checked = cfg.contextScan !== false;  // 默认开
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
  $("btnSaveManage").onclick = async function () {
    if (!TEAM) { toast("请先选择团队"); return; }
    var qs = $("mgrQuietStart").value, qe = $("mgrQuietEnd").value;
    if ((qs && !qe) || (!qs && qe)) { toast("停用时段需要开始与结束成对填写", "err"); return; }
    // "不调整"的下拉/输入留空时不下发该键，客户端保持本地值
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
    var d = await api("/api/teams/" + TEAM + "/policy", { method: "PUT", body: JSON.stringify({
      antiKill: $("mgrAntiKill").checked,
      quietStart: qs, quietEnd: qe,
      clientConfig: cfg
    }) });
    if (d.ok) { DETAIL.policy = d.policy; $("manageSaved").hidden = false;
      setTimeout(function () { $("manageSaved").hidden = true; }, 2000); toast("管理设置已保存并下发"); }
    else toast(d.error || "保存失败", "err");
  };
  function defaultPolicy() { return { enabled: true, allowScan: true, allowCommands: true, allowView: true, allowControl: true, silentMode: false }; }

  function fillTargetSelect() {
    // 在命令页填充设备目标
    renderTargets();
  }
  function renderTargets() {
    var sel = $("cmdTarget");
    var ms = DETAIL && DETAIL.members || [];
    sel.innerHTML = '<option value="all">全部设备</option>' + ms.map(function (m) {
      return '<option value="' + esc(m.deviceId) + '">' + esc(m.deviceName) + "</option>";
    }).join("");
  }

  var STATUS_CN = { pending: "待执行", delivered: "已送达", done: "已完成", failed: "失败", blocked: "已拦截" };

  function renderCmdRecent() {
    var box = $("cmdRecent");
    var cmds = DETAIL && DETAIL.commands || [];
    if (!cmds.length) { box.innerHTML = '<div class="empty">暂无命令</div>'; return; }
    box.innerHTML = cmds.slice(0, 8).map(function (c) {
      return "<div class='activity-item'><div class='a-time'>" + esc(rel(c.createdAt)) + "</div>" +
        "<div class='a-body'><div class='a-action'>" + esc(TYPE_NAME[c.type] || c.type) +
        "<span class='badge-inline'>" + esc(STATUS_CN[c.status] || c.status) + "</span></div>" +
        "<div class='a-detail'>" + esc(c.text || "") + "</div></div></div>";
    }).join("");
  }

  var HIST_PAGE = 0, LOG_PAGE = 0, PAGE_SIZE = 20;

  function renderPager(el, total, page, cb) {
    var pages = Math.max(1, Math.ceil(total / PAGE_SIZE));
    if (pages <= 1) { el.innerHTML = ""; return; }
    var html = "<button class='btn small' data-pg='" + (page - 1) + "'" + (page <= 0 ? " disabled" : "") + ">‹ 上一页</button>" +
      "<span class='pager-info'>第 " + (page + 1) + " / " + pages + " 页 · 共 " + total + " 条</span>" +
      "<button class='btn small' data-pg='" + (page + 1) + "'" + (page >= pages - 1 ? " disabled" : "") + ">下一页 ›</button>";
    el.innerHTML = html;
    el.querySelectorAll("button[data-pg]").forEach(function (b) {
      b.onclick = function () { var p = parseInt(b.dataset.pg, 10); if (!isNaN(p) && p >= 0) cb(p); };
    });
  }

  function renderHistory() {
    var tb = $("histTable").querySelector("tbody");
    var cmds = DETAIL && DETAIL.commands || [];
    $("histCount").textContent = cmds.length + " 条";
    if (!cmds.length) { tb.innerHTML = '<tr><td colspan="6" class="empty">暂无命令记录</td></tr>'; $("histPager").innerHTML = ""; return; }
    var slice = cmds.slice(HIST_PAGE * PAGE_SIZE, (HIST_PAGE + 1) * PAGE_SIZE);
    tb.innerHTML = slice.map(function (c) {
      var st = c.status === "pending" ? "pending" : (c.status === "done" ? "on" : "");
      return "<tr><td>" + esc(rel(c.createdAt)) + "</td><td>" + esc(TYPE_NAME[c.type] || c.type) + "</td>" +
        "<td>" + esc(c.text || "—") + "</td><td>" + esc(c.deviceId === "all" ? "全部" : (c.deviceId || "全部")) + "</td>" +
        "<td><span class='status-pill " + st + "'><i class='d'></i>" + esc(STATUS_CN[c.status] || c.status) + "</span></td>" +
        "<td>" + esc(c.result || "—") + "</td></tr>";
    }).join("");
    renderPager($("histPager"), cmds.length, HIST_PAGE, function (p) { HIST_PAGE = p; renderHistory(); });
  }

  var LOGS_CACHE = [];

  function renderDashActivity() {
    api("/api/activity?limit=8").then(function (d) {
      var box = $("dashActivity"); var logs = d.logs || [];
      if (!logs.length) { box.innerHTML = '<div class="empty">暂无活动</div>'; return; }
      box.innerHTML = logs.map(function (l) {
        return "<div class='activity-item'><div class='a-time'>" + esc(rel((l.time || "").slice(11))) + "</div>" +
          "<div class='a-body'><div class='a-action'>" + esc(l.action) +
          "<span class='level-tag " + esc(l.level) + "'>" + esc(l.level) + "</span></div>" +
          "<div class='a-detail'>" + esc(l.detail) + (l.device ? " · " + esc(l.device) : "") + "</div></div></div>";
      }).join("");
    });
  }

  function renderLogs() {
    api("/api/activity?limit=500").then(function (d) {
      LOGS_CACHE = d.logs || [];
      var tb = $("logTable").querySelector("tbody");
      if (!LOGS_CACHE.length) { tb.innerHTML = '<tr><td colspan="6" class="empty">暂无日志</td></tr>'; $("logPager").innerHTML = ""; return; }
      if (LOG_PAGE * PAGE_SIZE >= LOGS_CACHE.length) LOG_PAGE = 0;
      var slice = LOGS_CACHE.slice(LOG_PAGE * PAGE_SIZE, (LOG_PAGE + 1) * PAGE_SIZE);
      tb.innerHTML = slice.map(function (l) {
        return "<tr><td>" + esc(rel(l.time)) + "</td>" +
          "<td><span class='level-tag " + esc(l.level) + "'>" + esc(l.level) + "</span></td>" +
          "<td>" + esc(l.action) + "</td><td>" + esc(l.detail) + "</td>" +
          "<td>" + esc(l.team || "—") + "</td><td>" + esc(l.device || "—") + "</td></tr>";
      }).join("");
      renderPager($("logPager"), LOGS_CACHE.length, LOG_PAGE, function (p) { LOG_PAGE = p; renderLogs(); });
    });
  }

  function syncServerName() {
    api("/api/settings").then(function (d) { if (d.ok) $("srvName").value = d.serverName || ""; });
  }

  // ---------- 事件绑定 ----------
  // 彩虹速度 1..20（1 最慢，20 最快）
  (function () {
    var sel = $("cfgRainbowSpeed");
    if (sel && !sel.options.length)
      for (var i = 1; i <= 20; i++) {
        var o = document.createElement("option");
        o.value = String(i); o.textContent = String(i);
        sel.appendChild(o);
      }
  })();

  $("btnRefresh").onclick = function () { refreshAll(); toast("已刷新"); };
  $("teamSelect").onchange = async function (e) { TEAM = e.target.value;
    HIST_PAGE = 0; LOG_PAGE = 0;
    if (TEAM) await loadDetail(TEAM); else DETAIL = null; loadPage(currentPage()); };

  $("btnCreateTeam").onclick = async function () {
    var name = $("newTeamName").value.trim(); if (!name) { toast("请输入团队名称", "err"); return; }
    var d = await post("/api/teams", { name: name });
    var box = $("createResult"); box.hidden = false;
    if (d.ok) { box.innerHTML = "团队创建成功，集控码：<span class='code'>" + esc(d.code) + "</span> — 发给客户端输入";
      $("newTeamName").value = ""; toast("团队已创建", "ok"); await loadTeams(); TEAM = d.code; $("teamSelect").value = TEAM; await loadDetail(TEAM); }
    else { box.textContent = d.error || "创建失败"; toast(d.error || "创建失败", "err"); }
  };
  $("newTeamName").addEventListener("keydown", function (e) { if (e.key === "Enter") $("btnCreateTeam").click(); });

  $("btnAddApp").onclick = async function () {
    var a = $("newApp").value.trim().toLowerCase().replace(/\.exe$/i, "");
    if (!a) { toast("请输入进程名", "err"); return; }
    if (!TEAM) { toast("请先选择团队", "err"); return; }
    if (!DETAIL) await loadDetail(TEAM);
    var apps = (DETAIL.policy && DETAIL.policy.blockedApps || []).slice();
    if (apps.indexOf(a) >= 0) { toast("已在列表中"); return; }
    apps.push(a);
    var d = await api("/api/teams/" + TEAM + "/policy", { method: "PUT", body: JSON.stringify({ blockedApps: apps }) });
    if (d.ok) { DETAIL.policy = d.policy; $("newApp").value = ""; renderApps(); toast("已添加 " + a, "ok"); }
    else toast(d.error || "添加失败", "err");
  };
  $("newApp").addEventListener("keydown", function (e) { if (e.key === "Enter") $("btnAddApp").click(); });

  $("btnSavePolicy").onclick = async function () {
    if (!TEAM) { toast("请先选择团队"); return; }
    var d = await api("/api/teams/" + TEAM + "/policy", { method: "PUT", body: JSON.stringify({
      enabled: $("polEnabled").checked, allowScan: $("polScan").checked,
      allowCommands: $("polCommands").checked, allowView: $("polView").checked,
      allowControl: $("polControl").checked, silentMode: $("polSilent").checked,
      note: $("polNote").value.trim() }) });
    if (d.ok) { DETAIL.policy = d.policy; $("policySaved").hidden = false;
      setTimeout(function () { $("policySaved").hidden = true; }, 2000); toast("策略已保存"); }
  };

  $("btnSendCmd").onclick = async function () {
    if (!TEAM) { toast("请先选择团队", "err"); return; }
    var type = $("cmdType").value, target = $("cmdTarget").value, text = $("cmdText").value.trim();
    var d = await post("/api/teams/" + TEAM + "/commands", { type: type, deviceId: target, text: text, payload: {} });
    var box = $("cmdResult"); box.hidden = false;
    if (d.ok) { box.textContent = "✓ 命令已下发 (" + (TYPE_NAME[type] || type) + ")";
      $("cmdText").value = ""; toast("已下发", "ok"); await loadDetail(TEAM); renderCmdRecent(); }
    else { box.textContent = d.error || "下发失败"; toast(d.error || "下发失败", "err"); }
  };
  $("cmdText").addEventListener("keydown", function (e) { if (e.key === "Enter") $("btnSendCmd").click(); });
  document.querySelectorAll(".preset").forEach(function (p) {
    p.onclick = function () { $("cmdType").value = p.dataset.type; $("cmdText").value = p.dataset.text; };
  });

  $("btnClearLogs").onclick = function () {
    uiConfirm("清空日志", "确认清空所有审计日志？清空后不可恢复。", async function () {
      await post("/api/clearlogs", {}); LOG_PAGE = 0; toast("已清空", "ok"); renderLogs();
    });
  };

  $("btnSaveApi").onclick = function () {
    API = $("apiBase").value.trim().replace(/\/+$/, "");
    localStorage.setItem("se_api", API); toast("已保存，重新连接…"); refreshAll();
  };
  $("btnSaveSrv").onclick = async function () {
    var d = await api("/api/settings", { method: "PUT", body: JSON.stringify({ serverName: $("srvName").value.trim() }) });
    toast(d.ok ? "已保存" : "保存失败");
  };

  // ---------- 远程桌面 ----------
  var RDP = { watching: false, device: "", timer: null, fps: 0, lastTs: 0, frames: 0, fpsAt: 0 };

  function renderRdp() {
    var ms = DETAIL && DETAIL.members || [];
    var sel = $("rdpDevice");
    var old = RDP.device || sel.value;
    sel.innerHTML = ms.length ? ms.map(function (m) {
      return '<option value="' + esc(m.deviceId) + '">' + esc(m.deviceName) + (m.viewing ? "（观看中）" : "") + "</option>";
    }).join("") : '<option value="">团队内暂无设备</option>';
    if (old && ms.some(function (m) { return m.deviceId === old; })) sel.value = old;
    updateRdpUi();
  }

  function updateRdpUi() {
    $("btnWatch").textContent = RDP.watching ? "停止观看" : "开始观看";
    $("btnWatch").classList.toggle("danger", RDP.watching);
    var st = $("rdpStatus");
    if (RDP.watching) st.textContent = "观看中 · " + RDP.device.slice(0, 8) + " · " + RDP.fps + " 帧/秒";
    else st.textContent = "未开始";
    $("rdpStage").classList.toggle("live", RDP.watching && $("rdpControl").checked);
  }

  function startWatch() {
    if (!TEAM) { toast("请先选择团队", "err"); return; }
    var dev = $("rdpDevice").value;
    if (!dev) { toast("团队内暂无设备", "err"); return; }
    RDP.watching = true; RDP.device = dev; RDP.frames = 0; RDP.fpsAt = Date.now(); RDP.lastTs = 0;
    $("rdpEmpty").hidden = true;
    $("rdpStage").classList.add("live");
    updateRdpUi();
    pullLoop();
  }

  function stopWatch() {
    RDP.watching = false;
    clearTimeout(RDP.timer); RDP.timer = null;
    var img = $("rdpImg");
    img.hidden = true; img.removeAttribute("src");
    $("rdpEmpty").hidden = false;
    $("rdpStage").classList.remove("live");
    updateRdpUi();
  }

  async function pullLoop() {
    if (!RDP.watching) return;
    var t0 = Date.now();
    try {
      var r = await fetch(apiBase() + "/api/teams/" + encodeURIComponent(TEAM) + "/frame/" + encodeURIComponent(RDP.device) + "?after=" + RDP.lastTs,
        { headers: { "X-Auth-Token": TOKEN } });
      if (r.status === 204) {
        // 画面没更新，什么都不用画
      } else if (r.ok) {
        var blob = await r.blob();
        if (blob.size > 0) {
          var img = $("rdpImg");
          if (img._url) URL.revokeObjectURL(img._url);
          img._url = URL.createObjectURL(blob);
          img.src = img._url; img.hidden = false;
          RDP.lastTs = parseInt(r.headers.get("X-Frame-Ts") || "0", 10) || RDP.lastTs;
          RDP.frames++;
          var now = Date.now();
          if (now - RDP.fpsAt >= 3000) {
            RDP.fps = Math.round(RDP.frames * 1000 / (now - RDP.fpsAt));
            RDP.frames = 0; RDP.fpsAt = now;
          }
        }
      } else if (r.status === 404) {
        // 设备还没上传第一帧，静默等待
      } else {
        var d = {}; try { d = await r.json(); } catch (e) { }
        if (d.error) { toast(d.error, "err"); stopWatch(); return; }
      }
    } catch (e) { /* 网络抖动，下轮重试 */ }
    updateRdpUi();
    if (RDP.watching) RDP.timer = setTimeout(pullLoop, Math.max(0, 180 - (Date.now() - t0)));
  }

  function rdpSend(type, payload) {
    if (!RDP.watching || !$("rdpControl").checked) return;
    post("/api/teams/" + TEAM + "/commands", { type: type, deviceId: RDP.device, payload: payload });
  }

  function rdpPoint(e) {
    var img = $("rdpImg"), rect = img.getBoundingClientRect();
    if (!img.naturalWidth) return null;
    return { x: Math.min(1, Math.max(0, (e.clientX - rect.left) / rect.width)),
             y: Math.min(1, Math.max(0, (e.clientY - rect.top) / rect.height)) };
  }

  $("btnWatch").onclick = function () { RDP.watching ? stopWatch() : startWatch(); };
  $("rdpControl").onchange = updateRdpUi;
  $("rdpDevice").onchange = function () { RDP.device = $("rdpDevice").value; if (RDP.watching) { stopWatch(); startWatch(); } };

  var stage = $("rdpStage");
  stage.addEventListener("click", function (e) {
    if (!RDP.watching || !$("rdpControl").checked) return;
    var p = rdpPoint(e); if (p) rdpSend("mouse", { action: "click", x: p.x, y: p.y });
    stage.focus();
  });
  stage.addEventListener("dblclick", function (e) {
    var p = rdpPoint(e); if (p && RDP.watching && $("rdpControl").checked) rdpSend("mouse", { action: "dbl", x: p.x, y: p.y });
  });
  stage.addEventListener("contextmenu", function (e) {
    e.preventDefault();
    var p = rdpPoint(e); if (p && RDP.watching && $("rdpControl").checked) rdpSend("mouse", { action: "right", x: p.x, y: p.y });
  });
  stage.addEventListener("wheel", function (e) {
    if (!RDP.watching || !$("rdpControl").checked) return;
    e.preventDefault();
    var p = rdpPoint(e); if (p) rdpSend("mouse", { action: "wheel", x: p.x, y: p.y, dy: e.deltaY > 0 ? 1 : -1 });
  }, { passive: false });
  stage.addEventListener("keydown", function (e) {
    if (!RDP.watching || !$("rdpControl").checked) return;
    var k = e.key;
    if (k === "F5" || (k === "r" && (e.ctrlKey || e.metaKey))) return;  // 保留浏览器刷新
    if (k.length === 1 && !e.ctrlKey && !e.altKey && !e.metaKey) {
      // 普通字符：避免浏览器快捷键，直接输入
      if (k === " ") e.preventDefault();
      rdpSend("key", { text: k });
    } else {
      var specials = ["Enter", "Backspace", "Tab", "Escape", "Delete", "Home", "End", "PageUp", "PageDown", "ArrowLeft", "ArrowUp", "ArrowRight", "ArrowDown"];
      if (specials.indexOf(k) >= 0) {
        e.preventDefault();
        var map = { Enter: "enter", Backspace: "backspace", Tab: "tab", Escape: "esc", Delete: "delete",
          Home: "home", End: "end", PageUp: "pageup", PageDown: "pagedown",
          ArrowLeft: "left", ArrowUp: "up", ArrowRight: "right", ArrowDown: "down" };
        rdpSend("key", { text: map[k] });
      } else if (e.key === "F5") { /* handled above */ }
    }
  });

  // ---------- 主题（浅色 / 深色 / 自动跟随系统） ----------
  var THEME_KEY = "se_theme";
  var THEME_ORDER = ["light", "dark", "auto"];
  var THEME_NAME = { light: "浅色模式", dark: "深色模式", auto: "跟随系统" };
  var THEME_ICON = { light: "☀", dark: "☾", auto: "◐" };
  var mq = window.matchMedia ? matchMedia("(prefers-color-scheme: dark)") : null;

  function themeMode() {
    return window.__themeParam || localStorage.getItem(THEME_KEY) || "auto";
  }

  function applyTheme() {
    var t = themeMode();
    var dark = t === "dark" || (t === "auto" && mq && mq.matches);
    document.documentElement.classList.toggle("dark", dark);
    var icon = THEME_ICON[t];
    ["themeBtn", "loginThemeBtn"].forEach(function (id) {
      var b = $(id); if (b) { b.textContent = icon; b.title = "当前：" + THEME_NAME[t] + "（点击切换）"; }
    });
  }

  function cycleTheme() {
    var cur = themeMode();
    var next = THEME_ORDER[(THEME_ORDER.indexOf(cur) + 1) % THEME_ORDER.length];
    localStorage.setItem(THEME_KEY, next);
    applyTheme();
    toast("已切换为" + THEME_NAME[next], "ok");
  }

  ["themeBtn", "loginThemeBtn"].forEach(function (id) {
    var b = $(id); if (b) b.onclick = cycleTheme;
  });
  if (mq) {
    var onScheme = mq.addEventListener ? mq.addEventListener.bind(mq) : mq.addListener.bind(mq);
    onScheme("change", function () {
      if ((localStorage.getItem(THEME_KEY) || "auto") === "auto") applyTheme();
    });
  }
  applyTheme();

  // ---------- 启动 ----------
  $("apiBase").value = API;
  tryResume();
})();
