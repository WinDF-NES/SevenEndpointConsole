# -*- coding: utf-8 -*-
"""Remote-control E2E against the real EXE.

Pushes `mouse` (move) and `refreshpolicy` commands from the owner side and
checks the app actually moved the pointer to the requested spot — the same
code path the web console drives through /api/teams/<code>/commands.

The pointer is restored to where it was before the test.
"""
import base64, ctypes, hashlib, hmac, json, os, shutil, subprocess, sys, time
import ctypes.wintypes as wt
import urllib.error
import urllib.request

PROJ = r"F:\图恒宇の数字生命\550C备份\WorkBuddy\2026-10-23-20-30-27\SevenEndpointConsole"
ROOT = os.path.join(PROJ, "fleet-server")
EXE = os.path.join(PROJ, "bin", "x64", "Release", "net8.0-windows10.0.19041.0", "win-x64", "SevenEndpointConsole.exe")
TMP = os.path.join(os.environ["TEMP"], "fleet_remote_e2e")
SETTINGS = os.path.join(os.environ["LOCALAPPDATA"], "SevenEndpoint", "settings.json")
LOG = os.path.join(os.environ["LOCALAPPDATA"], "SevenEndpoint", "debug-log.txt")
PORT = 29704
BASE = "http://127.0.0.1:%d" % PORT
# 只打本脚本自己起的本地临时服务端：签名密钥每次运行随机生成，
# 通过环境变量 SEVEN_SSO_SECRET 交给临时服务端。真实密钥不得写进源码。
import secrets
SECRET = secrets.token_hex(32)

user32 = ctypes.windll.user32
passed, failed = [], []


def b64u(raw):
    return base64.urlsafe_b64encode(raw).decode().rstrip("=")


def sso_cookie(uid, nickname):
    head = b64u(json.dumps({"alg": "HS256", "typ": "JWT"}, separators=(",", ":")).encode())
    body = b64u(json.dumps({"uid": uid, "username": nickname, "nickname": nickname, "email": "",
                            "is_admin": False, "exp": int(time.time()) + 3600},
                           separators=(",", ":")).encode())
    sig = b64u(hmac.new(SECRET.encode(), (head + "." + body).encode(), hashlib.sha256).digest())
    return "auth_token=" + head + "." + body + "." + sig


def check(name, cond, extra=""):
    (passed if cond else failed).append(name)
    print(("PASS  " if cond else "FAIL  ") + name + (("  -- " + str(extra)) if (extra and not cond) else ""))


def req(method, path, body=None, cookie=None):
    data = json.dumps(body).encode() if body is not None else None
    h = {"Content-Type": "application/json"}
    if cookie:
        h["Cookie"] = cookie
    r = urllib.request.Request(BASE + path, data=data, headers=h, method=method)
    try:
        with urllib.request.urlopen(r, timeout=10) as res:
            return res.status, json.loads(res.read())
    except urllib.error.HTTPError as e:
        try:
            return e.code, json.loads(e.read())
        except Exception:
            return e.code, {}


def cursor():
    pt = wt.POINT()
    user32.GetCursorPos(ctypes.byref(pt))
    return pt.x, pt.y


def primary_size():
    return user32.GetSystemMetrics(0), user32.GetSystemMetrics(1)


def tail_log():
    try:
        with open(LOG, "r", encoding="utf-8", errors="replace") as f:
            return f.read()
    except Exception:
        return ""


def wait_log(needle, timeout):
    deadline = time.time() + timeout
    while time.time() < deadline:
        if needle in tail_log():
            return True
        time.sleep(0.3)
    return False


proc = server = None
orig_settings = None
orig_cursor = None

