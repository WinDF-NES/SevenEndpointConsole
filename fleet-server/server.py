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
import gzip
import hashlib
import hmac
import ipaddress
import json
import math
import os
import re
import secrets
import select
import shutil
import signal
import socket
import string
import struct
import sys
import threading
import time
import traceback
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlparse, parse_qs, unquote, quote
import urllib.request
import urllib.error

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
WEB_DIR = os.path.join(BASE_DIR, "web")
SITE_DIR = os.path.join(BASE_DIR, "site")
DATA_FILE = os.environ.get("SEVEN_DATA_FILE", os.path.join(BASE_DIR, "fleet_data.json"))
LOCK = threading.RLock()

# ---------------------------------------------------------------------------
# 新启年 SSO 统一身份认证
#   Cookie: auth_token（Domain=.newera2625.top / HttpOnly），HS256 JWT
#   本站不再保存任何账号、密码与会话：登录、注册、改密、退出全部由
#   sso.newera2625.top 完成，Cookie 跨子域共享，退出联动全站生效。
# ---------------------------------------------------------------------------
SSO_BASE = os.environ.get("SEVEN_SSO_BASE", "https://sso.newera2625.top")
# 签名密钥只从环境变量读取，源码里不再内置默认值。服务端随 Release zip
# 公开分发，任何写死在这里的密钥都等于公开——拿到它的人可以自行签发
# is_admin 令牌。未配置时 sso_identity() 一律拒绝（宁可登不上，不可放行）。
SSO_JWT_SECRET = os.environ.get("SEVEN_SSO_SECRET", "").strip()
SSO_LOGIN_URL = SSO_BASE + "/login"
SSO_LOGOUT_URL = SSO_BASE + "/api/logout"
SSO_PROFILE_URL = SSO_BASE + "/profile"


def _urlsafe_b64decode(s):
    s = s + "=" * (-len(s) % 4)
    return base64.urlsafe_b64decode(s.encode("ascii"))


def sso_token_from(handler):
    raw = handler.headers.get("Cookie") or ""
    for part in raw.split(";"):
        k, _, v = part.strip().partition("=")
        if k == "auth_token":
            return v.strip()
    return ""


def sso_identity(handler):
    """验签并解析 SSO 下发的 auth_token；无效/过期一律视为未登录。"""
    if not SSO_JWT_SECRET:
        return None      # 未配置密钥：全部拒绝
    token = sso_token_from(handler)
    if not token or token.count(".") != 2:
        return None
    head, body, sig = token.split(".")
    try:
        mac = hmac.new(SSO_JWT_SECRET.encode("utf-8"),
                       (head + "." + body).encode("ascii"), hashlib.sha256).digest()
        want = base64.urlsafe_b64encode(mac).decode("ascii").rstrip("=")
        if not hmac.compare_digest(want, sig):
            return None
        payload = json.loads(_urlsafe_b64decode(body).decode("utf-8"))
    except Exception:
        return None
    if not payload.get("uid"):
        return None
    exp = payload.get("exp")
    if exp and int(exp) < int(time.time()):
        return None
    return {
        "uid": payload.get("uid"),
        "username": payload.get("username") or "",
        "nickname": payload.get("nickname") or payload.get("username") or "",
        "email": payload.get("email") or "",
        "avatar": payload.get("avatar") or "",
        "is_admin": bool(payload.get("is_admin")),
    }


def sso_admin(handler):
    """只有 SSO 管理员可以进入集控台。"""
    u = sso_identity(handler)
    return u if (u and u["is_admin"]) else None


def public_url(handler, path):
    proto = (handler.headers.get("X-Forwarded-Proto") or "https").split(",")[0].strip()
    host = (handler.headers.get("X-Forwarded-Host") or handler.headers.get("Host")
            or "sevenep.newera2625.top").split(",")[0].strip()
    return "%s://%s%s" % (proto, host, path)


def sso_login_url_for(handler, path):
    return SSO_LOGIN_URL + "?redirect=" + quote(public_url(handler, path), safe="")


# 官网语言目录（Cookie: xqn_lang，Domain=.newera2625.top，全站统一）
LANG_DIRS = {"zh", "zh-tw", "en-us", "ja", "ru", "es", "ko", "fr", "de", "it",
             "pt-br", "vi", "th", "id", "pl", "tr", "ar"}
NOINDEX = {"X-Robots-Tag": "noindex, nofollow, noarchive"}


def cookie_value(handler, name):
    raw = handler.headers.get("Cookie") or ""
    for part in raw.split(";"):
        k, _, v = part.strip().partition("=")
        if k == name:
            try:
                return unquote(v.strip())
            except Exception:
                return v.strip()
    return ""



NO_PERM_PAGE = """<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>无访问权限 · SevenEndpoint 集控平台</title>
<style>
body{margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;background:#f5f7fa;color:#1f2937;font-family:-apple-system,"Segoe UI","Microsoft YaHei",sans-serif}
.card{background:#fff;border:1px solid #e5e7eb;border-radius:14px;padding:32px;max-width:420px;width:90%;box-shadow:0 12px 40px rgba(15,23,42,.08);text-align:center}
h1{font-size:20px;margin:0 0 8px}
p{font-size:14px;color:#6b7280;line-height:1.8;margin:0 0 18px}
a{display:inline-block;margin:4px 6px;padding:10px 20px;border-radius:9px;font-size:14px;text-decoration:none}
a.primary{background:#2563eb;color:#fff}
a.plain{background:#f1f2f4;color:#374151}
</style></head><body>
<div class="card">
  <div style="font-size:40px;line-height:1">🔒</div>
  <h1>当前账号无管理员权限</h1>
  <p>你已通过新启年账号（{{USER}}）登录，但集控管理台仅限管理员使用。<br>如需权限请联系新启年工作室，或切换到管理员账号。</p>
  <a class="primary" href="{{SSO_PROFILE}}">切换账号</a>
  <a class="plain" href="/">返回官网</a>
</div></body></html>""".replace("{{SSO_PROFILE}}", SSO_PROFILE_URL)



# ---------------------------------------------------------------------------
# 持久化
# ---------------------------------------------------------------------------
DEFAULT_DATA = {
    # 个人空间：每个 SSO 账号一个，code 即「我的绑定码」
    # [{code, ownerUid, ownerName, ownerAvatar, ownerEmail, createdAt, requests:[], members:[]}]
    "spaces": [],
    # 设备分享：[{id,token,ownerUid,code,deviceId,deviceName,passwordHash,salt,
    #            createdAt,active,fails,lockUntil,bindings:[{uid,username,nickname,email,
    #            avatar,boundAt,perms:{view,control,command,policy}}]}]
    "shares": [],
    "commands": [],    # [{...}]
    "policies": {},    # code -> policy dict
    "logs": [],        # [{...}]
    "settings": {"serverName": "SevenEndpoint 集控云端", "maxLogs": 2000},
}


def now():
    return datetime.now().strftime("%Y-%m-%d %H:%M:%S")


def hm():
    return datetime.now().strftime("%H:%M:%S")


def load_data():
    if not os.path.exists(DATA_FILE):
        with open(DATA_FILE, "w", encoding="utf-8") as f:
            json.dump(DEFAULT_DATA, f, ensure_ascii=False, indent=2)
        return json.loads(json.dumps(DEFAULT_DATA))
    d = None
    try:
        # 文件已存在但内容损坏（半个 JSON、被别的进程写花）时，先把坏文件
        # 挪到一边再重置：原来直接丢弃等于一次写入事故就清空全部设备绑定，
        # 且事后无从追回。
        with open(DATA_FILE, "r", encoding="utf-8") as f:
            d = json.load(f)
    except Exception as e:
        bad = "%s.corrupt-%s" % (DATA_FILE, datetime.now().strftime("%Y%m%d-%H%M%S"))
        try:
            os.replace(DATA_FILE, bad)
            print("  [数据] 数据文件损坏（%s），已隔离到 %s 并重新初始化" % (e, bad))
        except Exception:
            print("  [数据] 数据文件损坏（%s），且无法隔离：%s" % (e, traceback.format_exc()))
        d = None
    # 旧版「团队」结构一律丢弃：个人空间改版不做迁移
    if not isinstance(d, dict) or "spaces" not in d:
        print("  [数据] 检测到旧版团队数据，已按个人空间版重置")
        d = json.loads(json.dumps(DEFAULT_DATA))
    for k, v in DEFAULT_DATA.items():
        d.setdefault(k, v)
    # JSON 合法但字段类型不对（spaces 不是列表、settings 不是对象）同样要兜住，
    # 否则服务端在启动阶段就直接崩溃，且不会留下任何提示。
    for k, v in DEFAULT_DATA.items():
        if type(d.get(k)) is not type(v):
            print("  [数据] 字段 %s 类型异常（%s），已重置为默认值" % (k, type(d.get(k)).__name__))
            d[k] = json.loads(json.dumps(v))
    if not isinstance(d.get("settings"), dict):
        d["settings"] = dict(DEFAULT_DATA["settings"])
    d["settings"] = {**DEFAULT_DATA["settings"], **d["settings"]}
    d["spaces"] = [s for s in d["spaces"] if isinstance(s, dict)]
    for s in d["spaces"]:
        s.setdefault("requests", [])
        s.setdefault("members", [])
        if not isinstance(s["requests"], list):
            s["requests"] = []
        if not isinstance(s["members"], list):
            s["members"] = []
        s["members"] = [m for m in s["members"] if isinstance(m, dict)]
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


BACKUP_INTERVAL = 86400          # 每天留一份上一份完好的数据
_save_state["backup"] = 0.0


def _rotate_backup():
    """原子写只防"写一半"，防不了逻辑写花。每天把数据文件复制成 .bak 一份，
    出事至少能回退到一天内。复制的是完整文件（新旧 whichever 都自洽）。"""
    try:
        if not os.path.exists(DATA_FILE):
            return
        shutil.copy2(DATA_FILE, DATA_FILE + ".bak")
    except Exception as e:
        print("  [错误] 数据备份失败: %s" % e)


def _flush_loop():
    while True:
        time.sleep(1.5)
        try:
            if _save_state["dirty"] and time.time() - _save_state["last"] >= SAVE_MIN_INTERVAL:
                save(force=True)
            # 周期清理内存表（约每 30 秒一次）
            if int(time.time()) % 30 < 2:
                _cleanup_memory()
            if time.time() - _save_state["backup"] > BACKUP_INTERVAL:
                _save_state["backup"] = time.time()
                _rotate_backup()
        except Exception:
            pass


# ---- 绑定验证码防爆破 ----
# /join 是免登录接口，只有"绑定码 + 6 位数字验证码"两道门。6 位数字总共
# 一百万种组合，不限次的话脚本几秒就能试完：绑定码一旦外泄，任何人都能
# 往别人的空间里塞设备，或者用同一个 deviceId 把真设备的凭证顶掉。
JOIN_FAILS = {}                 # (code, ip) / (code, "") -> {n, first, until}
JOIN_MAX_FAILS = 5              # 同一来源对同一绑定码：连错 5 次
JOIN_CODE_MAX_FAILS = 50        # 同一绑定码全局：1 小时内错 50 次（换 IP 也绕不过）
JOIN_LOCK_SECONDS = 600
JOIN_WINDOW_SECONDS = 3600


def _join_bump(bank, key, limit):
    """记一次失败；达到上限则锁定并返回剩余尝试次数。"""
    now = time.time()
    ent = bank.setdefault(key, {"n": 0, "first": now, "until": 0})
    if now - ent["first"] > JOIN_WINDOW_SECONDS:
        ent.update({"n": 0, "first": now})
    ent["n"] += 1
    if ent["n"] >= limit:
        ent.update({"n": 0, "first": now, "until": now + JOIN_LOCK_SECONDS})
        return 0
    return limit - ent["n"]


def _join_locked_until(code, ip):
    return max(JOIN_FAILS.get((code, ip), {}).get("until", 0),
               JOIN_FAILS.get((code, ""), {}).get("until", 0))


