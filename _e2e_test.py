# -*- coding: utf-8 -*-
"""Live-server E2E: exercises exactly the HTTP calls the Windows client makes.

Covers the 1.3.0 personal-space service that ships in
SevenEndpoint-Live-2026-12-12.zip:
  join(pin) -> heartbeat(view flag) -> policy(token) -> commands poll/result
  -> binary JPEG frame upload -> owner frame pull -> WebSocket live view
  -> leave-request / leave-verify.

An SSO cookie is minted with the service's own HS256 secret (the default one
the zip ships) so the test can act as a logged-in owner without a browser.
"""
import base64, hashlib, hmac, json, os, shutil, socket, struct, subprocess, sys, time
import urllib.error
import urllib.request

ROOT = r"F:\图恒宇の数字生命\550C备份\WorkBuddy\2026-10-23-20-30-27\SevenEndpointConsole\fleet-server"
TMP = os.path.join(os.environ["TEMP"], "fleet_live_e2e")
PORT = 29701
BASE = "http://127.0.0.1:%d" % PORT
# 只打本脚本自己起的本地临时服务端：签名密钥每次运行随机生成，
# 通过环境变量 SEVEN_SSO_SECRET 交给临时服务端。真实密钥不得写进源码。
import secrets
SECRET = secrets.token_hex(32)
JPEG = base64.b64decode(
    "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0a"
    "HBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPDs0NDT/wAALCAABAAEBAREA/8QAFAABAAAAAAAA"
    "AAAAAAAAAAAACf/EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AKp//2Q==")

passed, failed = [], []


def check(name, cond, extra=""):
    (passed if cond else failed).append(name + ((" | " + str(extra)) if (extra and not cond) else ""))
    print(("PASS  " if cond else "FAIL  ") + name + (("  -- " + str(extra)) if (extra and not cond) else ""))


def b64u(raw):
    return base64.urlsafe_b64encode(raw).decode().rstrip("=")


def sso_cookie(uid, nickname, is_admin=False, email=""):
    head = b64u(json.dumps({"alg": "HS256", "typ": "JWT"}, separators=(",", ":")).encode())
    body = b64u(json.dumps({
        "uid": uid, "username": nickname, "nickname": nickname, "email": email,
        "is_admin": is_admin, "exp": int(time.time()) + 3600,
    }, separators=(",", ":")).encode())
    sig = b64u(hmac.new(SECRET.encode(), (head + "." + body).encode(), hashlib.sha256).digest())
    return "auth_token=" + head + "." + body + "." + sig


def req(method, path, body=None, cookie=None, headers=None, raw=None, ctype="application/json"):
    url = BASE + path
    data = raw if raw is not None else (json.dumps(body).encode() if body is not None else None)
    h = {"Content-Type": ctype}
    if cookie:
        h["Cookie"] = cookie
    if headers:
        h.update(headers)
    r = urllib.request.Request(url, data=data, headers=h, method=method)
    try:
        with urllib.request.urlopen(r, timeout=10) as res:
            payload = res.read()
            meta = dict(res.headers)
            if not payload:
                return res.status, {}, meta
            try:
                return res.status, json.loads(payload), meta
            except Exception:
                return res.status, payload, meta
    except urllib.error.HTTPError as e:
        payload = e.read()
        try:
            return e.code, json.loads(payload), dict(e.headers)
        except Exception:
            return e.code, payload, dict(e.headers)


def ws_read_frame(sock):
    head = b""
    while len(head) < 2:
        chunk = sock.recv(2 - len(head))
        if not chunk:
            return None
        head += chunk
    b1, b2 = head[0], head[1]
    opcode = b1 & 0x0F
    n = b2 & 0x7F
    if n == 126:
        n = struct.unpack("!H", sock.recv(2))[0]
    elif n == 127:
        n = struct.unpack("!Q", sock.recv(8))[0]
    payload = b""
    while len(payload) < n:
        chunk = sock.recv(n - len(payload))
        if not chunk:
            return None
        payload += chunk
    return opcode, payload


def ws_open(cookie, path):
    key = base64.b64encode(os.urandom(16)).decode()
    sock = socket.create_connection(("127.0.0.1", PORT), timeout=10)
    sock.sendall((
        "GET %s HTTP/1.1\r\nHost: 127.0.0.1:%d\r\nUpgrade: websocket\r\n"
        "Connection: Upgrade\r\nSec-WebSocket-Key: %s\r\nSec-WebSocket-Version: 13\r\n"
        "Cookie: %s\r\n\r\n" % (path, PORT, key, cookie)).encode())
    buf = b""
    while b"\r\n\r\n" not in buf:
        chunk = sock.recv(4096)
        if not chunk:
            break
        buf += chunk
    head = buf.split(b"\r\n\r\n", 1)[0]
    return sock, head