try:
    orig_cursor = cursor()
    orig_settings = open(SETTINGS, "rb").read()
    settings = json.loads(orig_settings.decode("utf-8"))
    DEVICE = settings.get("FleetDeviceId") or "e2e-real-client"

    shutil.rmtree(TMP, ignore_errors=True)
    os.makedirs(TMP)
    shutil.copy(os.path.join(ROOT, "server.py"), TMP)
    for sub in ("web", "site"):
        shutil.copytree(os.path.join(ROOT, sub), os.path.join(TMP, sub))
    server = subprocess.Popen([sys.executable, os.path.join(TMP, "server.py"), "--port", str(PORT)],
                              cwd=TMP, env=dict(os.environ, SEVEN_SSO_SECRET=SECRET), stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(1.4)

    OWNER = sso_cookie("u-owner-rc", "站长")
    st, d = req("GET", "/api/my", cookie=OWNER)
    CODE, PIN = d["space"]["code"], d["space"]["bindPin"]
    st, d = req("POST", "/api/teams/%s/join" % CODE,
                {"deviceId": DEVICE, "deviceName": "E2E 远控", "pin": PIN})
    TOK = d.get("token", "")
    check("device registered", bool(TOK), d)

    settings.update({"FleetTeamCode": CODE, "FleetTeamName": "E2E 远控", "FleetToken": TOK,
                     "FleetEnabled": True, "FleetStatus": "在线", "DebugMode": True,
                     "FleetLeaveRequestId": ""})
    with open(SETTINGS, "w", encoding="utf-8") as f:
        json.dump(settings, f, ensure_ascii=False)
    try:
        os.remove(LOG)
    except Exception:
        pass

    proc = subprocess.Popen([EXE], env=dict(os.environ, SEVENENDPOINT_FLEET_URL=BASE),
                            cwd=os.path.dirname(EXE))
    check("app joined the local space", wait_log("fleet.policy.tick: joined code=%s" % CODE, 60),
          tail_log()[-300:])

    # ---- mouse move -------------------------------------------------------
    st, d = req("POST", "/api/teams/%s/commands" % CODE,
                {"type": "mouse", "deviceId": DEVICE,
                 "payload": {"action": "move", "x": 0.25, "y": 0.25}}, cookie=OWNER)
    check("owner sends mouse move", d.get("ok"), d)
    check("app executes the mouse command", wait_log("fleet.policy.exec: type=mouse", 20),
          tail_log()[-300:])
    time.sleep(0.6)
    sw, sh = primary_size()
    cx, cy = cursor()
    ex, ey = int(0.25 * sw), int(0.25 * sh)
    check("pointer really moved", abs(cx - ex) <= 3 and abs(cy - ey) <= 3,
          "want (%d,%d) got (%d,%d) screen %dx%d" % (ex, ey, cx, cy, sw, sh))

    # ---- refreshpolicy ----------------------------------------------------
    st, d = req("POST", "/api/teams/%s/commands" % CODE,
                {"type": "refreshpolicy", "deviceId": DEVICE, "text": ""}, cookie=OWNER)
    check("owner sends refreshpolicy", d.get("ok"), d)
    check("app executes refreshpolicy", wait_log("fleet.policy.exec: type=refreshpolicy", 20),
          tail_log()[-300:])
    time.sleep(1.2)
    st, d = req("GET", "/api/commands?code=%s&token=%s" % (CODE, TOK))
    check("both commands consumed", not (d.get("commands") or []), d)

finally:
    if proc is not None:
        try:
            proc.terminate(); proc.wait(10)
        except Exception:
            try: proc.kill()
            except Exception: pass
    if server is not None:
        server.terminate()
        try: server.wait(5)
        except Exception: server.kill()
    if orig_settings is not None:
        with open(SETTINGS, "wb") as f:
            f.write(orig_settings)
        print("settings.json restored")
    if orig_cursor:
        user32.SetCursorPos(orig_cursor[0], orig_cursor[1])
        print("cursor restored", orig_cursor)

print("\n===== %d passed, %d failed =====" % (len(passed), len(failed)))
if failed:
    print("FAILED:", *failed, sep="\n  ")
    sys.exit(1)