def _cleanup_memory():
    now = time.time()
    for k in [k for k, v in FRAMES.items() if now - v.get("ts", 0) > 120]:
        FRAMES.pop(k, None)
    for k in [k for k, t in VIEW_PULLS.items() if now - t > 60]:
        VIEW_PULLS.pop(k, None)
    for k in [k for k, v in SESSIONS.items() if now - v.get("ts", 0) > 60]:
        SESSIONS.pop(k, None)
    for k in [k for k, v in H264.items() if now - v.get("ts", 0) > 60]:
        H264.pop(k, None)
    for k in [k for k, t in SUSPEND.items() if t < now]:
        SUSPEND.pop(k, None)
    # 锁定早已过期、且一个窗口内没再出错的条目没有保留价值
    for k in [k for k, v in JOIN_FAILS.items()
              if v.get("until", 0) < now and now - v.get("first", 0) > JOIN_WINDOW_SECONDS]:
        JOIN_FAILS.pop(k, None)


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


POLICY_BOOLS = ("enabled", "allowScan", "allowCommands", "allowView", "allowControl",
                "silentMode", "antiKill")
POLICY_LISTS = {"disabledFeatures": 64, "blockedApps": 200}
POLICY_TEXTS = {"quietStart": 5, "quietEnd": 5, "note": 500}
CLIENT_CONFIG_MAX_JSON = 32 * 1024


def _plain_scalar(v):
    if isinstance(v, bool):
        return True
    if isinstance(v, int):
        return abs(v) <= 10 ** 12
    if isinstance(v, float):
        return math.isfinite(v) and abs(v) <= 10 ** 12
    if isinstance(v, str):
        return len(v) <= 256
    return False


def sanitize_client_config(cc):
    """clientConfig 是整份下发给客户端的远程配置。只放行有限数量的标量键，
    外加一层标量子对象（如 stream{fps,...}），别的类型与超长内容一律丢弃。"""
    if not isinstance(cc, dict):
        return None
    clean = {}
    for k, v in list(cc.items())[:96]:
        if not isinstance(k, str) or not k or len(k) > 64:
            continue
        if _plain_scalar(v):
            clean[k] = v
        elif isinstance(v, dict):
            sub = {kk: vv for kk, vv in list(v.items())[:48]
                   if isinstance(kk, str) and 0 < len(kk) <= 64 and _plain_scalar(vv)}
            if sub:
                clean[k] = sub
    if not clean or len(json.dumps(clean, ensure_ascii=False)) > CLIENT_CONFIG_MAX_JSON:
        return None
    return clean


def sanitize_policy_patch(body):
    """策略更新请求只接受约定字段，并按字段类型整理。原来 body 里有什么就
    原样存什么：blockedApps 传个数字进来，之后每一处 len(pol[...]) 都会 500，
    客户端解析到的也是一份坏策略。"""
    out = {}
    for k in POLICY_BOOLS:
        if k in body:
            out[k] = bool(body[k])
    for k, cap in POLICY_LISTS.items():
        if k in body and isinstance(body[k], (list, tuple)):
            items = []
            for x in body[k]:
                if isinstance(x, (str, int, float)) and not isinstance(x, bool):
                    s = str(x).strip()[:64]
                    if s and s not in items:
                        items.append(s)
                if len(items) >= cap:
                    break
            out[k] = items
    for k, cap in POLICY_TEXTS.items():
        if k in body and isinstance(body[k], str):
            v = body[k].strip()[:cap]
            if k in ("quietStart", "quietEnd") and v and not re.match(r"^\d{1,2}:\d{2}$", v):
                continue
            out[k] = v
    if "clientConfig" in body and isinstance(body["clientConfig"], dict):
        # 空对象是合法的"清空远程配置"，要照常写入
        out["clientConfig"] = sanitize_client_config(body["clientConfig"]) or {}
    return out


def pol_key(code, did):
    """策略存储键：code:deviceId —— 每台设备一份独立策略"""
    return code + ":" + (did or "")


def get_policy(code, did=None):
    """取某台设备的策略：空间默认值打底，再叠加该设备自己的配置。"""
    pol = dict(default_policy())
    base = DATA["policies"].get(code)
    if isinstance(base, dict):
        pol.update(base)
    if did:
        spec = DATA["policies"].get(pol_key(code, did))
        if isinstance(spec, dict):
            pol.update(spec)
    return pol


# ---- 个人空间 / 分享 ----
PERM_KEYS = ("view", "control", "command", "policy")
PERM_DEFAULT = {"view": True, "control": False, "command": False, "policy": False}
# 客户端认识的远程命令类型（见 FleetPolicy.cs 的分支）；其余类型发出去也不会被执行
COMMAND_TYPES = frozenset(("message", "scan", "lock", "openurl", "refreshpolicy", "refresh",
                           "restart", "shutdown", "exec", "mouse", "key"))


def space_by_code(code):
    return next((s for s in DATA["spaces"] if s["code"] == code), None)


def space_of_user(uid):
    return next((s for s in DATA["spaces"] if str(s.get("ownerUid")) == str(uid)), None)


def ensure_bind_pin(sp):
    """账号级 6 位绑定验证码；首次需要时生成并落盘，之后固定不变。"""
    pin = str(sp.get("bindPin", "") or "")
    if len(pin) != 6 or not pin.isdigit():
        pin = new_digits(6)
        sp["bindPin"] = pin
        try:
            save(force=True)
        except Exception:
            pass
    return pin


def ensure_space(u):
    """每个 SSO 账号固定一个个人空间；首次进入控制台时自动创建。"""
    with LOCK:
        sp = space_of_user(u["uid"])
        if sp:
            sp["ownerName"] = u["nickname"]
            sp["ownerAvatar"] = u["avatar"]
            sp["ownerEmail"] = u.get("email", "")
            ensure_bind_pin(sp)
            return sp
        code = new_code()
        while space_by_code(code):
            code = new_code()
        sp = {"code": code, "ownerUid": u["uid"], "ownerName": u["nickname"],
              "ownerAvatar": u["avatar"], "ownerEmail": u.get("email", ""),
              "createdAt": now(), "bindPin": new_digits(6), "requests": [], "members": []}
        DATA["spaces"].append(sp)
        DATA["policies"][code] = default_policy()
        save(force=True)
        log("info", "创建个人空间", "%s (%s)" % (u["nickname"], code), team=code)
        return sp


def is_owner(u, sp):
    return bool(u) and (str(u["uid"]) == str(sp.get("ownerUid")) or u["is_admin"])


def share_for_device(code, device_id):
    return next((s for s in DATA["shares"]
                 if s.get("active", True) and s["code"] == code and s["deviceId"] == device_id), None)


def binding_of(share, uid):
    return next((b for b in share.get("bindings", []) if str(b.get("uid")) == str(uid)), None)


def can_use(u, code, device_id, need):
    """need: view / control / command / policy。空间主人与管理员全放行；
    其余人必须通过分享绑定且拥有对应权限。"""
    if not u:
        return False
    sp = space_by_code(code)
    if sp and is_owner(u, sp):
        return True
    if device_id and SUSPEND.get((code, device_id), 0) > time.time():
        return False
    if not device_id:
        return False
    # 同一设备可能有多条分享：只要有一条把该用户绑上并给了对应权限即放行
    for sh in DATA["shares"]:
        if not sh.get("active", True) or sh["code"] != code or sh["deviceId"] != device_id:
            continue
        b = binding_of(sh, u["uid"])
        if b and b.get("perms", {}).get(need):
            return True
    return False


SHARE_KDF = "pbkdf2"                 # 新分享一律用 PBKDF2；旧的单轮 SHA-256 记录验证通过后自动升级
SHARE_KDF_ROUNDS = 200000


def share_hash(password, salt, kdf=SHARE_KDF):
    if kdf == SHARE_KDF:
        return hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt.encode("utf-8"),
                                   SHARE_KDF_ROUNDS).hex()
    # 兼容旧记录：单轮 SHA-256
    return hashlib.sha256((salt + "|" + password).encode("utf-8")).hexdigest()


def share_verify(share, password):
    """校验分享密码；旧算法的记录在验证通过后原地升级，调用方随后落盘即可。"""
    kdf = share.get("kdf", "sha256")
    stored = str(share.get("passwordHash", ""))
    if not stored or not hmac.compare_digest(share_hash(password, str(share.get("salt", "")), kdf), stored):
        return False
    if kdf != SHARE_KDF:
        share["passwordHash"] = share_hash(password, share["salt"])
        share["kdf"] = SHARE_KDF
    return True


# 远程桌面帧与观看会话：纯内存，不落盘（帧大且时效短）
FRAMES = {}       # (teamCode, deviceId) -> {"img": b64str, "ts": epoch, "w","h","sw","sh"}
SESSIONS = {}     # (code, deviceId) -> {kind:"view"|"control", uid, name, ts}
SUSPEND = {}      # (code, deviceId) -> until_ts（管理员终止后暂停他人访问）
VIEW_PULLS = {}   # (teamCode, deviceId) -> epoch of last admin pull
# 实时画面房间：客户端高频推帧，WebSocket 观看端直接从内存取最新帧
STREAMS = {}      # (code, deviceId) -> {seq, raw, sw, sh, w, h, ts}
# 新帧到达时唤醒观看端。原来是每个观看连接每 10ms 轮询一次并抢一次全局
# 锁：没人推流时也在空转，人多时全卡在锁上排队。改成"有帧才叫醒"。
STREAM_COND = threading.Condition(LOCK)
WS_GUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"
VIEW_TTL = 8      # 管理端超过该秒数没有拉帧，视为停止观看
MAX_FRAME_BYTES = 3 * 1024 * 1024

# H.264 低带宽实时流：客户端通过 WebSocket 推 Annex-B 访问单元，浏览器用 WebCodecs 解码
H264 = {}          # (code, deviceId) -> {seq, config, gop:[{seq,data,key,ts}], ts}
H264_MAX_FRAMES = 240
H264_MAX_BYTES = 16 * 1024 * 1024
VIEW_CONNS = {}    # (code, deviceId) -> 当前观看端 WebSocket 数量
DEFAULT_STREAM = {
    "transport": "ws",
    "videoCodec": "h264",
    "maxW": 1920,
    "maxH": 1080,
    "fps": 24,
    "bitrateKbps": 2200,
    "keyframeSec": 2,
}


def view_active(code: str, device_id: str) -> bool:
    key = (code, device_id)
    if VIEW_CONNS.get(key, 0) > 0:
        return True
    return time.time() - VIEW_PULLS.get(key, 0) < VIEW_TTL


def _clamp_int(value, lo, hi, default):
    try:
        n = int(value)
    except Exception:
        return default
    return max(lo, min(hi, n))


def stream_policy(code: str, device_id: str) -> dict:
    """客户端应采用的采集/编码参数；可在策略 clientConfig.stream 覆盖。"""
    out = dict(DEFAULT_STREAM)
    try:
        cfg = (get_policy(code, device_id).get("clientConfig") or {})
        st = cfg.get("stream") or {}
        if isinstance(st, dict):
            out["maxW"] = _clamp_int(st.get("maxW"), 640, 3840, out["maxW"])
            out["maxH"] = _clamp_int(st.get("maxH"), 360, 2160, out["maxH"])
            out["fps"] = _clamp_int(st.get("fps"), 5, 60, out["fps"])
            out["bitrateKbps"] = _clamp_int(st.get("bitrateKbps"), 300, 12000, out["bitrateKbps"])
            out["keyframeSec"] = _clamp_int(st.get("keyframeSec"), 1, 10, out["keyframeSec"])
    except Exception:
        pass
    return out


def h264_scan(data: bytes):
    """扫描 Annex-B NAL 类型，返回 (是否 IDR, 是否带 SPS)。"""
    key = False
    sps = False
    pos = 0
    n = len(data)
    while pos < n - 3:
        j = data.find(b"\x00\x00\x01", pos)
        if j < 0 or j + 3 >= n:
            break
        t = data[j + 3] & 0x1F
        if t == 5:
            key = True
        elif t == 7:
            sps = True
        pos = j + 3
    return key, sps