shutil.rmtree(TMP, ignore_errors=True)
os.makedirs(TMP)
shutil.copy(os.path.join(ROOT, "server.py"), TMP)
for sub in ("web", "site"):
    shutil.copytree(os.path.join(ROOT, sub), os.path.join(TMP, sub))

proc = subprocess.Popen([sys.executable, os.path.join(TMP, "server.py"), "--port", str(PORT)],
                        cwd=TMP, env=dict(os.environ, SEVEN_SSO_SECRET=SECRET), stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
time.sleep(1.4)

try:
    st, d, _ = req("GET", "/api/health")
    check("health", st == 200 and d.get("ok"), d)

    OWNER = sso_cookie("u-owner-1", "站长")
    st, d, _ = req("GET", "/api/my", cookie=OWNER)
    check("my space", st == 200 and d.get("ok") and d.get("space", {}).get("code"), d)
    CODE = d["space"]["code"]
    PIN = d["space"]["bindPin"]
    check("bind pin shape", len(PIN) == 6 and PIN.isdigit(), PIN)

    DEV = "e2e-device-0001"
    st, d, _ = req("POST", "/api/teams/%s/join" % CODE,
                   {"deviceId": DEV, "deviceName": "E2E 测试机", "pin": "000000"})
    check("join wrong pin rejected", st == 403 and not d.get("ok"), (st, d))

    st, d, _ = req("POST", "/api/teams/%s/join" % CODE,
                   {"deviceId": DEV, "deviceName": "E2E 测试机", "pin": PIN})
    TOK = d.get("token", "")
    check("join with pin -> token", st == 200 and d.get("ok") and TOK, d)

    st, d, _ = req("POST", "/api/teams/%s/heartbeat" % CODE, {"token": TOK, "status": "在线"})
    check("heartbeat", d.get("ok") and d.get("view") is False, d)

    st, d, _ = req("GET", "/api/teams/%s/policy" % CODE)
    check("policy without token denied", st == 401, (st, d))
    st, d, _ = req("GET", "/api/teams/%s/policy?token=%s" % (CODE, TOK))
    pol = d.get("policy") or {}
    check("policy with token", st == 200 and d.get("ok") and pol.get("allowView") is True
          and pol.get("allowControl") is True, d)

    # ---- remote desktop: binary frame upload exactly like FleetClient ----
    st, d, meta = req("POST", "/api/teams/%s/frame/%s" % (CODE, DEV), raw=JPEG, ctype="image/jpeg",
                      headers={"X-Device-Token": TOK, "X-Screen-W": "1920", "X-Screen-H": "1080",
                               "X-Frame-W": "1280", "X-Frame-H": "720"})
    check("binary frame upload", st == 200 and d.get("ok") and d.get("seq") >= 1, (st, d))

    st, d, _ = req("POST", "/api/teams/%s/frame/%s" % (CODE, DEV), raw=JPEG + b"\x00", ctype="image/jpeg",
                   headers={"X-Device-Token": "bogus", "X-Screen-W": "1920", "X-Screen-H": "1080",
                            "X-Frame-W": "1280", "X-Frame-H": "720"})
    check("binary frame bad token rejected", st == 403, (st, d))

    st, d, _ = req("POST", "/api/teams/%s/heartbeat" % CODE, {"token": TOK, "status": "在线"})
    check("heartbeat view=false before a viewer attaches", d.get("view") is False, d)

    st, raw, meta = req("GET", "/api/teams/%s/frame/%s" % (CODE, DEV), cookie=OWNER)
    check("owner pulls frame", st == 200 and isinstance(raw, bytes) and raw[:2] == b"\xff\xd8"
          and meta.get("X-Frame-W") == "1280" and meta.get("X-Screen-W") == "1920", (st, meta))

    st, d, _ = req("POST", "/api/teams/%s/heartbeat" % CODE, {"token": TOK, "status": "在线"})
    check("heartbeat view=true while watched", d.get("view") is True, d)

    st, raw2, meta2 = req("GET", "/api/teams/%s/frame/%s" % (CODE, DEV), cookie=OWNER)
    ts = meta2.get("X-Frame-Ts", "0")
    # X-Frame-Ts is whole seconds while the frame timestamp is a float, so the
    # "nothing new" probe must step past the current second.
    st, raw3, _ = req("GET", "/api/teams/%s/frame/%s?after=%s" % (CODE, DEV, int(ts) + 1), cookie=OWNER)
    check("unchanged frame -> 204", st == 204, (st, len(raw3) if isinstance(raw3, bytes) else raw3))

    # ---- WebSocket live view (what the browser Canvas consumes) ----
    sock, head = ws_open(OWNER, "/api/teams/%s/ws/%s" % (CODE, DEV))
    check("ws handshake", b"101" in head.split(b"\r\n")[0], head[:80])
    # v1.3 announces the mode with a text frame ({"type":"stream","codec":"jpeg"})
    # before the binary payload, so skip control frames while looking for one.
    got = None
    if b"101" in head:
        deadline = time.time() + 8
        while time.time() < deadline:
            got = ws_read_frame(sock)
            if not got or got[0] == 2:
                break
    check("ws receives jpeg frame", bool(got) and got[0] == 2 and got[1][:2] == b"\xff\xd8",
          (got[0], got[1][:8]) if got else got)
    try:
        sock.close()
    except Exception:
        pass

    # ---- remote commands: the payload shape page-rdp.js sends ----
    st, d, _ = req("POST", "/api/teams/%s/commands" % CODE,
                   {"type": "mouse", "deviceId": DEV,
                    "payload": {"action": "click", "x": 0.5, "y": 0.25}}, cookie=OWNER)
    check("send mouse command", d.get("ok"), d)
    st, d, _ = req("GET", "/api/commands?code=%s&token=%s" % (CODE, TOK))
    cmds = d.get("commands") or []
    check("client polls command", d.get("ok") and cmds and cmds[0].get("type") == "mouse"
          and cmds[0].get("payload", {}).get("action") == "click", d)
    CID = cmds[0]["id"] if cmds else ""
    st, d, _ = req("GET", "/api/commands?code=%s&token=%s" % (CODE, TOK))
    check("command not re-delivered", not (d.get("commands") or []), d)

    st, d, _ = req("POST", "/api/commands/result",
                   {"code": CODE, "token": TOK, "id": CID, "result": "已点击", "status": "done"})
    check("command receipt accepted", d.get("ok"), d)

    st, d, _ = req("POST", "/api/teams/%s/commands" % CODE,
                   {"type": "message", "deviceId": "all", "text": "全员通知"}, cookie=OWNER)
    check("send to all devices", d.get("ok"), d)
    st, d, _ = req("GET", "/api/commands?code=%s&token=%s" % (CODE, TOK))
    check("all-device command delivered", bool(d.get("commands")), d)

    # ---- policy push reaches the client ----
    st, d, _ = req("PUT", "/api/teams/%s/policy" % CODE,
                   {"deviceId": DEV, "blockedApps": ["qq"], "disabledFeatures": ["store"],
                    "clientConfig": {"theme": "dark", "fleetIntervalSec": 3}}, cookie=OWNER)
    check("owner pushes policy", d.get("ok"), d)
    st, d, _ = req("GET", "/api/teams/%s/policy?token=%s" % (CODE, TOK))
    pol = d.get("policy") or {}
    check("client sees policy", pol.get("blockedApps") == ["qq"] and pol.get("disabledFeatures") == ["store"]
          and pol.get("clientConfig", {}).get("fleetIntervalSec") == 3, pol)

    # ---- leave handshake ----
    st, d, _ = req("POST", "/api/teams/%s/leave-request" % CODE, {"token": TOK})
    LRID = d.get("requestId", "")
    check("leave request", d.get("ok") and LRID, d)
    st, my, _ = req("GET", "/api/my", cookie=OWNER)
    lvc = next((r["verificationCode"] for r in my.get("requests", []) if r.get("id") == LRID), "")
    check("admin reads leave code", len(lvc) == 6, my.get("requests"))
    st, d, _ = req("POST", "/api/teams/%s/leave-verify" % CODE,
                   {"token": TOK, "requestId": LRID, "code": lvc})
    check("leave verify", d.get("ok"), d)
    st, d, _ = req("GET", "/api/teams/%s/policy?token=%s" % (CODE, TOK))
    check("token dead after leave", st == 401, (st, d))

    # ---- website + web console still served from the same tree ----
    st, raw, meta = req("GET", "/")
    check("site root serves zh homepage", st == 200 and isinstance(raw, bytes)
          and b"SevenEndpoint" in raw, st)
    st, raw, meta = req("GET", "/zh/")
    check("zh path serves homepage", st == 200 and isinstance(raw, bytes) and b"SevenEndpoint" in raw, st)
    st, raw, meta = req("GET", "/web/rdp.html", cookie=OWNER)
    check("rdp page served to a signed-in user", st == 200 and isinstance(raw, bytes)
          and b"rdpStage" in raw, st)

finally:
    proc.terminate()
    try:
        proc.wait(5)
    except Exception:
        proc.kill()

print("\n===== %d passed, %d failed =====" % (len(passed), len(failed)))
if failed:
    print("FAILED:", *failed, sep="\n  ")
    sys.exit(1)
