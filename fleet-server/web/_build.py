# -*- coding: utf-8 -*-
"""一次性构建脚本：把原 SPA index.html 拆成多页面 HTML。
从 index.html 提取每个 <section class="page" data-page="xxx"> 的内部 HTML，
套进统一的 Fluent 页面模板，输出到同目录的 xxx.html。
"""
import re, os, io

HERE = os.path.dirname(os.path.abspath(__file__))
# 源：git 里的原始 SPA（含各 <section data-page>），避免从已生成的页面二次提取
SRC_FILE = os.environ.get("SE_SRC", os.path.join(HERE, "_spa_source.html"))
src = io.open(SRC_FILE, encoding="utf-8").read()

# 提取各 page section 内部 HTML
sections = {}
for m in re.finditer(r'<section class="page" data-page="([a-z]+)"[^>]*>(.*?)</section>', src, re.S):
    sections[m.group(1)] = m.group(2).strip()

PAGES = {
    "dashboard": "概览", "teams": "团队管理", "devices": "设备管理",
    "requests": "加入审批", "leaves": "退出审批", "features": "功能限制",
    "apps": "软件管控", "policy": "全局策略", "manage": "管理",
    "command": "远程命令", "rdp": "远程桌面", "history": "命令历史",
    "logs": "日志审计", "settings": "系统设置",
}
print("sections found:", sorted(sections.keys()))

def nav_html(current):
    groups = [
        ("navg.work", "工作台", [
            ("dashboard", "ico-dash", "nav.dashboard"), ("teams", "ico-team", "nav.teams"),
            ("devices", "ico-device", "nav.devices"), ("requests", "ico-approve", "nav.requests"),
            ("leaves", "ico-leave", "nav.leaves")]),
        ("navg.policy", "策略与管控", [
            ("features", "ico-shield", "nav.features"), ("apps", "ico-ban", "nav.apps"),
            ("policy", "ico-setting", "nav.policy"), ("manage", "ico-shield", "nav.manage")]),
        ("navg.ops", "运维", [
            ("command", "ico-term", "nav.command"), ("rdp", "ico-screen", "nav.rdp"),
            ("history", "ico-history", "nav.history"), ("logs", "ico-log", "nav.logs")]),
        ("navg.sys", "系统", [("settings", "ico-gear", "nav.settings")]),
    ]
    out = []
    for gkey, gname, items in groups:
        out.append('      <div class="nav-group">')
        out.append('        <div class="nav-group-title" data-i18n="%s">%s</div>' % (gkey, gname))
        for page, ico, nkey in items:
            active = ' active' if page == current else ''
            badge = ''
            if page == "requests": badge = '<span class="badge" id="navReqBadge" hidden>0</span>'
            if page == "leaves": badge = '<span class="badge" id="navLeaveBadge" hidden>0</span>'
            out.append('        <a class="nav-item%s" data-page="%s" href="%s"><span class="ni %s"></span><span data-i18n="%s">%s</span>%s</a>'
                       % (active, page, ("/web/index.html" if page == "dashboard" else "/web/" + page + ".html"), ico, nkey, PAGES[page], badge))
        out.append('      </div>')
    return "\n".join(out)