def h264_set_config(code: str, device_id: str, cfg: dict):
    key = (code, device_id)
    with LOCK:
        ent = H264.get(key) or {"seq": 0, "config": {}, "gop": [], "ts": 0}
        if ent.get("config") != cfg:
            ent["config"] = dict(cfg)
            ent["gop"] = []      # 编码参数变化，旧 GOP 不能再解码
        ent["ts"] = time.time()
        H264[key] = ent
        return ent["seq"]


def h264_put(code: str, device_id: str, data: bytes, dims: dict = None):
    key = (code, device_id)
    keyframe, _ = h264_scan(data)
    dims = dims or {}
    with LOCK:
        ent = H264.get(key) or {"seq": 0, "config": {}, "gop": [], "ts": 0}
        ent["seq"] = int(ent.get("seq", 0)) + 1
        item = {"seq": ent["seq"], "data": data, "key": keyframe, "ts": time.time()}
        if keyframe:
            ent["gop"] = [item]
        else:
            ent["gop"].append(item)
        # 只缓存最近一个 GOP；超限时从最老的帧开始丢，新观看端等下一个关键帧
        total = sum(len(x.get("data") or b"") for x in ent["gop"])
        while len(ent["gop"]) > 1 and (len(ent["gop"]) > H264_MAX_FRAMES or total > H264_MAX_BYTES):
            old = ent["gop"].pop(0)
            total -= len(old.get("data") or b"")
        ent["ts"] = time.time()
        H264[key] = ent
        STREAM_COND.notify_all()
        return ent["seq"]


# 设备在线判定：最后一次心跳距今不超过该秒数即视为在线
# （默认心跳 2s，留出网络抖动余量；clientConfig.fleetIntervalSec 最大 60s，
#  因此窗口取心跳间隔 + 10s 的动态值更准确——见 member_online）
ONLINE_BASE_WINDOW = 30


def _clean_ip(value):
    """把反代头里的 IP 规整成 IPv4/IPv6 字符串，非法值返回空。"""
    raw = str(value or "").strip().split(",")[0].strip()
    if raw.startswith("[") and "]" in raw:
        raw = raw[1:raw.index("]")]
    elif raw.count(":") == 1 and "." in raw:  # 1.2.3.4:5678
        raw = raw.rsplit(":", 1)[0]
    try:
        ip = ipaddress.ip_address(raw)
        if isinstance(ip, ipaddress.IPv6Address) and ip.ipv4_mapped:
            ip = ip.ipv4_mapped
        return ip.compressed
    except Exception:
        return ""


def request_ip(handler):
    """反代来的请求优先取 X-Real-IP / X-Forwarded-For；直连请求只信 peer 地址。"""
    peer = _clean_ip(getattr(handler, "client_address", ("",))[0])
    h = getattr(handler, "headers", None)
    if h is not None and peer:
        try:
            trusted = peer == "127.0.0.1" or peer == "::1" or ipaddress.ip_address(peer).is_private
        except Exception:
            trusted = False
        if trusted:
            for name in ("X-Real-IP", "X-Forwarded-For"):
                got = _clean_ip(h.get(name))
                if got:
                    return got
    return peer or "127.0.0.1"


def _device_interval(code: str, device_id: str = "") -> int:
    """读取该设备策略里的心跳间隔；旧代码只看空间级配置，会误判离线。"""
    try:
        cfg = (get_policy(code, device_id or None).get("clientConfig") or {})
        sec = int(cfg.get("fleetIntervalSec", 2))
        return sec if 1 <= sec <= 120 else 2
    except Exception:
        return 2


def _legacy_last_seen_ts(m: dict) -> float:
    text = str(m.get("lastSeen", "") or "")
    if not text:
        return 0.0
    try:
        today = datetime.now().strftime("%Y-%m-%d")
        ts = datetime.strptime(today + " " + text, "%Y-%m-%d %H:%M:%S").timestamp()
        if ts - time.time() > 60:  # 凌晨读取昨天的 lastSeen
            ts -= 86400
        return ts
    except Exception:
        return 0.0


def member_online(code: str, m: dict) -> bool:
    ts = float(m.get("lastSeenTs", 0) or 0)
    if ts <= 0:
        ts = _legacy_last_seen_ts(m)
    if ts <= 0:
        return False
    interval = _device_interval(code, m.get("deviceId", ""))
    # 30 秒起步，给网络抖动留余量；最长 150 秒，避免设备真离线后一直显示在线
    window = max(ONLINE_BASE_WINDOW, min(150, interval * 4 + 10))
    return (time.time() - ts) < window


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
def stream_put(code, device_id, raw, sw=0, sh=0, w=0, h=0):
    """更新某设备最新画面，并通知所有长连接观看端。"""
    key = (code, device_id)
    with LOCK:
        old = STREAMS.get(key) or {}
        STREAMS[key] = {"seq": int(old.get("seq", 0)) + 1, "raw": raw,
                        "sw": int(sw or 0), "sh": int(sh or 0),
                        "w": int(w or 0), "h": int(h or 0), "ts": time.time()}
        FRAMES[key] = {"img": "", "raw": raw, "ts": time.time(),
                       "w": int(w or 0), "h": int(h or 0),
                       "sw": int(sw or 0), "sh": int(sh or 0)}
        STREAM_COND.notify_all()
    return STREAMS[key]["seq"]


