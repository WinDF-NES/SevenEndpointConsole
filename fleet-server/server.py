#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
SevenEndpoint 集控云端服务端 (Fleet Cloud)
=============================================
零依赖，仅用 Python 标准库。单文件即可运行。

启动:
    python server.py                 # 监听 0.0.0.0:29531
    python server.py --port 8080     # 自定义端口
    python server.py --host 127.0.0.1

功能:
  * 团队 / 集控码管理
  * 客户端加入握手 (申请 -> 验证码 -> 批准)
  * 成员心跳、在线状态
  * 策略下发 (禁用功能 / 禁用软件 / 全局开关)
  * 结构化远程命令 (消息 / 锁屏 / 扫描 / 打开网址 / 重启 / 关机 / 执行命令 / 刷新策略)
  * 命令回执与审计日志
  * 托管网页管理端 (web/ 目录)
  * CORS，便于把网页单独部署到其它静态服务器

数据持久化到同目录 fleet_data.json。
"""

import argparse
import base64
import hashlib
import json
import os
import secrets
import string
import sys
import threading
import time
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlparse, parse_qs, unquote

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
WEB_DIR = os.path.join(BASE_DIR, "web")
DATA_FILE = os.path.join(BASE_DIR, "fleet_data.json")
LOCK = threading.RLock()

# ---------------------------------------------------------------------------
# 持久化
# ---------------------------------------------------------------------------
DEFAULT_DATA = {
    "teams": [],       # [{code,name,createdAt,requests:[],members:[]}]
    "commands": [],    # [{...}]
    "policies": {},    # code -> policy dict
    "logs": [],        # [{...}]
    "accounts": {},    # {username: {salt, hash, createdAt, role}}
    "sessions": {},    # {token: {user, createdAt, ip}}
    "settings": {"serverName": "SevenEndpoint 集控云端", "maxLogs": 2000},
}


def now():
    return datetime.now().strftime("%Y-%m-%d %H:%M:%S")


def hm():
    return datetime.now().strftime("%H:%M:%S")


def load_data():
    if not os.path.exists(DATA_FILE):
        json.dump(DEFAULT_DATA, open(DATA_FILE, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
        return json.loads(json.dumps(DEFAULT_DATA))
    try:
        d = json.load(open(DATA_FILE, "r", encoding="utf-8"))
    except Exception:
        # 主文件损坏时尝试上次原子写残留的 .tmp，仍失败才回到默认数据
        try:
            d = json.load(open(DATA_FILE + ".tmp", "r", encoding="utf-8"))
            print("  [数据] 主数据文件损坏，已从备份 fleet_data.json.tmp 恢复")
        except Exception:
            d = json.loads(json.dumps(DEFAULT_DATA))
            print("  [警告] 数据文件损坏且无可用备份，已重置为默认数据")
    for k, v in DEFAULT_DATA.items():
        d.setdefault(k, v)
    d["settings"] = {**DEFAULT_DATA["settings"], **(d.get("settings") or {})}
    return d


DATA = load_data()

# ---- 落盘节流：高频心跳/日志不再每次全量写盘 ----
# save() 是"节流写"：距上次落盘不足 SAVE_MIN_INTERVAL 秒时只标脏，
# 由后台 flusher 周期检查补写。save(force=True) 立即写（用于会话/凭据等关键变更）。
SAVE_MIN_INTERVAL = 3.0
_save_state = {"last": 0.0, "dirty": False}


def _atomic_write():
    tmp = DATA_FILE + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(DATA, f, ensure_ascii=False, indent=2)
        f.flush()
        os.fsync(f.fileno())
    os.replace(tmp, DATA_FILE)   # 原子替换：任意时刻崩溃都不会留下半截文件


def save(force=False):
    st = _save_state
    if not force and time.time() - st["last"] < SAVE_MIN_INTERVAL:
        st["dirty"] = True
        return
    try:
        with LOCK:
            st["dirty"] = False
            st["last"] = time.time()
            _atomic_write()
    except Exception as e:
        st["dirty"] = True
        print("  [错误] 数据落盘失败: %s" % e)


def _flush_loop():
    while True:
        time.sleep(1.5)
        try:
            if _save_state["dirty"] and time.time() - _save_state["last"] >= SAVE_MIN_INTERVAL:
                save(force=True)
            # 周期清理内存表（约每 30 秒一次）
            if int(time.time()) % 30 < 2:
                _cleanup_memory()
        except Exception:
            pass


def _cleanup_memory():
    now = time.time()
    for k in [k for k, v in FRAMES.items() if now - v.get("ts", 0) > 120]:
        FRAMES.pop(k, None)
    for k in [k for k, t in VIEW_PULLS.items() if now - t > 60]:
        VIEW_PULLS.pop(k, None)
    for ip in [ip for ip, r in _login_fails.items() if now - r[1] > LOGIN_LOCK_SECONDS]:
        _login_fails.pop(ip, None)
    with LOCK:
        expired = [t for t, s in DATA["sessions"].items()
                   if now - _ts_of(s.get("createdAt")) > SESSION_TTL]
        for t in expired:
            DATA["sessions"].pop(t, None)
        if expired:
            _save_state["dirty"] = True


def _ts_of(s: str) -> float:
    try:
        return datetime.strptime(s, "%Y-%m-%d %H:%M:%S").timestamp()
    except Exception:
        return 0.0


def log(level, action, detail="", team="", device=""):
    with LOCK:
        DATA["logs"].insert(0, {
            "time": now(), "level": level, "action": action,
            "detail": detail, "team": team, "device": device,
        })
        max_logs = int(DATA["settings"].get("maxLogs", 2000))
        if len(DATA["logs"]) > max_logs:
            del DATA["logs"][max_logs:]
        save()   # 节流写：由 flusher 补盘


def new_code():
    alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"
    return "".join(secrets.choice(alphabet) for _ in range(6))


def new_digits(n=6):
    return "".join(str(secrets.randbelow(10)) for _ in range(n))


def new_id():
    return secrets.token_hex(16)


def default_policy():
    return {
        "enabled": True,
        "disabledFeatures": [],   # 导航/功能 tag 列表
        "blockedApps": [],        # 进程名列表 (不含 .exe)
        "allowScan": True,
        "allowCommands": True,
        "allowView": True,        # 允许云端观看屏幕（截屏流上传）
        "allowControl": True,     # 允许云端远程控制鼠标/键盘
        "silentMode": False,
        "antiKill": False,        # 防杀：客户端被结束进程时直接重启（不进恢复环境）
        "quietStart": "",         # 停用时段开始 "HH:MM"（空=不启用）——该时段暂停策略执行
        "quietEnd": "",           # 停用时段结束 "HH:MM"
        "clientConfig": {},       # 远程配置（批量下发客户端设置）
        "note": "",
        "updatedAt": "",
    }


# 远程桌面帧与观看会话：纯内存，不落盘（帧大且时效短）
FRAMES = {}       # (teamCode, deviceId) -> {"img": b64str, "ts": epoch, "w","h","sw","sh"}
VIEW_PULLS = {}   # (teamCode, deviceId) -> epoch of last admin pull
VIEW_TTL = 8      # 管理端超过该秒数没有拉帧，视为停止观看
MAX_FRAME_BYTES = 3 * 1024 * 1024


def view_active(code: str, device_id: str) -> bool:
    return time.time() - VIEW_PULLS.get((code, device_id), 0) < VIEW_TTL


# 设备在线判定：最后一次心跳距今不超过该秒数即视为在线
# （默认心跳 2s，留出网络抖动余量；clientConfig.fleetIntervalSec 最大 60s，
#  因此窗口取心跳间隔 + 10s 的动态值更准确——见 member_online）
ONLINE_BASE_WINDOW = 12


def _team_interval(code: str) -> int:
    try:
        sec = int((DATA["policies"].get(code, {}).get("clientConfig") or {}).get("fleetIntervalSec", 2))
        return sec if 1 <= sec <= 60 else 2
    except Exception:
        return 2


def member_online(code: str, m: dict) -> bool:
    window = max(ONLINE_BASE_WINDOW, _team_interval(code) * 5)
    return time.time() - m.get("lastSeenTs", 0) < window


# ---------------------------------------------------------------------------
# 账号与会话
# ---------------------------------------------------------------------------
DEFAULT_ADMIN_USER = "admin"
DEFAULT_ADMIN_PWD = "admin123"
SESSION_TTL = 7 * 24 * 3600   # 会话 7 天
LOGIN_MAX_FAIL = 5            # 同 IP 连续失败 5 次锁定
LOGIN_LOCK_SECONDS = 300      # 锁定 5 分钟
_login_fails = {}             # {ip: [fail_count, first_fail_ts]}


def hash_pwd(salt: str, pwd: str) -> str:
    return hashlib.sha256((salt + ":" + pwd).encode("utf-8")).hexdigest()


def ensure_default_admin():
    """首次启动（无任何账号）时创建默认管理员，并在控制台提示修改密码。"""
    if DATA["accounts"]:
        return
    salt = secrets.token_hex(8)
    DATA["accounts"][DEFAULT_ADMIN_USER] = {
        "salt": salt, "hash": hash_pwd(salt, DEFAULT_ADMIN_PWD),
        "createdAt": now(), "role": "admin",
    }
    save()
    print("  [账号] 已创建默认管理员: %s / %s （请尽快在网页端修改密码）" % (DEFAULT_ADMIN_USER, DEFAULT_ADMIN_PWD))


def new_session(username: str, ip: str) -> str:
    token = secrets.token_hex(24)
    with LOCK:
        # 清理过期会话
        cutoff = time.time() - SESSION_TTL
        for t in list(DATA["sessions"]):
            if _ts_of(DATA["sessions"][t].get("createdAt", "")) < cutoff:
                del DATA["sessions"][t]
        DATA["sessions"][token] = {"user": username, "createdAt": now(), "ip": ip}
        save(force=True)
    return token


def drop_session(token: str):
    with LOCK:
        if token in DATA["sessions"]:
            del DATA["sessions"][token]
            save()


def session_user(token: str):
    if not token:
        return None
    with LOCK:
        s = DATA["sessions"].get(token)
        if not s:
            return None
        return s["user"]


def auth_token_from(handler, query) -> str:
    h = handler.headers
    token = h.get("X-Auth-Token") or ""
    if not token:
        auth = h.get("Authorization") or ""
        if auth.lower().startswith("bearer "):
            token = auth[7:].strip()
    if not token:
        token = (query.get("auth", [""])[0] or "").strip()
    return token


# 客户端专用接口（成员 token 鉴权，无需账号登录）
CLIENT_API_PREFIXES = ("join", "verify", "heartbeat", "leave", "leave-request", "leave-verify", "frame")
CLIENT_API_FREE = {
    ("GET", "/api/health"),
    ("POST", "/api/commands/result"),
}


def is_admin_api(method: str, path: str, action: str) -> bool:
    """True -> 此请求需要管理员会话。"""
    if (method, path) in CLIENT_API_FREE:
        return False
    if path.startswith("/api/auth/"):
        return False
    if path.startswith("/api/teams/"):
        # 客户端握手 / 心跳 / 策略读取 / 命令拉取 用成员 token
        if method == "POST" and action in CLIENT_API_PREFIXES:
            return False
        if method == "GET" and action in ("", "policy"):
            # 详情含验证码，属管理信息；策略读取是客户端必须 -> 免鉴权
            return action == ""
        return True
    if path in ("/api/teams", "/api/activity", "/api/clearlogs", "/api/settings"):
        return True
    if path == "/api/commands" and method == "GET":
        return False   # 客户端用成员 token 拉取
    return False


# ---------------------------------------------------------------------------
# HTTP 处理
# ---------------------------------------------------------------------------
class Handler(BaseHTTPRequestHandler):
    server_version = "SevenEndpointFleet/1.0"

    def log_message(self, fmt, *args):
        # 精简控制台输出
        sys.stderr.write("  %s - %s\n" % (self.address_string(), fmt % args))

    # ---- helpers ----
    def _send(self, status, body: bytes, content_type="application/json; charset=utf-8", extra=None):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Methods", "GET,POST,PUT,DELETE,OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "Content-Type,Authorization,X-Auth-Token")
        if extra:
            for k, v in extra.items():
                self.send_header(k, v)
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(body)

    def ok(self, obj, status=200):
        self._send(status, json.dumps(obj, ensure_ascii=False).encode("utf-8"))

    def err(self, msg, status=400):
        self.ok({"ok": False, "error": msg}, status)

    MAX_BODY_BYTES = 8 * 1024 * 1024   # 请求体上限 8MB（远控帧单帧上限 3MB）

    def read_body(self):
        # HttpClient/JsonContent may send chunked transfer encoding (no
        # Content-Length). BaseHTTPRequestHandler does not decode it for us,
        # so handle it explicitly — otherwise the body silently reads as {}.
        # 返回 None 表示体积超限，调用方回 413。
        te = (self.headers.get("Transfer-Encoding") or "").lower()
        if "chunked" in te:
            buf = bytearray()
            while True:
                line = self.rfile.readline().strip()
                if not line:   # EOF / 客户端断开，避免死循环
                    break
                try:
                    size = int(line.split(b";")[0], 16)
                except ValueError:
                    break
                if size == 0:
                    self.rfile.readline()  # trailing CRLF / trailers
                    break
                buf.extend(self.rfile.read(size))
                self.rfile.read(2)  # CRLF after chunk
                if len(buf) > self.MAX_BODY_BYTES:
                    return None
            raw = bytes(buf)
        else:
            try:
                length = int(self.headers.get("Content-Length", "0"))
            except ValueError:
                length = 0
            if length <= 0:
                return {}
            if length > self.MAX_BODY_BYTES:
                return None
            raw = self.rfile.read(length)
        if not raw:
            return {}
        try:
            return json.loads(raw.decode("utf-8"))
        except Exception:
            return {}

    def do_OPTIONS(self):
        self._send(204, b"")

    def do_GET(self):
        self._dispatch("GET")

    def do_POST(self):
        self._dispatch("POST")

    def do_PUT(self):
        self._dispatch("PUT")

    def do_DELETE(self):
        self._dispatch("DELETE")

    def do_HEAD(self):
        self._dispatch("GET")

    # ---- dispatch ----
    def _dispatch(self, method):
        parsed = urlparse(self.path)
        path = parsed.path
        query = parse_qs(parsed.query)
        body = self.read_body() if method in ("POST", "PUT", "DELETE") else {}
        if body is None:
            return self.err("请求体过大", 413)

        try:
            # 静态网页
            if method == "GET" and (path in ("/", "/index.html")):
                return self.serve_file(os.path.join(WEB_DIR, "index.html"), "text/html; charset=utf-8")
            if method == "GET" and path.startswith("/web/"):
                rel = path[len("/web/"):]
                safe = os.path.normpath(rel).replace("..", "").replace("\\", "/").lstrip("/")
                return self.serve_file(os.path.join(WEB_DIR, safe), guess_type(safe))

            # API
            if path == "/api/health":
                return self.ok({"ok": True, "mode": "cloud", "server": DATA["settings"].get("serverName"),
                                "teams": len(DATA["teams"]), "time": now(), "version": "1.0.0"})

            # ---- 账号系统 ----
            if path == "/api/auth/login" and method == "POST":
                username = str(body.get("username", "")).strip()
                password = str(body.get("password", ""))
                ip = self.client_address[0]
                # 登录限速：同 IP 连续失败达到上限后锁定一段时间
                with LOCK:
                    rec = _login_fails.get(ip)
                    if rec and rec[0] >= LOGIN_MAX_FAIL and time.time() - rec[1] < LOGIN_LOCK_SECONDS:
                        wait = int(LOGIN_LOCK_SECONDS - (time.time() - rec[1]))
                        return self.ok({"ok": False, "error": "失败次数过多，请 %d 秒后再试" % wait}, 429)
                with LOCK:
                    acc = DATA["accounts"].get(username)
                if not acc or hash_pwd(acc.get("salt", ""), password) != acc.get("hash", ""):
                    log("warn", "登录失败", username, device=ip)
                    with LOCK:
                        rec = _login_fails.get(ip)
                        if rec and time.time() - rec[1] < LOGIN_LOCK_SECONDS:
                            rec[0] += 1
                        else:
                            _login_fails[ip] = [1, time.time()]
                    return self.ok({"ok": False, "error": "用户名或密码错误"}, 401)
                with LOCK:
                    _login_fails.pop(ip, None)
                token = new_session(username, ip)
                log("info", "管理员登录", username, device=ip)
                return self.ok({"ok": True, "token": token, "username": username,
                                "role": acc.get("role", "admin")})

            if path == "/api/auth/me" and method == "GET":
                user = session_user(auth_token_from(self, query))
                if not user:
                    return self.ok({"ok": False, "error": "auth_required"}, 401)
                with LOCK:
                    acc = DATA["accounts"].get(user, {})
                return self.ok({"ok": True, "username": user, "role": acc.get("role", "admin")})

            if path == "/api/auth/logout" and method == "POST":
                drop_session(auth_token_from(self, query))
                return self.ok({"ok": True})

            if path == "/api/auth/changepwd" and method == "POST":
                cur = auth_token_from(self, query)
                user = session_user(cur)
                if not user:
                    return self.ok({"ok": False, "error": "auth_required"}, 401)
                old = str(body.get("oldPassword", ""))
                new = str(body.get("newPassword", ""))
                if len(new) < 6:
                    return self.err("新密码至少 6 位")
                with LOCK:
                    acc = DATA["accounts"].get(user)
                    if not acc or hash_pwd(acc.get("salt", ""), old) != acc.get("hash", ""):
                        return self.err("原密码不正确")
                    acc["salt"] = secrets.token_hex(8)
                    acc["hash"] = hash_pwd(acc["salt"], new)
                    # 改密后踢掉该账号的其它会话（保留当前会话）
                    for t in list(DATA["sessions"]):
                        if DATA["sessions"][t].get("user") == user and t != cur:
                            del DATA["sessions"][t]
                    save()
                log("info", "修改密码", user)
                return self.ok({"ok": True})

            # ---- 管理接口鉴权 ----
            guard_action = ""
            if path.startswith("/api/teams/"):
                rest = path[len("/api/teams/"):]
                slash = rest.find("/")
                guard_action = "" if slash < 0 else rest[slash + 1:]
            if is_admin_api(method, path, guard_action):
                if not session_user(auth_token_from(self, query)):
                    return self.ok({"ok": False, "error": "auth_required"}, 401)

            if path == "/api/teams" and method == "GET":
                with LOCK:
                    return self.ok([{
                        "code": t["code"], "name": t["name"], "createdAt": t["createdAt"],
                        "members": len(t["members"]),
                        "pending": len([r for r in t["requests"] if r["status"] == "pending" and r.get("type", "join") != "leave"]),
                        "pendingLeave": len([r for r in t["requests"] if r["status"] == "pending" and r.get("type") == "leave"]),
                        "online": len([m for m in t["members"] if member_online(t["code"], m)]),
                    } for t in DATA["teams"]])

            if path == "/api/teams" and method == "POST":
                name = str(body.get("name", "")).strip()
                if not name:
                    return self.err("团队名称不能为空")
                with LOCK:
                    code = new_code()
                    while any(t["code"] == code for t in DATA["teams"]):
                        code = new_code()
                    team = {"code": code, "name": name, "createdAt": now(), "requests": [], "members": []}
                    DATA["teams"].append(team)
                    DATA["policies"][code] = default_policy()
                    save()
                log("info", "创建团队", "%s (%s)" % (name, code), team=code)
                return self.ok({"ok": True, "code": code, "name": name})

            if path == "/api/settings" and method == "GET":
                return self.ok({"ok": True, **DATA["settings"]})
            if path == "/api/settings" and method == "PUT":
                with LOCK:
                    for k in ("serverName", "maxLogs"):
                        if k in body:
                            v = body[k]
                            if k == "maxLogs":
                                try:
                                    v = max(100, min(int(v), 20000))
                                except (TypeError, ValueError):
                                    continue
                            DATA["settings"][k] = v
                    save()
                return self.ok({"ok": True})

            if path == "/api/activity" and method == "GET":
                try:
                    limit = max(1, min(int(query.get("limit", ["200"])[0]), 2000))
                    offset = max(0, int(query.get("offset", ["0"])[0]))
                except ValueError:
                    limit, offset = 200, 0
                return self.ok({"ok": True, "logs": DATA["logs"][offset:offset + limit]})

            if path == "/api/clearlogs" and method == "POST":
                with LOCK:
                    DATA["logs"] = []
                    save()
                return self.ok({"ok": True})

            # ---- /api/teams/{code}/... ----
            if path.startswith("/api/teams/"):
                rest = path[len("/api/teams/"):]
                slash = rest.find("/")
                code = (rest if slash < 0 else rest[:slash]).upper()
                action = "" if slash < 0 else rest[slash + 1:]
                return self.team_route(method, code, action, body, query)

            # ---- 客户端拉取命令 ----
            if path == "/api/commands" and method == "GET":
                code = (query.get("code", [""])[0] or "").upper()
                token = query.get("token", [""])[0] or ""
                with LOCK:
                    team = next((t for t in DATA["teams"] if t["code"] == code), None)
                    member = next((m for m in team["members"] if m.get("token") == token and token), None) if team else None
                    if not member:
                        return self.ok({"ok": False, "commands": []})
                    dev = member["deviceId"]
                    # 注意：一条"全部设备"命令要送达团队里每一台设备。
                    # 状态 delivered 表示开始投递，所有目标设备拉取完毕才由回执置 done。
                    pending = [c for c in DATA["commands"]
                               if c["teamCode"] == code and c.get("status") in ("pending", "delivered")
                               and (c.get("deviceId", "") in ("", "all", dev))
                               and dev not in c.get("deliveredTo", [])]
                    for c in pending:
                        c.setdefault("deliveredTo", []).append(dev)
                        c["status"] = "delivered"
                    result = [{k: c.get(k) for k in
                               ("id", "type", "text", "payload", "createdAt", "from")} for c in pending]
                    # ephemeral（鼠标/键盘事件）不触发落盘，避免高频写 fleet_data.json
                    if pending and any(not c.get("ephemeral") for c in pending):
                        save()
                    return self.ok({"ok": True, "commands": result})

            # ---- 客户端上报命令结果 ----
            if path == "/api/commands/result" and method == "POST":
                code = str(body.get("code", "")).upper()
                token = str(body.get("token", ""))
                cid = str(body.get("id", ""))
                result = str(body.get("result", ""))[:500]
                status = str(body.get("status", "done"))
                with LOCK:
                    team = next((t for t in DATA["teams"] if t["code"] == code), None)
                    member = next((m for m in team["members"] if m.get("token") == token and token), None) if team else None
                    cmd = next((c for c in DATA["commands"] if c["id"] == cid), None)
                    if not team or not member or not cmd:
                        return self.ok({"ok": False})
                    cmd["result"] = result
                    if status == "done":
                        # 只有全部"活跃"目标设备都已投递，命令才算完成；
                        # 长时间失联的设备不阻塞完成判定，等其上线拉取后再判。
                        cutoff = time.time() - 600
                        if cmd.get("deviceId", "") in ("", "all"):
                            targets = [m["deviceId"] for m in team["members"]
                                       if m.get("lastSeenTs", 0) >= cutoff]
                        else:
                            targets = [cmd["deviceId"]]
                        cmd["status"] = "done" if all(d in cmd.get("deliveredTo", []) for d in targets) else "delivered"
                    else:
                        cmd["status"] = status
                    cmd["doneAt"] = hm()
                    save()
                log("info", "命令回执", "%s -> %s" % (cmd.get("text", ""), result[:40]),
                    team=code, device=member.get("deviceName", ""))
                return self.ok({"ok": True})

            return self.err("未知接口: " + path, 404)
        except Exception as e:
            return self.err("服务端错误: %s" % e, 500)

    # ---- 团队路由 ----
    def team_route(self, method, code, action, body, query):
        with LOCK:
            team = next((t for t in DATA["teams"] if t["code"] == code), None)
            if not team:
                return self.err("团队不存在或集控码无效", 404)

            # 详情
            if method == "GET" and action == "":
                policy = DATA["policies"].get(code, default_policy())
                cmds = [c for c in DATA["commands"] if c["teamCode"] == code
                        and not c.get("ephemeral")][:200]
                return self.ok({
                    "ok": True, "code": team["code"], "name": team["name"], "createdAt": team["createdAt"],
                    "requests": [{"id": r["id"], "deviceId": r["deviceId"], "deviceName": r["deviceName"],
                                  "verificationCode": r["verificationCode"], "createdAt": r["createdAt"],
                                  "status": r["status"]} for r in team["requests"]],
                    "members": [{"deviceId": m["deviceId"], "deviceName": m["deviceName"],
                                 "joinedAt": m["joinedAt"], "lastSeen": m["lastSeen"],
                                 "status": m.get("statusText", "在线"), "ip": m.get("ip", ""),
                                 "online": member_online(code, m),
                                 "viewing": view_active(code, m["deviceId"])}
                                for m in team["members"]],
                    "commands": cmds,
                    "policy": policy,
                })

            # 删除团队
            if method == "DELETE" and action == "":
                DATA["teams"].remove(team)
                DATA["policies"].pop(code, None)
                DATA["commands"] = [c for c in DATA["commands"] if c["teamCode"] != code]
                # 同步清理远控帧/观看会话，避免内存滞留
                for k in [k for k in FRAMES if k[0] == code]:
                    FRAMES.pop(k, None)
                for k in [k for k in VIEW_PULLS if k[0] == code]:
                    VIEW_PULLS.pop(k, None)
                save(force=True)
                log("warn", "删除团队", "%s (%s)" % (team["name"], code), team=code)
                return self.ok({"ok": True})

            # 申请加入
            if method == "POST" and action == "join":
                device_id = str(body.get("deviceId", "")).strip()[:64]
                device_name = str(body.get("deviceName", "")).strip()[:64]
                if not device_id or not device_name:
                    return self.err("设备信息不完整")
                if any(m["deviceId"] == device_id for m in team["members"]):
                    return self.ok({"ok": True, "alreadyJoined": True})
                pending_join = [r for r in team["requests"] if r["status"] == "pending" and r.get("type", "join") != "leave"]
                if len(pending_join) >= 10:
                    return self.err("待审批的加入申请过多，请通知管理员处理后重试")
                team["requests"] = [r for r in team["requests"]
                                    if not (r["deviceId"] == device_id and r["status"] == "pending")]
                req = {"id": new_id(), "type": "join", "deviceId": device_id, "deviceName": device_name,
                       "verificationCode": new_digits(6), "createdAt": hm(), "status": "pending",
                       "ip": self.client_address[0]}
                team["requests"].append(req)
                save(force=True)
                log("info", "加入申请", "%s" % device_name, team=code, device=device_name)
                return self.ok({"ok": True, "requestId": req["id"], "team": team["name"]})

            # 验证加入
            if method == "POST" and action == "verify":
                rid = str(body.get("requestId", ""))
                vin = str(body.get("code", "")).strip()
                req = next((r for r in team["requests"] if r["id"] == rid), None)
                if not req:
                    return self.err("加入请求不存在，请重新发送")
                if req["status"] != "pending":
                    return self.err("该请求已处理")
                if req["verificationCode"] != vin:
                    # 验证码爆破防护：连错 5 次申请直接作废，须重新申请
                    req["attempts"] = int(req.get("attempts", 0)) + 1
                    if req["attempts"] >= 5:
                        req["status"] = "rejected"
                        save(force=True)
                        return self.err("验证码错误次数过多，申请已失效，请重新申请")
                    save()
                    return self.err("验证码不正确（第 %d/5 次）" % req["attempts"])
                token = new_id()
                req["status"] = "approved"
                team["members"].append({
                    "deviceId": req["deviceId"], "deviceName": req["deviceName"],
                    "token": token, "joinedAt": now(), "lastSeen": hm(),
                    "statusText": "在线", "ip": req.get("ip", ""),
                })
                save(force=True)
                log("info", "成员加入", req["deviceName"], team=code, device=req["deviceName"])
                return self.ok({"ok": True, "token": token, "deviceId": req["deviceId"], "team": team["name"]})

            # 拒绝 / 移除 / 离开
            if method == "POST" and action == "reject":
                rid = str(body.get("requestId", ""))
                req = next((r for r in team["requests"] if r["id"] == rid), None)
                if req:
                    req["status"] = "rejected"
                    save()
                    log("warn", "拒绝加入", req["deviceName"], team=code)
                return self.ok({"ok": True})
            if method == "POST" and action == "remove":
                did = str(body.get("deviceId", ""))
                m = next((m for m in team["members"] if m["deviceId"] == did), None)
                team["members"] = [m for m in team["members"] if m["deviceId"] != did]
                save()
                if m:
                    log("warn", "移除成员", m["deviceName"], team=code, device=m["deviceName"])
                return self.ok({"ok": True})
            if method == "POST" and action == "leave":
                # Leaving is a verified handshake, not a one-way POST: a stolen
                # token (or a restless user) must not be able to slip out of
                # management silently. The old direct-leave is dead on purpose.
                return self.ok({"ok": False,
                                "error": "退出组织需先发送退出申请，并向管理员获取验证码"})
            if method == "POST" and action == "leave-request":
                token = str(body.get("token", ""))
                m = next((m for m in team["members"] if m.get("token") == token and token), None)
                if not m:
                    return self.ok({"ok": False, "error": "成员凭证已失效"})
                team["requests"] = [r for r in team["requests"]
                                    if not (r.get("deviceId") == m["deviceId"]
                                            and r.get("type") == "leave"
                                            and r["status"] == "pending")]
                req = {"id": new_id(), "type": "leave", "deviceId": m["deviceId"],
                       "deviceName": m["deviceName"], "verificationCode": new_digits(6),
                       "createdAt": hm(), "status": "pending",
                       "ip": self.client_address[0]}
                team["requests"].append(req)
                save()
                log("warn", "退出申请", m["deviceName"], team=code, device=m["deviceName"])
                return self.ok({"ok": True, "requestId": req["id"]})

            if method == "POST" and action == "leave-verify":
                token = str(body.get("token", ""))
                m = next((m for m in team["members"] if m.get("token") == token and token), None)
                if not m:
                    return self.ok({"ok": False, "error": "成员凭证已失效"})
                rid = str(body.get("requestId", ""))
                vin = str(body.get("code", "")).strip()
                req = next((r for r in team["requests"]
                            if r["id"] == rid and r.get("type") == "leave"), None)
                if not req:
                    return self.err("退出申请不存在，请重新发送")
                if req["status"] != "pending":
                    return self.err("该申请已处理")
                if req["verificationCode"] != vin:
                    req["attempts"] = int(req.get("attempts", 0)) + 1
                    if req["attempts"] >= 5:
                        req["status"] = "rejected"
                        save(force=True)
                        return self.err("验证码错误次数过多，申请已失效，请重新申请")
                    save()
                    return self.err("验证码不正确（第 %d/5 次）" % req["attempts"])
                req["status"] = "approved"
                team["members"] = [x for x in team["members"] if x is not m]
                save(force=True)
                log("warn", "成员退出", m["deviceName"], team=code, device=m["deviceName"])
                return self.ok({"ok": True})

            # 心跳
            if method == "POST" and action == "heartbeat":
                token = str(body.get("token", ""))
                status = str(body.get("status", "")) or "在线"
                m = next((m for m in team["members"] if m.get("token") == token and token), None)
                if not m:
                    return self.ok({"ok": False, "error": "成员凭证已失效"})
                m["lastSeen"] = hm()
                m["lastSeenTs"] = time.time()
                m["statusText"] = status
                # 上报被禁用的功能/软件状态（若有）
                if "disabledApplied" in body:
                    m["disabledApplied"] = body["disabledApplied"]
                save()
                # view=True 表示管理端正在观看此设备的屏幕（客户端应上传截屏流）
                return self.ok({"ok": True, "view": view_active(code, m["deviceId"])})

            # ---- 远程桌面 ----
            # 客户端上传截屏帧（成员 token）
            if method == "POST" and action == "frame":
                token = str(body.get("token", ""))
                m = next((m for m in team["members"] if m.get("token") == token and token), None)
                if not m:
                    return self.ok({"ok": False, "error": "成员凭证已失效"})
                pol = DATA["policies"].get(code, default_policy())
                if not pol.get("allowView", True):
                    return self.ok({"ok": False, "error": "策略禁止观看"})
                img = str(body.get("img", ""))
                if len(img) > MAX_FRAME_BYTES:
                    return self.err("帧过大")
                with LOCK:
                    FRAMES[(code, m["deviceId"])] = {
                        "img": img, "ts": time.time(),
                        "w": int(body.get("w", 0) or 0), "h": int(body.get("h", 0) or 0),
                        "sw": int(body.get("sw", 0) or 0), "sh": int(body.get("sh", 0) or 0),
                    }
                return self.ok({"ok": True, "view": view_active(code, m["deviceId"])})

            # 管理端拉取最新帧（action 形如 "frame/{deviceId}"）
            if method == "GET" and action.startswith("frame/"):
                did = action[len("frame/"):]
                key = (code, did)
                try:
                    after = float(query.get("after", ["0"])[0])
                except Exception:
                    after = 0.0
                # 先记录观看时间：即使还没第一帧，客户端心跳也要能拿到 view=true
                with LOCK:
                    VIEW_PULLS[key] = time.time()
                    f = FRAMES.get(key)
                    if not f:
                        return self.err("暂无画面（等待设备上传）", 404)
                    # 帧没更新就返回 204，不传字节（高频拉取也几乎零带宽）
                    if after and float(f.get("ts", 0)) <= after:
                        return self._send(204, b"", "image/jpeg")
                    raw = base64.b64decode(f["img"]) if f["img"] else b""
                return self._send(200, raw, "image/jpeg", extra={
                    "X-Frame-W": str(f.get("w", 0)), "X-Frame-H": str(f.get("h", 0)),
                    "X-Screen-W": str(f.get("sw", 0)), "X-Screen-H": str(f.get("sh", 0)),
                    "X-Frame-Ts": str(int(f.get("ts", 0))),
                })

            # ---- 策略 ----
            if method == "GET" and action == "policy":
                # 需要成员 token：仅知道集控码不应能读到任何策略/远程配置
                token = (query.get("token", [""])[0] or "").strip()
                if not token or not next((m for m in team["members"] if m.get("token") == token), None):
                    return self.ok({"ok": False, "error": "成员凭证已失效"}, 401)
                return self.ok({"ok": True, "policy": DATA["policies"].get(code, default_policy())})
            if method == "PUT" and action == "policy" or (method == "POST" and action == "policy"):
                pol = default_policy()
                pol.update(DATA["policies"].get(code, {}))
                for k in ("enabled", "disabledFeatures", "blockedApps", "allowScan",
                          "allowCommands", "allowView", "allowControl", "silentMode",
                          "antiKill", "quietStart", "quietEnd", "clientConfig", "note"):
                    if k in body:
                        pol[k] = body[k]
                pol["updatedAt"] = now()
                DATA["policies"][code] = pol
                save()
                log("info", "更新策略",
                    "禁用功能=%d 禁用软件=%d" % (len(pol.get("disabledFeatures", [])), len(pol.get("blockedApps", []))),
                    team=code)
                return self.ok({"ok": True, "policy": pol})

            # ---- 下发命令 ----
            if method == "POST" and action == "commands":
                ctype = str(body.get("type", "message"))
                text = str(body.get("text", "")).strip()
                target = str(body.get("deviceId", "") or "all")
                payload = body.get("payload", {}) or {}
                if not text and ctype in ("message", "exec", "openurl"):
                    return self.err("命令内容不能为空")
                # 远程桌面鼠标/键盘事件高频且无展示价值：标记 ephemeral，
                # 不进历史列表、不写日志，只保留最近 80 条并 10 分钟过期。
                ephemeral = ctype in ("mouse", "key")
                cmd = {
                    "id": new_id(), "teamCode": code, "type": ctype, "text": text,
                    "deviceId": target, "payload": payload, "createdAt": hm(),
                    "from": "web-console", "status": "pending", "deliveredTo": [],
                    "result": "", "doneAt": "", "ephemeral": ephemeral,
                }
                DATA["commands"].insert(0, cmd)
                if ephemeral:
                    # 高频事件：只留最近 80 条 ephemeral，正常命令全部保留
                    seen, kept = 0, []
                    for c in DATA["commands"]:
                        if not c.get("ephemeral"):
                            kept.append(c)
                        elif seen < 80:
                            seen += 1
                            kept.append(c)
                    DATA["commands"] = kept
                else:
                    if len(DATA["commands"]) > 2000:
                        del DATA["commands"][2000:]
                if not ephemeral:
                    save()
                    log("info", "下发命令", "%s [%s] -> %s" % (text or ctype, ctype, target), team=code)
                return self.ok({"ok": True, "id": cmd["id"]})

            # 删除命令记录
            if method == "DELETE" and action.startswith("commands/"):
                cid = action[len("commands/"):]
                DATA["commands"] = [c for c in DATA["commands"] if not (c["teamCode"] == code and c["id"] == cid)]
                save()
                return self.ok({"ok": True})

            return self.err("未知操作", 404)

    def serve_file(self, path, ctype):
        # 静态文件必须落在 web/ 目录内（防目录穿越）
        root = os.path.abspath(WEB_DIR)
        full = os.path.abspath(path)
        if full != root and not full.startswith(root + os.sep):
            return self.err("文件不存在", 404)
        if not os.path.isfile(full):
            return self.err("文件不存在: " + os.path.basename(path), 404)
        try:
            data = open(full, "rb").read()
            self._send(200, data, ctype)
        except Exception as e:
            self.err(str(e), 500)


def guess_type(name):
    ext = os.path.splitext(name)[1].lower()
    return {
        ".html": "text/html; charset=utf-8", ".css": "text/css; charset=utf-8",
        ".js": "application/javascript; charset=utf-8", ".json": "application/json; charset=utf-8",
        ".svg": "image/svg+xml", ".png": "image/png", ".ico": "image/x-icon",
    }.get(ext, "application/octet-stream")


def main():
    ap = argparse.ArgumentParser(description="SevenEndpoint 集控云端服务端")
    ap.add_argument("--host", default="0.0.0.0", help="监听地址 (默认 0.0.0.0)")
    ap.add_argument("--port", type=int, default=29531, help="端口 (默认 29531)")
    ap.add_argument("--reset-admin", nargs=2, metavar=("USER", "NEWPWD"),
                    help="重置管理员密码后退出（忘记密码时自救用），例: --reset-admin admin newpass123")
    args = ap.parse_args()

    if args.reset_admin:
        user, pwd = args.reset_admin[0].strip(), args.reset_admin[1]
        if len(pwd) < 6:
            print("错误: 新密码至少 6 位")
            return
        with LOCK:
            if user not in DATA["accounts"]:
                print("错误: 账号 %s 不存在（现有: %s）" % (user, ", ".join(DATA["accounts"]) or "无"))
                return
            DATA["accounts"][user]["salt"] = secrets.token_hex(8)
            DATA["accounts"][user]["hash"] = hash_pwd(DATA["accounts"][user]["salt"], pwd)
            DATA["sessions"] = {}   # 全部会话失效
            save()
        print("已重置 %s 的密码，所有会话已失效，请重新登录。" % user)
        return

    srv = ThreadingHTTPServer((args.host, args.port), Handler)
    srv.daemon_threads = True
    ensure_default_admin()
    # 后台落盘线程：把节流期间标脏的数据周期性写盘 + 清理内存表
    flusher = threading.Thread(target=_flush_loop, daemon=True)
    flusher.start()
    import atexit
    atexit.register(lambda: _save_state["dirty"] and save(force=True))
    print("=" * 56)
    print("  SevenEndpoint 集控云端服务端 v1.1")
    print("=" * 56)
    print("  管理端:   http://127.0.0.1:%d/  (账号登录)" % args.port)
    print("  默认账号: admin / admin123 (首次登录后请修改)")
    print("  健康检查: http://127.0.0.1:%d/api/health" % args.port)
    print("  数据文件: %s" % DATA_FILE)
    print("  按 Ctrl+C 停止")
    print("=" * 56)
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        print("\n服务端已停止")
        srv.shutdown()


if __name__ == "__main__":
    main()