TPL = u'''<!doctype html>
<html lang="zh-CN">
<head><link rel="icon" href="/favicon.ico" sizes="any"><link rel="icon" type="image/png" sizes="32x32" href="/favicon-32x32.png"><link rel="icon" type="image/png" sizes="48x48" href="/favicon-48x48.png"><link rel="icon" type="image/png" sizes="96x96" href="/favicon-96x96.png"><link rel="icon" type="image/png" sizes="192x192" href="/favicon-192x192.png"><link rel="apple-touch-icon" sizes="180x180" href="/apple-touch-icon.png"><link rel="manifest" href="/site.webmanifest"><meta name="theme-color" content="#2e9e5b">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{title} · SevenEndpoint 集控平台</title>
<script>
(function(){{try{{
var p=new URLSearchParams(location.search).get("theme");
if(p)window.__themeParam=p;
var t=window.__themeParam||localStorage.getItem("sevenendpoint-theme")||"auto";
var d=t==="dark"||(t==="auto"&&window.matchMedia&&matchMedia("(prefers-color-scheme: dark)").matches);
if(d)document.documentElement.classList.add("dark");}}catch(e){{}})();
</script>
<script>{login_guard}</script>
<link rel="stylesheet" href="/web/styles.css">
<link rel="stylesheet" href="/web/official.css">
</head>
<body data-page="{page}">

<!-- 主应用 -->
<div class="app" id="app" hidden>
  <aside class="sidebar">
    <div class="brand">
      <div class="brand-logo"><img src="/web/sevenendpoint.png" alt="SevenEndpoint"></div>
      <div class="brand-text">
        <div class="brand-title" data-i18n="brand">集控管理平台</div>
        <div class="brand-sub">SevenEndpoint Console</div>
      </div>
    </div>
    <nav class="nav" id="nav">
      <a class="site-return" href="/" data-i18n="top.website">官方网站</a>
{nav}
    </nav>
    <div class="sidebar-foot">
      <span class="dot" id="connDot"></span><span id="connText" data-i18n="conn.connecting">连接中…</span>
    </div>
  </aside>

  <div class="main">
    <header class="topbar">
      <div class="crumb"><span data-i18n="brand">集控平台</span><span class="sep">/</span><span id="crumbPage">{title}</span></div>
      <div class="topbar-right">
        <div class="team-switch">
          <label data-i18n="top.cur">当前团队</label>
          <select id="teamSelect"><option value="" data-i18n="top.noTeam">未选择团队</option></select>
        </div>
        <button class="btn ghost" id="btnRefresh" data-i18n="top.refresh" title="刷新">↻ 刷新</button>
        <select id="langSel" class="input" style="max-width:130px" data-i18n-title="top.lang" title="界面语言"></select>
        <button class="theme-btn" id="themeBtn" data-i18n-title="login.themeTitle" title="切换主题（浅色/深色/自动）"></button>
        <div class="admin" id="adminMenuBtn">
          <div class="avatar" id="adminAvatar" data-i18n="top.admin">管</div>
          <div class="admin-name" id="adminName" data-i18n="top.adminName">管理员</div>
          <span class="caret">▾</span>
          <div class="admin-menu" id="adminMenu" hidden>
            <div class="admin-menu-head">
              <div class="avatar big" id="menuAvatar" data-i18n="top.admin">管</div>
              <div><div class="menu-user" id="menuUser">admin</div><div class="menu-role" data-i18n="top.role">管理员</div></div>
            </div>
            <div class="admin-menu-item" id="btnChangePwd" data-i18n="top.chpwd">修改密码</div>
            <div class="admin-menu-item danger" id="btnLogout" data-i18n="top.logout">退出登录</div>
          </div>
        </div>
      </div>
    </header>

    <main class="content" id="content">
      <section class="page">
{body}
      </section>
    </main>
  </div>
</div>

<!-- 确认弹窗 -->
<div class="modal-mask" id="confirmModal" hidden>
  <div class="modal">
    <div class="modal-title" id="confirmTitle">确认操作</div>
    <div class="confirm-text" id="confirmText"></div>
    <div class="modal-btns">
      <button class="btn" id="btnConfirmCancel" data-i18n="m.cancel">取消</button>
      <button class="btn danger" id="btnConfirmOk" data-i18n="m.ok">确认</button>
    </div>
  </div>
</div>
<!-- 修改密码弹窗 -->
<div class="modal-mask" id="pwdModal" hidden>
  <div class="modal">
    <div class="modal-title" data-i18n="m.pwd">修改密码</div>
    <input id="pwdOld" class="login-input" type="password" data-i18n-ph="m.oldPh" placeholder="原密码">
    <input id="pwdNew" class="login-input" type="password" data-i18n-ph="m.newPh" placeholder="新密码（至少 6 位）">
    <input id="pwdNew2" class="login-input" type="password" data-i18n-ph="m.new2Ph" placeholder="确认新密码">
    <div class="login-err" id="pwdErr" hidden></div>
    <div class="modal-btns">
      <button class="btn" id="btnPwdCancel" data-i18n="m.cancel">取消</button>
      <button class="btn primary" id="btnPwdSave" data-i18n="m.save">保存</button>
    </div>
  </div>
</div>
<div class="toast" id="toast" hidden></div>

<script src="/web/i18n.js"></script>
<script src="/web/shell.js"></script>
<script src="/web/page-{page}.js"></script>
</body>
</html>
'''

# 无 token 时同步跳转登录页（防业务页面闪一下空白）；preview=1 跳过
LOGIN_GUARD = u'''(function(){try{
if(new URLSearchParams(location.search).get("preview")==="1")return;
/* SSO：登录态由服务端校验，不再使用本地 token */
}catch(e){}})();'''

# 独立登录页
LOGIN_TPL = u'''<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>登录 · SevenEndpoint 集控平台</title>
<script>
(function(){try{
var p=new URLSearchParams(location.search).get("theme");
if(p)window.__themeParam=p;
var t=window.__themeParam||localStorage.getItem("sevenendpoint-theme")||"auto";
var d=t==="dark"||(t==="auto"&&window.matchMedia&&matchMedia("(prefers-color-scheme: dark)").matches);
if(d)document.documentElement.classList.add("dark");}catch(e){}})();
</script>
<link rel="stylesheet" href="/web/styles.css">
<link rel="stylesheet" href="/web/official.css">
</head>
<body data-page="login">

<div class="login-page" id="loginPage">
  <a class="site-return login-return" href="/" data-i18n="top.website">官方网站</a>
  <div class="login-card">
    <div class="login-logo"><img src="/web/sevenendpoint.png" alt="SevenEndpoint"></div>
    <h1 class="login-title" data-i18n="login.title">集控管理平台</h1>
    <div class="login-sub" data-i18n="login.sub">SevenEndpoint Console · 管理员登录</div>
    <div class="login-form">
      <input id="loginUser" class="login-input" data-i18n-ph="login.user" placeholder="用户名" autocomplete="username" aria-label="Username">
      <input id="loginPwd" class="login-input" type="password" data-i18n-ph="login.pwd" placeholder="密码" autocomplete="current-password" aria-label="Password">
      <div class="login-err" id="loginErr" hidden></div>
      <button class="login-btn" id="btnLogin" data-i18n="login.btn">登 录</button>
    </div>
    <div class="lang-row">
      <label for="langSel" data-i18n="top.lang">界面语言</label>
      <select id="langSel" class="input"></select>
    </div>
  </div>
  <button class="theme-btn fixed" id="loginThemeBtn" data-i18n-title="login.themeTitle" title="切换主题（浅色/深色/自动）"></button>
</div>

<script src="/web/i18n.js"></script>
<script src="/web/login.js"></script>
</body>
</html>
'''

for page, title in PAGES.items():
    if page not in sections:
        print("SKIP (no section):", page)
        continue
    html = TPL.format(page=page, title=title, nav=nav_html(page), body=sections[page], login_guard=LOGIN_GUARD)
    out = "index.html" if page == "dashboard" else page + ".html"
    io.open(os.path.join(HERE, out), "w", encoding="utf-8").write(html)
    print("wrote", out)

io.open(os.path.join(HERE, "login.html"), "w", encoding="utf-8").write(LOGIN_TPL)
print("wrote login.html")