class Handler(BaseHTTPRequestHandler):
    server_version = "SevenEndpointFleet/1.0"

    def log_message(self, fmt, *args):
        # 精简控制台输出
        sys.stderr.write("  %s - %s\n" % (self.address_string(), fmt % args))

    # ---- helpers ----
    def _send(self, status, body: bytes, content_type="application/json; charset=utf-8", extra=None):
        stage = getattr(self, "_stage", None)
        if stage is not None:
            # team_route 正持有全局锁：先把响应攒起来，等锁放开再写 socket。
            # 否则一个网络很慢的客户端就能让所有心跳、推流、观看一起排队。
            stage.append((status, body, content_type, extra))
            return
        self._send_now(status, body, content_type, extra)

    def _send_now(self, status, body: bytes, content_type, extra):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        if not (extra and "Cache-Control" in extra):
            self.send_header("Cache-Control", "no-store")
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Methods", "GET,POST,PUT,DELETE,OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "Content-Type,Authorization,X-Auth-Token")
        # 控制台页面能远程操控设备，不能被别的站点套进 iframe 里替用户点按钮；
        # nosniff 防止把接口返回的 JSON 当成脚本/样式误读。
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("X-Frame-Options", "SAMEORIGIN")
        self.send_header("Referrer-Policy", "strict-origin-when-cross-origin")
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

    # ---- WebSocket：远程画面长连接 ----
    def _ws_accept(self):
        key = (self.headers.get("Sec-WebSocket-Key") or "").strip()
        if not key:
            return False
        accept = base64.b64encode(hashlib.sha1((key + WS_GUID).encode("ascii")).digest()).decode("ascii")
        self.protocol_version = "HTTP/1.1"
        self.send_response(101, "Switching Protocols")
        self.send_header("Upgrade", "websocket")
        self.send_header("Connection", "Upgrade")
        self.send_header("Sec-WebSocket-Accept", accept)
        self.end_headers()
        self.wfile.flush()
        self.close_connection = True
        return True

    def _ws_send(self, payload, opcode=2):
        # 空 ping/pong/close 帧是合法的；只有空的数据帧才没有发送价值。
        if not payload and opcode == 2:
            return
        n = len(payload)
        head = bytearray([0x80 | opcode])
        if n < 126:
            head.append(n)
        elif n < 65536:
            head.append(126); head.extend(struct.pack("!H", n))
        else:
            head.append(127); head.extend(struct.pack("!Q", n))
        self.wfile.write(bytes(head) + payload)
        self.wfile.flush()

    _ws_timeout = 0.35

    def _ws_readable(self, wait=0.0):
        """socket 上有新数据，或者读缓冲里还压着上一次多读进来的字节。
        rfile 带缓冲：一次 read 会把同一段 TCP 里的后续帧一起读进缓冲，
        而这部分数据 select() 是看不见的。只信 select，紧挨着到达的第二条
        消息（例如控制标记后面的 close 帧）就会一直漏读，连接变成僵尸。
        wait > 0 时缓冲和 socket 都空就在 socket 上等这么多秒，避免空转。"""
        try:
            self.connection.settimeout(0)
            buffered = bool(self.rfile.peek(0))
        except Exception:
            buffered = False
        try:
            self.connection.settimeout(self._ws_timeout)
        except Exception:
            pass
        if buffered:
            return True
        try:
            ready, _, _ = select.select([self.connection], [], [], wait)
        except Exception:
            return False
        return bool(ready)

    WS_MAX_MESSAGE = 4 * 1024 * 1024

    def _ws_read(self):
        """读一个 WebSocket 消息；超时返回 None，断开返回 "close"。
        分片帧（FIN=0 + continuation）会拼成完整消息再返回，上限 4MB。"""
        try:
            h = self.rfile.read(2)
        except socket.timeout:
            return None
        except Exception:
            return "close"
        if not h or len(h) < 2:
            return "close"
        b1, b2 = h[0], h[1]
        fin = bool(b1 & 0x80)
        opcode = b1 & 0x0f
        masked = bool(b2 & 0x80)
        n = b2 & 0x7f
        try:
            if n == 126:
                n = struct.unpack("!H", self.rfile.read(2))[0]
            elif n == 127:
                n = struct.unpack("!Q", self.rfile.read(8))[0]
            if n > self.WS_MAX_MESSAGE:
                return "close"
            mask = self.rfile.read(4) if masked else b""
            payload = self.rfile.read(n) if n else b""
            if len(payload) != n:
                return "close"        # 读到一半断流，帧流已经错位
            if masked and payload:
                # 客户端帧必须带掩码。原来逐字节异或：一帧 3MB 就是三百万次
                # Python 循环，24fps 推流时 CPU 大半耗在这里。改成整数异或，
                # 整帧在 C 层一次算完。
                pad = mask * (n // 4 + 1)
                payload = (int.from_bytes(payload, "big")
                           ^ int.from_bytes(pad[:n], "big")).to_bytes(n, "big")
        except Exception:
            return "close"
        if opcode >= 8:
            return opcode, payload          # 控制帧不分片
        frag = getattr(self, "_ws_frag", None)
        if not fin:
            if opcode == 0:
                if frag is None:
                    return "close"          # 没有起始帧的续帧：帧流已错位
                kind, buf = frag
            else:
                kind, buf = opcode, bytearray()
            if len(buf) + len(payload) > self.WS_MAX_MESSAGE:
                self._ws_frag = None
                return "close"
            buf.extend(payload)
            self._ws_frag = (kind, buf)
            return None
        if opcode == 0:
            if frag is None:
                return "close"
            kind, buf = frag
            self._ws_frag = None
            if len(buf) + len(payload) > self.WS_MAX_MESSAGE:
                return "close"
            buf.extend(payload)
            return kind, bytes(buf)
        return opcode, payload

    def _remote_ws(self, path):
        # /api/teams/<code>/ws/<deviceId>：浏览器观看端。H.264 优先，JPEG 兼容。
        rest = path[len("/api/teams/"):]
        if "/ws/" not in rest:
            return self.err("WebSocket 路径无效", 404)
        code, did = rest.split("/ws/", 1)
        code, did = code.upper(), did.strip("/")
        user = sso_identity(self)
        if not user:
            return self.err("请先登录", 401)
        if not did or not can_use(user, code, did, "view"):
            return self.err("无权观看该设备", 403)
        if not self._ws_accept():
            return
        key = (code, did)
        name = user["nickname"] or user["username"]
        with LOCK:
            VIEW_CONNS[key] = VIEW_CONNS.get(key, 0) + 1
            VIEW_PULLS[key] = time.time()
            old = SESSIONS.get(key) or {}
            SESSIONS[key] = {
                "kind": old.get("kind", "view") if time.time() - old.get("ts", 0) < 30 else "view",
                "uid": user["uid"], "name": name, "ts": time.time(),
            }
        last_jpeg_seq = 0
        last_h264_seq = 0
        sent_codec = ""
        view_mode = ""
        last_ping = time.time()
        last_auth = time.time()
        self._ws_timeout = 0.35
        self.connection.settimeout(self._ws_timeout)
        closing = False
        try:
            while True:
                # ---- 1) 取最新画面。锁内只拷贝引用，网络发送在锁外 ----
                delivered = 0
                with LOCK:
                    VIEW_PULLS[key] = time.time()
                    h = H264.get(key) or {}
                    hseq = int(h.get("seq", 0))
                    hcfg = dict(h.get("config") or {})
                    hts = float(h.get("ts", 0) or 0)
                    hgop = list(h.get("gop") or []) if hseq > last_h264_seq else []
                    room = STREAMS.get(key)
                    jseq = int((room or {}).get("seq", 0))
                    jraw = (room or {}).get("raw", b"")
                h264_active = bool(hcfg.get("codec")) and hseq > 0 and time.time() - hts < 10
                if h264_active:
                    if view_mode != "h264":
                        view_mode = "h264"
                        last_h264_seq = 0
                    cfg_key = json.dumps(hcfg, sort_keys=True, ensure_ascii=False)
                    if cfg_key != sent_codec:
                        msg = {"type": "codec"}
                        msg.update(hcfg)
                        try:
                            self._ws_send(json.dumps(msg, ensure_ascii=False).encode("utf-8"), 1)
                        except Exception:
                            closing = True
                        sent_codec = cfg_key
                    if hseq > last_h264_seq and not closing:
                        items = [x for x in hgop if int(x.get("seq", 0)) > last_h264_seq]
                        # 观看端落后出 GOP：从最新关键帧重开，避免花屏
                        if items and int(items[0].get("seq", 0)) > last_h264_seq + 1:
                            keys = [x for x in items if x.get("key")]
                            if keys:
                                start_seq = int(keys[-1].get("seq", 0))
                                items = [x for x in items if int(x.get("seq", 0)) >= start_seq]
                            else:
                                items = []
                        for it in items:
                            try:
                                self._ws_send(it.get("data") or b"", 2)
                            except Exception:
                                closing = True
                                break
                            last_h264_seq = int(it.get("seq", 0))
                            delivered += 1
                elif jseq > 0 and jraw:
                    if view_mode != "jpeg":
                        view_mode = "jpeg"
                        last_jpeg_seq = 0
                        try:
                            self._ws_send(json.dumps({"type": "stream", "codec": "jpeg"}).encode("utf-8"), 1)
                        except Exception:
                            closing = True
                    if jseq <= last_jpeg_seq:
                        jraw = b""
                    if jraw and not closing:
                        try:
                            self._ws_send(jraw, 2)
                        except Exception:
                            closing = True
                        last_jpeg_seq = jseq
                        delivered += 1
                if closing:
                    break
                # ---- 2) 读浏览器发来的消息（把缓冲里的排空）----
                while self._ws_readable():
                    got = self._ws_read()
                    if got == "close":
                        closing = True
                        break
                    if not got:
                        break
                    op, payload = got
                    if op == 8:
                        closing = True
                        break
                    if op == 9:
                        try:
                            self._ws_send(payload, 10)
                        except Exception:
                            closing = True
                            break
                    elif op == 1:
                        try:
                            msg = json.loads(payload.decode("utf-8"))
                        except Exception:
                            msg = {}
                        if msg.get("type") == "control" and can_use(user, code, did, "control"):
                            with LOCK:
                                SESSIONS[key] = {"kind": "control", "uid": user["uid"],
                                                 "name": name, "ts": time.time()}
                if closing:
                    break
                # ---- 3) 权限与登录态定期复核 ----
                # 握手时验一次并不够：管理员点了"终止操作"、分享被撤销、登录
                # 过期之后，已经连上的观看端原来还能一直看下去。
                now = time.time()
                if now - last_auth >= 2:
                    last_auth = now
                    if not can_use(user, code, did, "view"):
                        try:
                            self._ws_send(struct.pack("!H", 4003), 8)
                        except Exception:
                            pass
                        break
                if now - last_ping > 20:
                    try:
                        self._ws_send(b"", 9)
                    except Exception:
                        break
                    last_ping = now
                # ---- 4) 没有新帧就等，有帧到达时推流端会叫醒这里 ----
                if delivered == 0:
                    with STREAM_COND:
                        STREAM_COND.wait(0.2)
        finally:
            with LOCK:
                n = VIEW_CONNS.get(key, 0) - 1
                if n > 0:
                    VIEW_CONNS[key] = n
                else:
                    VIEW_CONNS.pop(key, None)
                    VIEW_PULLS.pop(key, None)
            try:
                self.close_connection = True
            except Exception:
                pass

    def _push_ws(self, path, query):
        # /api/teams/<code>/push/<deviceId>?token=...：客户端 H.264 Annex-B 推流
        rest = path[len("/api/teams/"):]
        if "/push/" not in rest:
            return self.err("推流路径无效", 404)
        code, did = rest.split("/push/", 1)
        code, did = code.upper(), did.strip("/")
        token = (self.headers.get("X-Device-Token") or self.headers.get("X-Auth-Token")
                 or (query.get("token", [""])[0]) or "").strip()
        with LOCK:
            team = space_by_code(code)
            m = next((x for x in (team or {}).get("members", []) if x.get("token") == token and token), None)
            if not m or m.get("deviceId") != did:
                return self.err("设备凭证无效", 403)
            if not get_policy(code, did).get("allowView", True):
                return self.err("策略禁止观看", 403)
        if not self._ws_accept():
            return

        def qi(name):
            try:
                return max(0, min(8192, int(query.get(name, ["0"])[0] or 0)))
            except Exception:
                return 0

        dims = {"sw": qi("sw"), "sh": qi("sh"), "w": qi("w"), "h": qi("h")}
        last_ping = time.time()
        last_auth = time.time()

        def member_alive():
            """成员凭证是否仍然有效（设备被移除 / 策略关掉画面后推流必须断）。"""
            with LOCK:
                team = space_by_code(code)
                m = next((x for x in (team or {}).get("members", [])
                          if x.get("token") == token and token), None)
                return bool(m) and m.get("deviceId") == did \
                    and bool(get_policy(code, did).get("allowView", True))

        self._ws_timeout = 0.5
        self.connection.settimeout(self._ws_timeout)
        try:
            self._ws_send(json.dumps({
                "type": "ready", "transport": "ws-h264",
                "maxFrameBytes": MAX_FRAME_BYTES,
                "stream": stream_policy(code, did),
            }, ensure_ascii=False).encode("utf-8"), 1)
        except Exception:
            return
        try:
            while True:
                got = None
                # 没数据就在 socket 上等 0.25s；零超时探测会让这条线程空转吃满一个核
                if self._ws_readable(0.25):
                    got = self._ws_read()
                if got == "close":
                    break
                if got:
                    op, payload = got
                    if op == 8:
                        break
                    if op == 9:
                        try:
                            self._ws_send(payload, 10)
                        except Exception:
                            break
                    elif op == 1:
                        try:
                            msg = json.loads(payload.decode("utf-8"))
                        except Exception:
                            msg = {}
                        typ = msg.get("type")
                        if typ == "codec":
                            codec = str(msg.get("codec", "") or "")[:64]
                            if not codec.lower().startswith("avc1."):
                                self._ws_send(json.dumps({"type": "error", "error": "仅支持 H.264 (avc1)"},
                                                         ensure_ascii=False).encode("utf-8"), 1)
                                continue
                            try:
                                cfg = {
                                    "codec": codec,
                                    "width": max(0, min(8192, int(msg.get("width", 0) or 0))),
                                    "height": max(0, min(8192, int(msg.get("height", 0) or 0))),
                                    "fps": max(0, min(120, int(msg.get("fps", 0) or 0))),
                                }
                            except (TypeError, ValueError):
                                self._ws_send(json.dumps({"type": "error", "error": "codec 参数无效"},
                                                         ensure_ascii=False).encode("utf-8"), 1)
                                continue
                            h264_set_config(code, did, cfg)
                            self._ws_send(json.dumps({"type": "codec-ok"}, ensure_ascii=False).encode("utf-8"), 1)
                        elif typ in ("meta", "size"):
                            for k in ("sw", "sh", "w", "h"):
                                if msg.get(k) is not None:
                                    try:
                                        dims[k] = max(0, min(8192, int(msg[k])))
                                    except Exception:
                                        pass
                        elif typ == "ping":
                            self._ws_send(json.dumps({"type": "pong", "ts": time.time()}).encode("utf-8"), 1)
                    elif op == 2:
                        if not payload:
                            continue
                        if len(payload) > MAX_FRAME_BYTES:
                            self._ws_send(json.dumps({"type": "error", "error": "单帧超过 3MB"},
                                                     ensure_ascii=False).encode("utf-8"), 1)
                            break
                        h264_put(code, did, payload, dims)
                now = time.time()
                if now - last_auth >= 5:
                    last_auth = now
                    if not member_alive():
                        break
                if now - last_ping > 20:
                    try:
                        self._ws_send(b"", 9)
                    except Exception:
                        break
                    last_ping = now
        finally:
            try:
                self.close_connection = True
            except Exception:
                pass

    def _binary_frame(self, path, query):
        rest = path[len("/api/teams/"):]
        if "/frame/" not in rest:
            return self.err("帧路径无效", 404)
        code, did = rest.split("/frame/", 1)
        code, did = code.upper(), did.strip("/")
        token = (self.headers.get("X-Device-Token") or self.headers.get("X-Auth-Token")
                 or (query.get("token", [""])[0]) or "").strip()
        with LOCK:
            team = space_by_code(code)
            m = next((x for x in (team or {}).get("members", []) if x.get("token") == token and token), None)
            if not m or m.get("deviceId") != did:
                return self.err("设备凭证无效", 403)
            if not get_policy(code, did).get("allowView", True):
                return self.err("策略禁止观看", 403)
        try:
            n = int(self.headers.get("Content-Length", "0") or 0)
        except Exception:
            n = 0
        if n <= 0 or n > MAX_FRAME_BYTES:
            return self.err("帧大小无效", 413)
        raw = self.rfile.read(n)
        if not raw:
            return self.err("空帧", 400)
        seq = stream_put(code, did, raw,
                         self.headers.get("X-Screen-W", 0), self.headers.get("X-Screen-H", 0),
                         self.headers.get("X-Frame-W", 0), self.headers.get("X-Frame-H", 0))
        return self.ok({"ok": True, "seq": seq})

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
    TRUSTED_SITE_SUFFIX = os.environ.get("SEVEN_TRUSTED_DOMAINS", "newera2625.top")

    def _cross_site(self):
        """请求是否由别的网站发起。登录态是 Cookie，浏览器在跨站 POST 和跨站
        WebSocket 握手里也会带上它——只认 Cookie 就等于把"发命令 / 看画面 /
        改策略"交给任意第三方页面代点。客户端（C# / 脚本）不带 Origin 与
        Sec-Fetch-Site，不受影响。"""
        if (self.headers.get("Sec-Fetch-Site") or "").lower() == "cross-site":
            return True
        origin = self.headers.get("Origin")
        if not origin:
            return False
        try:
            ohost = (urlparse(origin).hostname or "").lower()
        except Exception:
            return True
        host = (self.headers.get("X-Forwarded-Host") or self.headers.get("Host") or "") \
            .split(",")[0].strip().lower()
        if host.startswith("["):
            host = host[1:host.index("]")] if "]" in host else host
        else:
            host = host.rsplit(":", 1)[0] if host.count(":") == 1 else host
        if ohost == host:
            return False
        suffixes = tuple(s.strip().lower() for s in self.TRUSTED_SITE_SUFFIX.split(",") if s.strip())
        return not any(ohost.endswith("." + s) for s in suffixes)

    def _dispatch(self, method):
        parsed = urlparse(self.path)
        path = parsed.path
        query = parse_qs(parsed.query)
        # 改数据的请求与 WebSocket 握手一律拒绝跨站来源
        if self._cross_site() and (method not in ("GET", "HEAD", "OPTIONS")
                                   or "/ws/" in path or "/push/" in path):
            return self.err("跨站请求被拒绝", 403)
        # WebSocket 长连接 / 客户端二进制帧：必须在读取 JSON body 之前分流
        if method == "GET" and path.startswith("/api/teams/") and "/push/" in path:
            return self._push_ws(path, query)
        if method == "GET" and path.startswith("/api/teams/") and "/ws/" in path:
            return self._remote_ws(path)
        if (method == "POST" and path.startswith("/api/teams/") and "/frame/" in path
                and (self.headers.get("Content-Type") or "").lower().startswith("image/")):
            return self._binary_frame(path, query)
        body = self.read_body() if method in ("POST", "PUT", "DELETE") else {}
        if body is None:
            return self.err("请求体过大", 413)

        try:
            # 官网默认语言：简体中文；用户选过语言则按 xqn_lang 跳转
            # BACKUP_ROOT_SERVED: 首页固定中文，路径保持 "/" 不变（唯一可收录路径）
            if method == "GET" and path == "/":
                lang = cookie_value(self, "xqn_lang").lower()
                if lang == "en":
                    return self.serve_static(SITE_DIR, "index.html", None)
                return self.serve_static(SITE_DIR, "zh/index.html", None)
            # /zh/ 与 / 重复：折叠到根路径
            if method == "GET" and path in ("/zh", "/zh/", "/zh/index.html"):
                self.send_response(301)
                self.send_header("Location", "/")
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            if method == "GET" and path in ("/web", "/web/"):
                return self._sso_gate("/web/index.html", parsed.query)
            if method == "GET" and path.startswith("/web/"):
                rel = path[len("/web/"):]
                if path == "/web/login.html":
                    # 登录页已撤销，统一交给新启年 SSO
                    nxt = (query.get("next", ["/web/index.html"])[0] or "/web/index.html")
                    self.send_response(302)
                    self.send_header("Location", sso_login_url_for(self, nxt))
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
                if rel == "profile.html":
                    # 个人中心：任意已登录用户可访问（管理台本身仍限管理员）
                    if not sso_identity(self):
                        self.send_response(302)
                        self.send_header("Location", sso_login_url_for(self, "/web/profile.html"))
                        self.send_header("Content-Length", "0")
                        self.end_headers()
                        return
                    return self.serve_static(WEB_DIR, rel, NOINDEX)
                if rel.endswith(".html"):
                    return self._sso_gate(path, parsed.query)
                return self.serve_static(WEB_DIR, rel, NOINDEX)
            if method == "GET" and path.startswith("/share/"):
                return self.serve_static(WEB_DIR, "share.html", NOINDEX)
            if method == "GET" and path in ("/admin", "/admin/"):
                u = sso_identity(self)
                if not u or not u["is_admin"]:
                    return self._send(404, b"Not Found", "text/plain; charset=utf-8")
                return self.serve_static(WEB_DIR, "admin.html", NOINDEX)
            if method == "GET" and not path.startswith("/api/"):
                if path == "/api":
                    return self.err("文件不存在", 404)
                rel = path.lstrip("/")
                # 官网只有根路径 "/" 可收录；其余页面一律 noindex 头
                return self.serve_static(SITE_DIR, rel, NOINDEX)

            # API
            # ---- 个人中心：转发到新启年 SSO（透传 Cookie，浏览器无需跨域）----
            SSO_PROXY = {
                ("GET", "/api/profile"), ("GET", "/api/profile/binds"),
                ("POST", "/api/profile/avatar"), ("POST", "/api/profile/update"),
                ("POST", "/api/profile/unbind"), ("POST", "/api/send-code"),
                ("POST", "/api/devices/ban"), ("POST", "/api/devices/unban"),
                ("POST", "/api/devices/logout-all"),
            }
            if (method, path) in SSO_PROXY:
                return self._proxy_sso(path, method)

            if path == "/api/health":
                return self.ok({"ok": True, "mode": "cloud", "server": DATA["settings"].get("serverName"),
                                "spaces": len(DATA["spaces"]), "time": now(), "version": "1.3.0"})

            if path == "/api/whoami" and method == "GET":
                # 官网右上角用户区用：未登录也返回 200，前端据此渲染「登录」按钮
                u = sso_identity(self)
                if not u:
                    return self.ok({"ok": True, "logged_in": False, "user": None})
                return self.ok({"ok": True, "logged_in": True, "user": {
                    "username": u["username"], "nickname": u["nickname"],
                    "avatar": u["avatar"], "is_admin": bool(u["is_admin"])}})

            # ---- 账号系统（已并入新启年 SSO：本地账号 / 密码 / 会话全部停用）----
            if path == "/api/auth/login" and method == "POST":
                return self.ok({"ok": False, "error": "本站已启用新启年 SSO，请使用统一账号登录",
                                "sso": sso_login_url_for(self, "/web/index.html")}, 410)

            if path in ("/api/auth/me", "/api/sso/me") and method == "GET":
                u = sso_identity(self)
                if not u:
                    return self.ok({"ok": False, "error": "auth_required"}, 401)
                sp = ensure_space(u)
                return self.ok({"ok": True, "username": u["username"], "nickname": u["nickname"],
                                "avatar": u["avatar"], "email": u.get("email", ""),
                                "uid": u["uid"], "role": "admin" if u["is_admin"] else "user",
                                "is_admin": bool(u["is_admin"]),
                                "space": {"code": sp["code"], "name": sp["ownerName"]},
                                "via": "sso"})

            if path == "/api/auth/logout" and method == "POST":
                # 本站不保存任何会话；退出统一由 SSO 处理，前端随后调 SSO /api/logout
                return self.ok({"ok": True, "sso_logout": SSO_LOGOUT_URL})

            if path == "/api/auth/changepwd" and method == "POST":
                return self.ok({"ok": False, "error": "密码由新启年 SSO 统一管理，请前往个人中心修改",
                                "sso_profile": SSO_PROFILE_URL}, 410)

            # ---- 接口鉴权：客户端接口免登录；其余管理/分享接口要求 SSO 登录 ----
            guard_action = ""
            if path.startswith("/api/teams/"):
                rest = path[len("/api/teams/"):]
                slash = rest.find("/")
                guard_action = "" if slash < 0 else rest[slash + 1:]
            u = sso_identity(self)
            self.user = u
            guest_ok = (
                (method, path) in CLIENT_API_FREE
                or (path.startswith("/api/teams/") and method == "POST" and guard_action in CLIENT_API_PREFIXES)
                or (path.startswith("/api/teams/") and method == "GET" and guard_action == "policy")
                or (path == "/api/commands" and method == "GET")
                or (path.startswith("/api/share/") and method == "GET")
                or path == "/api/whoami"
            )
            if not guest_ok and not u:
                return self.ok({"ok": False, "error": "auth_required"}, 401)

            if path == "/api/teams" and method == "GET":
                # 管理页用：admin 看全部空间，普通用户只看到自己
                with LOCK:
                    u2 = sso_identity(self)
                    if not u2:
                        return self.ok({"ok": False, "error": "auth_required"}, 401)
                    sp = ensure_space(u2)
                    items = DATA["spaces"] if u2["is_admin"] else [sp]
                    return self.ok([{
                        "code": t["code"], "name": t["ownerName"], "createdAt": t["createdAt"],
                        "ownerUid": t.get("ownerUid"), "ownerEmail": t.get("ownerEmail", ""),
                        "members": len(t["members"]),
                        "pending": len([r for r in t["requests"] if r["status"] == "pending" and r.get("type", "join") != "leave"]),
                        "pendingLeave": len([r for r in t["requests"] if r["status"] == "pending" and r.get("type") == "leave"]),
                        "online": len([m for m in t["members"] if member_online(t["code"], m)]),
                    } for t in items])

            if path == "/api/teams" and method == "POST":
                # 团队已改为个人空间：每人一个固定绑定码，不再手动创建
                return self.ok({"ok": False, "error": "每个账号已自动拥有个人空间，无需创建"}, 410)

            # ---- 我的空间（控制台首屏数据）----
            if path == "/api/my" and method == "GET":
                u2 = sso_identity(self)
                if not u2:
                    return self.ok({"ok": False, "error": "auth_required"}, 401)
                sp = ensure_space(u2)
                code = sp["code"]
                policy = get_policy(code)
                policies = {m["deviceId"]: get_policy(code, m["deviceId"]) for m in sp["members"]}
                cmds = [c for c in DATA["commands"] if c["teamCode"] == code
                        and not c.get("ephemeral")][:200]
                with LOCK:
                    shares = []
                    for sh in DATA["shares"]:
                        if sh["code"] != code:
                            continue
                        shares.append({
                            "id": sh["id"], "deviceId": sh["deviceId"], "deviceName": sh["deviceName"],
                            "active": sh.get("active", True), "createdAt": sh["createdAt"],
                            "bindings": len(sh.get("bindings", [])),
                            "url": public_url(self, "/share/" + sh["token"]),
                        })
                    shared = []
                    for sh in DATA["shares"]:
                        b = binding_of(sh, u2["uid"])
                        if not b:
                            continue
                        owner_sp = space_by_code(sh["code"])
                        owner_dev = next((m for m in (owner_sp or {}).get("members", [])
                                          if m["deviceId"] == sh["deviceId"]), None)
                        shared.append({
                            "shareId": sh["id"], "code": sh["code"], "deviceId": sh["deviceId"],
                            "deviceName": sh["deviceName"], "ownerName": sh.get("ownerName", ""),
                            "perms": b.get("perms", PERM_DEFAULT), "boundAt": b.get("boundAt", ""),
                            "online": member_online(sh["code"], owner_dev) if owner_dev else False,
                            "ip": (owner_dev or {}).get("ip", ""),
                            "lastSeen": (owner_dev or {}).get("lastSeen", ""),
                            "joinedAt": (owner_dev or {}).get("joinedAt", ""),
                            "url": public_url(self, "/share/" + sh["token"]),
                        })
                return self.ok({
                    "ok": True,
                    "space": {"code": code, "name": sp["ownerName"], "avatar": sp.get("ownerAvatar", ""),
                              "bindPin": ensure_bind_pin(sp),
                              "createdAt": sp["createdAt"], "bindUrl": public_url(self, "/web/devices.html")},
                    "requests": [{"id": r["id"], "type": r.get("type", "join"), "deviceId": r["deviceId"],
                                  "deviceName": r["deviceName"], "verificationCode": r["verificationCode"],
                                  "createdAt": r["createdAt"], "status": r["status"],
                                  "ip": r.get("ip", "")} for r in sp["requests"]],
                    "members": [{"deviceId": m["deviceId"], "deviceName": m["deviceName"],
                                 "joinedAt": m["joinedAt"], "lastSeen": m["lastSeen"],
                                 "status": "在线" if member_online(code, m) else "离线", "ip": m.get("ip", ""),
                                 "ownerName": sp["ownerName"], "ownerEmail": sp.get("ownerEmail", ""),
                                 "online": member_online(code, m),
                                 "viewing": view_active(code, m["deviceId"])} for m in sp["members"]],
                    "commands": cmds, "policy": policy, "policies": policies,
                    "shares": shares, "shared": shared,
                })

            # ---- 设备分享（主人侧）----
            if path == "/api/shares":
                u2 = getattr(self, "user", None)
                sp = ensure_space(u2)
                code = (query.get("code", [""])[0] or sp["code"]).upper()
                if code != sp["code"] and not u2["is_admin"]:
                    return self.err("无权查看", 403)
                if method == "GET":
                    with LOCK:
                        items = []
                        for sh in DATA["shares"]:
                            if sh["code"] != code:
                                continue
                            items.append({
                                "id": sh["id"], "deviceId": sh["deviceId"], "deviceName": sh["deviceName"],
                                "ownerName": sh.get("ownerName", ""), "active": sh.get("active", True),
                                "createdAt": sh["createdAt"], "url": public_url(self, "/share/" + sh["token"]),
                                "bindings": len(sh.get("bindings", [])),
                                "note": sh.get("note", ""),
                            })
                        return self.ok({"ok": True, "shares": items})
                if method == "POST":
                    dev = str(body.get("deviceId", ""))
                    pwd = str(body.get("password", ""))
                    note = str(body.get("note", ""))[:64]
                    if len(pwd) < 4:
                        return self.err("分享密码至少 4 位")
                    m = next((x for x in sp["members"] if x["deviceId"] == dev), None)
                    if not m:
                        return self.err("设备不在我的空间内")
                    if not (m.get("token") and any(x["deviceId"] == dev for x in sp["members"])):
                        return self.err("设备不在我的空间内")
                    salt = secrets.token_hex(8)
                    sh = {"id": new_id(), "token": secrets.token_hex(16), "ownerUid": sp["ownerUid"],
                          "ownerName": sp["ownerName"], "code": code, "deviceId": dev,
                          "deviceName": m["deviceName"], "salt": salt, "kdf": SHARE_KDF,
                          "passwordHash": share_hash(pwd, salt), "createdAt": now(),
                          "active": True, "fails": 0, "lockUntil": 0, "note": note, "bindings": []}
                    with LOCK:
                        DATA["shares"].insert(0, sh)
                        save(force=True)
                    log("info", "创建设备分享", m["deviceName"], team=code, device=dev)
                    return self.ok({"ok": True, "share": {
                        "id": sh["id"], "url": public_url(self, "/share/" + sh["token"]),
                        "deviceName": sh["deviceName"], "createdAt": sh["createdAt"]}})
                return self.err("未知操作", 404)

            if path.startswith("/api/shares/"):
                u2 = getattr(self, "user", None)
                rest = path[len("/api/shares/"):]
                sid = rest.split("/")[0]
                sub = rest[len(sid) + 1:] if "/" in rest else ""
                sh = next((x for x in DATA["shares"] if x["id"] == sid), None)
                if not sh:
                    return self.err("分享不存在或已删除", 404)
                if not (u2["is_admin"] or str(sh["ownerUid"]) == str(u2["uid"])):
                    return self.err("无权操作该分享", 403)
                if method == "GET" and sub == "":
                    return self.ok({"ok": True, "share": {
                        "id": sh["id"], "deviceId": sh["deviceId"], "deviceName": sh["deviceName"],
                        "ownerName": sh.get("ownerName", ""), "active": sh.get("active", True),
                        "createdAt": sh["createdAt"], "note": sh.get("note", ""),
                        "url": public_url(self, "/share/" + sh["token"]),
                        "bindings": sh.get("bindings", [])}})
                if method == "DELETE" and sub == "":
                    with LOCK:
                        sh["active"] = False
                        n = len(sh.get("bindings", []))
                        sh["bindings"] = []          # 删除分享 -> 所有绑定立即失效
                        save(force=True)
                    log("warn", "删除分享", "%s（解绑 %d 人）" % (sh["deviceName"], n), team=sh["code"])
                    return self.ok({"ok": True, "unbound": n})
                if method == "POST" and sub == "password":
                    pwd = str(body.get("password", ""))
                    if len(pwd) < 4:
                        return self.err("分享密码至少 4 位")
                    salt = secrets.token_hex(8)
                    with LOCK:
                        sh["salt"] = salt
                        sh["kdf"] = SHARE_KDF
                        sh["passwordHash"] = share_hash(pwd, salt)
                        sh["fails"] = 0
                        sh["lockUntil"] = 0
                        sh["active"] = True
                        save(force=True)
                    return self.ok({"ok": True})
                if method == "POST" and sub == "unbind":
                    uid = str(body.get("uid", ""))
                    with LOCK:
                        before = len(sh.get("bindings", []))
                        sh["bindings"] = [b for b in sh.get("bindings", []) if str(b.get("uid")) != str(uid)]
                        save(force=True)
                    log("warn", "解除单人绑定", "设备 %s" % sh["deviceName"], team=sh["code"])
                    return self.ok({"ok": True, "removed": before - len(sh["bindings"])})
                if method == "POST" and sub == "perms":
                    uid = str(body.get("uid", ""))
                    b = binding_of(sh, uid)
                    if not b:
                        return self.err("该用户未绑定此设备", 404)
                    perms = body.get("perms") or {}
                    with LOCK:
                        b["perms"] = {k: bool(perms.get(k, b["perms"].get(k, False))) for k in PERM_KEYS}
                        save(force=True)
                    return self.ok({"ok": True, "perms": b["perms"]})
                return self.err("未知操作", 404)

            # ---- 分享落地（公开读 / 登录后凭密码绑定）----
            if path.startswith("/api/share/"):
                rest = path[len("/api/share/"):]
                token = rest.split("/")[0]
                sub = rest[len(token) + 1:] if "/" in rest else ""
                sh = next((x for x in DATA["shares"] if x["token"] == token), None)
                if not sh or not sh.get("active", True):
                    return self.err("分享链接已失效", 404)
                if method == "GET" and sub == "":
                    u2 = getattr(self, "user", None)
                    b = binding_of(sh, u2["uid"]) if u2 else None
                    return self.ok({"ok": True, "share": {
                        "deviceName": sh["deviceName"], "ownerName": sh.get("ownerName", ""),
                        "createdAt": sh["createdAt"], "note": sh.get("note", ""),
                        "bound": bool(b), "loggedIn": bool(u2),
                        "perms": b.get("perms", PERM_DEFAULT) if b else None}})
                if method == "POST" and sub == "bind":
                    u2 = getattr(self, "user", None)
                    if not u2:
                        return self.ok({"ok": False, "error": "请先登录新启年账号"}, 401)
                    if str(sh["ownerUid"]) == str(u2["uid"]):
                        return self.err("这是你自己的设备，无需绑定")
                    if binding_of(sh, u2["uid"]):
                        return self.ok({"ok": True, "alreadyBound": True})
                    if sh.get("lockUntil", 0) > time.time():
                        return self.err("密码错误次数过多，请 %d 分钟后再试"
                                        % int((sh["lockUntil"] - time.time()) / 60 + 1))
                    pwd = str(body.get("password", ""))
                    if not share_verify(sh, pwd):
                        with LOCK:
                            sh["fails"] = int(sh.get("fails", 0)) + 1
                            if sh["fails"] >= 5:
                                sh["lockUntil"] = time.time() + 600
                                sh["fails"] = 0
                                save(force=True)
                                return self.err("密码错误次数过多，已锁定 10 分钟")
                            save()
                        return self.err("分享密码不正确（第 %d/5 次）" % sh["fails"])
                    with LOCK:
                        sh.setdefault("bindings", []).append({
                            "uid": str(u2["uid"]), "username": u2["username"], "nickname": u2["nickname"],
                            "email": u2.get("email", ""), "avatar": u2.get("avatar", ""),
                            "boundAt": now(), "perms": dict(PERM_DEFAULT)})
                        sh["fails"] = 0
                        save(force=True)
                    log("info", "分享绑定", "%s -> %s" % (u2["nickname"], sh["deviceName"]), team=sh["code"])
                    return self.ok({"ok": True, "perms": dict(PERM_DEFAULT)})
                return self.err("未知操作", 404)

            # ---- 后台管理（/admin，仅管理员；用户端无入口）----
            if path.startswith("/api/admin/"):
                if not (self.user and self.user["is_admin"]):
                    return self.err("页面不存在", 404)
                act = path[len("/api/admin/"):]
                if method == "GET" and act == "overview":
                    with LOCK:
                        spaces_out, tot_dev, tot_on, tot_view, tot_ctl = [], 0, 0, 0, 0
                        for sp in DATA["spaces"]:
                            code = sp["code"]
                            devs = []
                            for m in sp["members"]:
                                key = (code, m["deviceId"])
                                tot_dev += 1
                                on = member_online(code, m)
                                if on:
                                    tot_on += 1
                                ses = SESSIONS.get(key)
                                kind = ses.get("kind") if ses else ""
                                if kind == "view":
                                    tot_view += 1
                                elif kind == "control":
                                    tot_ctl += 1
                                f = FRAMES.get(key) or {}
                                bh = [dict(b) for sh in DATA["shares"] if sh["code"] == code
                                      and sh["deviceId"] == m["deviceId"] and sh.get("active", True)
                                      for b in sh.get("bindings", [])]
                                devs.append({
                                    "deviceId": m["deviceId"], "deviceName": m["deviceName"],
                                    "online": on, "lastSeen": m["lastSeen"], "ip": m.get("ip", ""),
                                    "res": ("%s×%s" % (f.get("sw"), f.get("sh"))) if f.get("sw") else "",
                                    "viewing": view_active(code, m["deviceId"]),
                                    "session": ({"kind": kind, "name": ses.get("name", ""),
                                                 "uid": ses.get("uid", ""), "age": int(time.time() - ses.get("ts", 0))}
                                                if ses else None),
                                    "suspended": SUSPEND.get(key, 0) > time.time(),
                                    "bindings": len(bh),
                                })
                            spaces_out.append({
                                "code": code, "ownerUid": sp.get("ownerUid"), "ownerName": sp.get("ownerName", ""),
                                "ownerEmail": sp.get("ownerEmail", ""), "createdAt": sp.get("createdAt", ""),
                                "devices": devs, "deviceCount": len(devs),
                                "online": len([d for d in devs if d["online"]]),
                                "pending": len([r for r in sp["requests"] if r.get("status") == "pending"]),
                            })
                        shares = [{
                            "id": sh["id"], "deviceName": sh["deviceName"], "ownerName": sh.get("ownerName", ""),
                            "code": sh["code"], "deviceId": sh["deviceId"], "active": sh.get("active", True),
                            "createdAt": sh["createdAt"], "bindings": len(sh.get("bindings", [])),
                        } for sh in DATA["shares"]]
                        return self.ok({"ok": True,
                                        "stats": {"users": len(spaces_out), "devices": tot_dev, "online": tot_on,
                                                  "viewing": tot_view, "controlling": tot_ctl,
                                                  "shares": len([x for x in shares if x["active"]])},
                                        "spaces": spaces_out, "shares": shares})
                if method == "POST" and act == "stop":
                    code = str(body.get("code", "")).upper()
                    did = str(body.get("deviceId", ""))
                    key = (code, did)
                    with LOCK:
                        VIEW_PULLS.pop(key, None)
                        SESSIONS.pop(key, None)
                        SUSPEND[key] = time.time() + 600
                        save(force=True)
                    log("warn", "后台终止操作", "设备 %s 暂停 10 分钟" % did, team=code, device=did)
                    return self.ok({"ok": True})
                if method == "POST" and act == "resume":
                    code = str(body.get("code", "")).upper()
                    did = str(body.get("deviceId", ""))
                    with LOCK:
                        SUSPEND.pop((code, did), None)
                        save(force=True)
                    log("info", "后台恢复访问", "设备 %s" % did, team=code, device=did)
                    return self.ok({"ok": True})
                if method == "POST" and act == "kick":
                    # 撤销该设备所有分享绑定（保留分享本身）
                    code = str(body.get("code", "")).upper()
                    did = str(body.get("deviceId", ""))
                    n = 0
                    with LOCK:
                        for sh in DATA["shares"]:
                            if sh["code"] == code and sh["deviceId"] == did:
                                n += len(sh.get("bindings", []))
                                sh["bindings"] = []
                        save(force=True)
                    return self.ok({"ok": True, "unbound": n})
                return self.err("未知接口", 404)

            if path == "/api/settings" and method == "GET":
                return self.ok({"ok": True, **DATA["settings"]})
            if path == "/api/settings" and method == "PUT":
                if not (self.user and self.user["is_admin"]):
                    return self.err("仅管理员可修改", 403)
                with LOCK:
                    for k in ("serverName", "maxLogs"):
                        if k in body:
                            v = body[k]
                            if k == "maxLogs":
                                try:
                                    v = max(100, min(int(v), 20000))
                                except (TypeError, ValueError):
                                    continue
                            else:
                                if not isinstance(v, str):
                                    continue
                                v = v.strip()[:64] or DATA["settings"][k]
                            DATA["settings"][k] = v
                    save()
                return self.ok({"ok": True})

            if path == "/api/activity" and method == "GET":
                try:
                    limit = max(1, min(int(query.get("limit", ["200"])[0]), 2000))
                    offset = max(0, int(query.get("offset", ["0"])[0]))
                except ValueError:
                    limit, offset = 200, 0
                u2 = getattr(self, "user", None)
                if u2 and not u2["is_admin"]:
                    sp = ensure_space(u2)
                    mine = [x for x in DATA["logs"] if x.get("team") in ("", sp["code"])]
                    return self.ok({"ok": True, "logs": mine[offset:offset + limit]})
                return self.ok({"ok": True, "logs": DATA["logs"][offset:offset + limit]})

            if path == "/api/clearlogs" and method == "POST":
                if not (self.user and self.user["is_admin"]):
                    return self.err("仅管理员可操作", 403)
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
                    team = next((t for t in DATA["spaces"] if t["code"] == code), None)
                    member = next((m for m in team["members"] if m.get("token") == token and token), None) if team else None
                    if not member:
                        return self.ok({"ok": False, "commands": []})
                    dev = member["deviceId"]
                    # 鼠标/键盘事件只在那一下有意义：设备离线时积压的旧事件
                    # 在它重新上线后迟到，只会在屏幕上多动一下鼠标。按文档
                    # 约定的 10 分钟过期，过期的一律不再投递。
                    stale = time.time() - 600
                    expired = [c for c in DATA["commands"]
                                if c.get("ephemeral")
                                and _legacy_last_seen_ts({"lastSeen": c.get("createdAt", "")}) < stale]
                    if expired:
                        gone = {id(c) for c in expired}
                        DATA["commands"] = [c for c in DATA["commands"] if id(c) not in gone]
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
                    team = next((t for t in DATA["spaces"] if t["code"] == code), None)
                    member = next((m for m in team["members"] if m.get("token") == token and token), None) if team else None
                    cmd = next((c for c in DATA["commands"] if c["id"] == cid), None)
                    # 回执只能落在自己空间里、且确实投递给了这台设备的命令上
                    if not team or not member or not cmd or cmd.get("teamCode") != code \
                            or member["deviceId"] not in cmd.get("deliveredTo", []):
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
        except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
            self.close_connection = True       # 客户端中途断开：不是服务端故障
        except Exception:
            # 异常详情只进服务端日志；回给客户端的是固定文案，免得把
            # 路径、字段名、内部状态顺着报错信息泄出去。
            traceback.print_exc()
            try:
                return self.err("服务端内部错误", 500)
            except Exception:
                self.close_connection = True

    # ---- 空间 / 设备路由（路径沿用 /api/teams/{code}，客户端无需改动）----
    def team_route(self, method, code, action, body, query):
        # 路由内部全程持有全局锁以保证读写一致，但响应不能在锁内发出去：
        # 攒在这里，锁放开后再写 socket。
        staged = []
        self._stage = staged
        try:
            with LOCK:
                return self._team_route(method, code, action, body, query)
        except Exception:
            staged.clear()
            raise
        finally:
            self._stage = None
            for item in staged:
                self._send_now(*item)

    def _team_route(self, method, code, action, body, query):
        with LOCK:
            team = space_by_code(code)
            if not team:
                return self.err("绑定码无效或空间不存在", 404)
            u = getattr(self, "user", None)

            # 详情（仅空间主人 / 管理员）
            if method == "GET" and action == "":
                if not is_owner(u, team):
                    return self.err("无权查看该空间", 403)
                policy = get_policy(code)
                policies = {m["deviceId"]: get_policy(code, m["deviceId"]) for m in team["members"]}
                cmds = [c for c in DATA["commands"] if c["teamCode"] == code
                        and not c.get("ephemeral")][:200]
                return self.ok({
                    "ok": True, "code": team["code"], "name": team.get("ownerName", ""), "createdAt": team["createdAt"],
                    "requests": [{"id": r["id"], "deviceId": r["deviceId"], "deviceName": r["deviceName"],
                                  "verificationCode": r["verificationCode"], "createdAt": r["createdAt"],
                                  "status": r["status"]} for r in team["requests"]],
                    "members": [{"deviceId": m["deviceId"], "deviceName": m["deviceName"],
                                 "joinedAt": m["joinedAt"], "lastSeen": m["lastSeen"],
                                 "status": "在线" if member_online(code, m) else "离线", "ip": m.get("ip", ""),
                                 "online": member_online(code, m),
                                 "viewing": view_active(code, m["deviceId"])}
                                for m in team["members"]],
                    "commands": cmds,
                    "policy": policy, "policies": policies,
                })

            # 删除空间（本人空间）
            if method == "DELETE" and action == "":
                if not is_owner(u, team):
                    return self.err("无权删除该空间", 403)
                DATA["spaces"].remove(team)
                DATA["policies"].pop(code, None)
                for k in [k for k in DATA["policies"] if k.startswith(code + ":")]:
                    DATA["policies"].pop(k, None)
                DATA["commands"] = [c for c in DATA["commands"] if c["teamCode"] != code]
                # 同步清理远控帧/观看会话，避免内存滞留
                for k in [k for k in FRAMES if k[0] == code]:
                    FRAMES.pop(k, None)
                for k in [k for k in STREAMS if k[0] == code]:
                    STREAMS.pop(k, None)
                for k in [k for k in H264 if k[0] == code]:
                    H264.pop(k, None)
                for k in [k for k in VIEW_CONNS if k[0] == code]:
                    VIEW_CONNS.pop(k, None)
                for k in [k for k in VIEW_PULLS if k[0] == code]:
                    VIEW_PULLS.pop(k, None)
                save(force=True)
                log("warn", "删除空间", "%s (%s)" % (team.get("ownerName",""), code), team=code)
                return self.ok({"ok": True})

            # 直接绑定：绑定码 + 账号级 6 位验证码，验证通过立即加入，不再进入审核队列
            if method == "POST" and action == "join":
                device_id = str(body.get("deviceId", "")).strip()[:64]
                device_name = str(body.get("deviceName", "")).strip()[:64]
                if not device_id or not device_name:
                    return self.err("设备信息不完整")
                pin = str(body.get("pin") or body.get("verifyCode") or body.get("bindingPin") or "").strip()
                if not pin:
                    return self.err("缺少绑定验证码；请填写控制台「我的设备」页显示的 6 位验证码")
                # 防爆破：同一来源连错 5 次锁 10 分钟；换 IP 也绕不过每空间的
                # 全局上限。绑定码外泄时，攻击者不能再把 6 位数字试个遍。
                ip = request_ip(self)
                locked_until = _join_locked_until(code, ip)
                if locked_until > time.time():
                    return self.err("绑定尝试次数过多，请 %d 分钟后再试"
                                    % int((locked_until - time.time()) / 60 + 1), 403)
                expected = ensure_bind_pin(team)
                ok_pin = len(pin) == 6 and pin.isdigit()
                if not ok_pin or not hmac.compare_digest(pin.encode("utf-8"), expected.encode("utf-8")):
                    left = min(_join_bump(JOIN_FAILS, (code, ip), JOIN_MAX_FAILS),
                               _join_bump(JOIN_FAILS, (code, ""), JOIN_CODE_MAX_FAILS))
                    save()
                    if left <= 0:
                        return self.err("绑定尝试次数过多，请 10 分钟后再试", 403)
                    return self.err("绑定验证码不正确（还可尝试 %d 次）" % left, 403)
                JOIN_FAILS.pop((code, ip), None)
                token = new_id()
                old = next((x for x in team["members"] if x["deviceId"] == device_id), None)
                if old:
                    # 重装/重新绑定：旧凭证立即失效，换发新 token
                    old.update({"deviceName": device_name, "token": token, "joinedAt": old.get("joinedAt", now()),
                                "lastSeen": hm(), "lastSeenTs": time.time(), "statusText": "在线",
                                "ip": request_ip(self)})
                else:
                    team["members"].append({
                        "deviceId": device_id, "deviceName": device_name,
                        "token": token, "joinedAt": now(), "lastSeen": hm(), "lastSeenTs": time.time(),
                        "statusText": "在线", "ip": request_ip(self),
                    })
                # 清掉这台设备遗留的加入申请；退出申请保留
                team["requests"] = [r for r in team["requests"]
                                    if not (r.get("deviceId") == device_id and r.get("type", "join") != "leave")]
                save(force=True)
                log("info", "设备直接绑定", "%s" % device_name, team=code, device=device_name)
                return self.ok({"ok": True, "token": token, "deviceId": device_id,
                                "team": team.get("ownerName", ""), "direct": True})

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
                return self.ok({"ok": True, "token": token, "deviceId": req["deviceId"], "team": team.get("ownerName", "")})

            # 拒绝 / 移除 / 离开
            if method == "POST" and action == "reject":
                if not is_owner(u, team):
                    return self.err("无权操作", 403)
                rid = str(body.get("requestId", ""))
                req = next((r for r in team["requests"] if r["id"] == rid), None)
                if req:
                    req["status"] = "rejected"
                    save()
                    log("warn", "拒绝加入", req["deviceName"], team=code)
                return self.ok({"ok": True})
            if method == "POST" and action == "remove":
                if not is_owner(u, team):
                    return self.err("无权操作", 403)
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
                       "ip": request_ip(self)}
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
                FRAMES.pop((code, m["deviceId"]), None)
                STREAMS.pop((code, m["deviceId"]), None)
                H264.pop((code, m["deviceId"]), None)
                VIEW_CONNS.pop((code, m["deviceId"]), None)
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
                got_ip = request_ip(self)
                # 反代/本机探测偶尔给 127.0.0.1；不要用它覆盖已经记录到的公网 IP
                old_ip = str(m.get("ip", "") or "")
                if got_ip and (got_ip != "127.0.0.1" and got_ip != "::1"
                               or not old_ip or old_ip.startswith("127.") or old_ip == "::1"):
                    m["ip"] = got_ip
                # 上报被禁用的功能/软件状态（若有）
                if "disabledApplied" in body:
                    m["disabledApplied"] = body["disabledApplied"]
                save()
                # view=True 表示管理端正在观看此设备的屏幕（客户端应上传实时流）
                return self.ok({"ok": True, "view": view_active(code, m["deviceId"]),
                                "stream": stream_policy(code, m["deviceId"])})

            # ---- 远程桌面 ----
            # 客户端上传截屏帧（成员 token）
            if method == "POST" and action == "frame":
                token = str(body.get("token", ""))
                m = next((m for m in team["members"] if m.get("token") == token and token), None)
                if not m:
                    return self.ok({"ok": False, "error": "成员凭证已失效"})
                pol = get_policy(code, m["deviceId"])
                if not pol.get("allowView", True):
                    return self.ok({"ok": False, "error": "策略禁止观看"})
                img = str(body.get("img", ""))
                if len(img) > MAX_FRAME_BYTES:
                    return self.err("帧过大")
                try:
                    raw = base64.b64decode(img, validate=False)
                except Exception:
                    return self.err("帧数据无效", 400)
                stream_put(code, m["deviceId"], raw,
                           body.get("sw", 0), body.get("sh", 0), body.get("w", 0), body.get("h", 0))
                return self.ok({"ok": True, "view": view_active(code, m["deviceId"]), "seq": STREAMS[(code, m["deviceId"])]["seq"]})

            # 管理端拉取最新帧（action 形如 "frame/{deviceId}"）
            if method == "GET" and action.startswith("frame/"):
                did = action[len("frame/"):]
                if not can_use(u, code, did, "view"):
                    return self.err("无权观看该设备", 403)
                if u:
                    old = SESSIONS.get((code, did)) or {}
                    SESSIONS[(code, did)] = {
                        "kind": "control" if old.get("kind") == "control" and time.time() - old.get("ts", 0) < 30 else "view",
                        "uid": u["uid"], "name": u["nickname"] or u["username"], "ts": time.time()}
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
                    raw = f.get("raw") or (base64.b64decode(f["img"]) if f["img"] else b"")
                return self._send(200, raw, "image/jpeg", extra={
                    "X-Frame-W": str(f.get("w", 0)), "X-Frame-H": str(f.get("h", 0)),
                    "X-Screen-W": str(f.get("sw", 0)), "X-Screen-H": str(f.get("sh", 0)),
                    "X-Frame-Ts": str(int(f.get("ts", 0))),
                })

            # ---- 策略 ----
            if method == "GET" and action == "policy":
                # 需要成员 token：仅知道集控码不应能读到任何策略/远程配置
                token = (query.get("token", [""])[0] or "").strip()
                mem = next((m for m in team["members"] if m.get("token") == token), None)
                if not token or not mem:
                    return self.ok({"ok": False, "error": "成员凭证已失效"}, 401)
                pol = get_policy(code, mem["deviceId"])
                cfg = dict(pol.get("clientConfig") or {})
                cfg["stream"] = stream_policy(code, mem["deviceId"])
                pol["clientConfig"] = cfg
                return self.ok({"ok": True, "policy": pol, "stream": stream_policy(code, mem["deviceId"])})
            if method == "PUT" and action == "policy" or (method == "POST" and action == "policy"):
                did = str(body.get("deviceId", "") or "")
                if not did:
                    return self.err("请指定设备", 400)
                ok_perm = is_owner(u, team) or any(
                    sh.get("active", True) and sh["code"] == code and sh["deviceId"] == did and
                    (binding_of(sh, u["uid"]) or {}).get("perms", {}).get("policy")
                    for sh in DATA["shares"])
                if not ok_perm:
                    return self.err("无权修改该设备策略", 403)
                if not any(m.get("deviceId") == did for m in team["members"]):
                    return self.err("设备不存在", 404)
                pol = get_policy(code, did)
                patch = sanitize_policy_patch(body)
                if not patch:
                    return self.err("没有可更新的策略字段", 400)
                pol.update(patch)
                pol["updatedAt"] = now()
                DATA["policies"][pol_key(code, did)] = pol
                save()
                log("info", "更新设备策略",
                    "设备=%s 禁用功能=%d 禁用软件=%d" % (did, len(pol.get("disabledFeatures", [])), len(pol.get("blockedApps", []))),
                    team=code, device=did)
                return self.ok({"ok": True, "policy": pol})

            # ---- 下发命令 ----
            if method == "POST" and action == "commands":
                ctype = str(body.get("type", "message"))
                target0 = str(body.get("deviceId", "") or "")
                if not is_owner(u, team):
                    need = "control" if ctype in ("mouse", "key") else "command"
                    if not target0 or target0 == "all" or not can_use(u, code, target0, need):
                        return self.err("无权向该设备下发命令", 403)
                if u and target0 and target0 != "all" and ctype in ("mouse", "key"):
                    SESSIONS[(code, target0)] = {"kind": "control",
                        "uid": u["uid"], "name": u["nickname"] or u["username"], "ts": time.time()}
                text = str(body.get("text", "")).strip()[:4000]
                target = str(body.get("deviceId", "") or "all")[:64]
                payload = body.get("payload", {}) or {}
                if not isinstance(payload, dict):
                    payload = {}
                try:
                    if len(json.dumps(payload, ensure_ascii=False)) > 64 * 1024:
                        return self.err("命令附带数据过大", 413)
                except (TypeError, ValueError):
                    return self.err("命令附带数据无效", 400)
                if ctype not in COMMAND_TYPES:
                    return self.err("不支持的命令类型", 400)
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
                if not is_owner(u, team):
                    return self.err("无权操作", 403)
                cid = action[len("commands/"):]
                DATA["commands"] = [c for c in DATA["commands"] if not (c["teamCode"] == code and c["id"] == cid)]
                save()
                return self.ok({"ok": True})

            return self.err("未知操作", 404)

    def _sso_gate(self, path, raw_query):
        """控制台守卫：未登录跳新启年 SSO；每个登录用户都有自己的个人空间。"""
        u = sso_identity(self)
        if not u:
            nxt = path + ("?" + raw_query if raw_query else "")
            self.send_response(302)
            self.send_header("Location", sso_login_url_for(self, nxt))
            self.send_header("Content-Length", "0")
            self.end_headers()
            return
        if path == "/web/index.html" or path == "/web/":
            ensure_space(u)
        return self.serve_static(WEB_DIR, path[len("/web/"):], NOINDEX)

    def _proxy_sso(self, path, method="GET"):
        """把个人中心相关请求转发给新启年 SSO（透传浏览器的 auth_token Cookie）。"""
        n = int(self.headers.get("Content-Length") or 0)
        body = self.rfile.read(n) if (n and method != "GET") else None
        headers = {
            "Cookie": self.headers.get("Cookie", ""),
            "Accept": "application/json",
            "X-Forwarded-For": (self.headers.get("X-Forwarded-For") or self.client_address[0]),
            "User-Agent": self.headers.get("User-Agent") or "sevenep-proxy",
            "Origin": SSO_BASE,
            "Referer": SSO_BASE + "/profile",
        }
        ctype = self.headers.get("Content-Type")
        if ctype:
            headers["Content-Type"] = ctype
        req = urllib.request.Request(SSO_BASE + path, data=body, headers=headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=25) as r:
                self._send(r.status, r.read(), r.headers.get("Content-Type", "application/json; charset=utf-8"))
        except urllib.error.HTTPError as e:
            self._send(e.code, e.read(), e.headers.get("Content-Type", "application/json; charset=utf-8"))
        except Exception as e:
            self.ok({"code": 502, "message": "SSO 转发失败: %s" % e}, 502)

    def serve_static(self, directory, relative, extra=None):
        relative = unquote(relative)
        if "\\" in relative or "\x00" in relative:
            return self.err("文件不存在", 404)
        root = os.path.realpath(directory)
        full = os.path.realpath(os.path.join(root, relative))
        if not full.startswith(root + os.sep) and full != root:
            return self.err("文件不存在", 404)
        if os.path.isdir(full):
            if relative and not self.path.split("?", 1)[0].endswith("/"):
                parsed = urlparse(self.path)
                self.send_response(302)
                self.send_header("Location", "/" + parsed.path.lstrip("/") + "/" + ("?" + parsed.query if parsed.query else ""))
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            full = os.path.join(full, "index.html")
        elif not os.path.splitext(full)[1] and os.path.isfile(full + ".html"):
            full += ".html"
        ext = os.path.splitext(full)[1].lower()
        if ext not in (".html", ".css", ".js", ".svg", ".png", ".ico", ".txt", ".xml", ".webmanifest") or not os.path.isfile(full):
            return self.err("文件不存在", 404)
        ctype = guess_type(full)
        try:
            entry = static_entry(full, ctype)
        except Exception as e:
            traceback.print_exc()
            return self.err("文件读取失败", 500)
        # 控制台（带 extra 的页面）是登录后才可见的内容：HTML 一律不缓存；
        # 它引用的 js/图片是带版本号引用的静态资源，可以短缓存。
        # 官网是公开内容：HTML 每次带 ETag 协商（没变就回 304，一个字节正文
        # 都不传），其余资源缓存 5 分钟。原来所有响应都是 no-store，官网每翻
        # 一页都要把整套样式脚本重新下载一遍。
        private = bool(extra)
        is_html = ctype.startswith("text/html")
        if is_html:
            cache = "no-store" if private else "public, max-age=0, must-revalidate"
        else:
            cache = ("private" if private else "public") + ", max-age=300"
        etag = entry["etag"]
        wanted = [t.strip() for t in (self.headers.get("If-None-Match") or "").split(",")]
        headers = {"Cache-Control": cache, "ETag": etag,
                   "Last-Modified": self.date_time_string(entry["mtime"] // 10 ** 9)}
        body = entry["raw"]
        if entry["gz"] is not None and "gzip" in (self.headers.get("Accept-Encoding") or "").lower():
            body = entry["gz"]
            headers["Content-Encoding"] = "gzip"
            headers["Vary"] = "Accept-Encoding"
        if private:
            headers.update(extra)
        if wanted and (etag in wanted or "*" in wanted):
            self.send_response(304)
            for k, v in headers.items():
                if k != "Content-Encoding":
                    self.send_header(k, v)
            self.end_headers()
            return
        return self._send(200, body, ctype, extra=headers)


STATIC_TYPES = ("text/", "application/json", "application/javascript", "image/svg+xml",
                "application/manifest+json")
STATIC_CACHE = {}                         # full path -> {mtime, size, raw, gz, etag}
STATIC_CACHE_MAX_ENTRIES = 384
STATIC_CACHE_MAX_BYTES = 4 * 1024 * 1024
_STATIC_CACHE_LOCK = threading.Lock()


def static_entry(full, ctype):
    """读取一个静态文件并缓存（原文 + gzip）。键是路径，命中前核对 mtime 与
    大小，文件一改缓存自动失效。"""
    st = os.stat(full)
    with _STATIC_CACHE_LOCK:
        ent = STATIC_CACHE.get(full)
        if ent and ent["mtime"] == st.st_mtime_ns and ent["size"] == st.st_size:
            return ent
    with open(full, "rb") as f:
        data = f.read()
    ent = {"mtime": st.st_mtime_ns, "size": st.st_size, "raw": data, "gz": None,
           "etag": '"%x-%x"' % (st.st_mtime_ns, st.st_size)}
    if (any(ctype.startswith(t) for t in STATIC_TYPES) and 1024 <= len(data) <= STATIC_CACHE_MAX_BYTES):
        ent["gz"] = gzip.compress(data, compresslevel=6)
    with _STATIC_CACHE_LOCK:
        if len(STATIC_CACHE) >= STATIC_CACHE_MAX_ENTRIES:
            for k in list(STATIC_CACHE)[:32]:      # 字典按插入序，先清最早进来的
                STATIC_CACHE.pop(k, None)
        STATIC_CACHE[full] = ent
    return ent


def guess_type(name):
    ext = os.path.splitext(name)[1].lower()
    return {
        ".html": "text/html; charset=utf-8", ".css": "text/css; charset=utf-8",
        ".js": "application/javascript; charset=utf-8", ".json": "application/json; charset=utf-8",
        ".txt": "text/plain; charset=utf-8", ".xml": "application/xml; charset=utf-8", ".svg": "image/svg+xml", ".png": "image/png", ".ico": "image/x-icon", ".webmanifest": "application/manifest+json",
    }.get(ext, "application/octet-stream")


def main():
    ap = argparse.ArgumentParser(description="SevenEndpoint 集控云端服务端")
    ap.add_argument("--host", default=os.environ.get("HOST", "0.0.0.0"), help="监听地址")
    ap.add_argument("--port", type=int, default=int(os.environ.get("PORT", "29531")), help="端口")
    args = ap.parse_args()

    srv = ThreadingHTTPServer((args.host, args.port), Handler)
    srv.daemon_threads = True
    # 后台落盘线程：把节流期间标脏的数据周期性写盘 + 清理内存表
    flusher = threading.Thread(target=_flush_loop, daemon=True)
    flusher.start()
    import atexit
    atexit.register(lambda: _save_state["dirty"] and save(force=True))
    print("=" * 56)
    print("  SevenEndpoint 集控云端服务端 v1.5.0（个人空间 · 新启年 SSO）")
    print("=" * 56)
    if not SSO_JWT_SECRET:
        print("!" * 56)
        print("  [警告] 未设置环境变量 SEVEN_SSO_SECRET，无法校验登录凭证，")
        print("         所有账号请求都会被当作未登录。请设置成与 SSO 站点相同的签名密钥后重启。")
        print("!" * 56)
    print("  官网:     http://127.0.0.1:%d/" % args.port)
    print("  控制台:   http://127.0.0.1:%d/web/  (新启年 SSO 登录，所有用户可用)" % args.port)
    print("  管理后台: http://127.0.0.1:%d/admin  (仅管理员，路径访问)" % args.port)
    print("  健康检查: http://127.0.0.1:%d/api/health" % args.port)
    print("  数据文件: %s" % DATA_FILE)
    print("  按 Ctrl+C 停止")
    print("=" * 56)

    def _stop(signum, frame):
        # systemd / supervisor 停服务发的是 SIGTERM：默认处理是直接杀进程，
        # atexit 不会执行，节流窗口里（最长约 4.5 秒）没落盘的数据就丢了。
        try:
            save(force=True)
        except Exception:
            pass
        raise KeyboardInterrupt

    try:
        signal.signal(signal.SIGTERM, _stop)
    except (ValueError, AttributeError, OSError):
        pass   # 非主线程启动 / 平台不支持：保持默认行为
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        print("\n服务端已停止")
        srv.shutdown()


if __name__ == "__main__":
    main()

