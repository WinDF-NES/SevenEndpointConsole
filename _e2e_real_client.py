# -*- coding: utf-8 -*-
"""Real-client E2E: runs the actual WinUI EXE against a throwaway local server.

What it proves (not a mock — the shipped FleetStream / H264Encoder / screen
capture code paths):

  settings.json seeds token -> app starts -> policy timer heartbeat
    -> server says view=true (a viewer is attached) -> app opens /push/
    -> app sends codec + Annex-B AUs -> this script's viewer socket receives
    them -> the received file is decoded with ffmpeg afterwards.

Also checks that a command pushed by the owner is picked up by the app and
that the app consumes it (no re-delivery).

The app is pointed at loopback with SEVENENDPOINT_FLEET_URL; settings.json is
restored by the caller afterwards.
"""
import base64, hashlib, hmac, json, os, shutil, socket, struct, subprocess, sys
import time
import urllib.error
import urllib.request

PROJ = r"F:\图恒宇の数字生命\550C备份\WorkBuddy\2026-10-23-20-30-27\SevenEndpointConsole"
ROOT = os.path.join(PROJ, "fleet-server")
EXE = os.environ.get("E2E_EXE") or os.path.join(
    PROJ, "bin", "x64", "Release", "net8.0-windows10.0.19041.0", "win-x64", "SevenEndpointConsole.exe")
TMP = os.path.join(os.environ["TEMP"], "fleet_real_e2e")
SETTINGS = os.path.join(os.environ["LOCALAPPDATA"], "SevenEndpoint", "settings.json")
LOG = os.path.join(os.environ["LOCALAPPDATA"], "SevenEndpoint", "debug-log.txt")
RECV = os.path.join(PROJ, "shots", "_recv_real.h264")
PORT = 29703
BASE = "http://127.0.0.1:%d" % PORT
# 只打本脚本自己起的本地临时服务端：签名密钥每次运行随机生成，
# 通过环境变量 SEVEN_SSO_SECRET 交给临时服务端。真实密钥不得写进源码。
import secrets
SECRET = secrets.token_hex(32)

passed, failed = [], []


def check(name, cond, extra=""):
    (passed if cond else failed).append(name)
    print(("PASS  " if cond else "FAIL  ") + name + (("  -- " + str(extra)) if (extra and not cond) else ""))


def b64u(raw):
    return base64.urlsafe_b64encode(raw).decode().rstrip("=")


def sso_cookie(uid, nickname):
    head = b64u(json.dumps({"alg": "HS256", "typ": "JWT"}, separators=(",", ":")).encode())
    body = b64u(json.dumps({"uid": uid, "username": nickname, "nickname": nickname, "email": "",
                            "is_admin": False, "exp": int(time.time()) + 3600},
                           separators=(",", ":")).encode())
    sig = b64u(hmac.new(SECRET.encode(), (head + "." + body).encode(), hashlib.sha256).digest())
    return "auth_token=" + head + "." + body + "." + sig


def req(method, path, body=None, cookie=None):
    data = json.dumps(body).encode() if body is not None else None
    h = {"Content-Type": "application/json"}
    if cookie:
        h["Cookie"] = cookie
    r = urllib.request.Request(BASE + path, data=data, headers=h, method=method)
    try:
        with urllib.request.urlopen(r, timeout=10) as res:
            raw = res.read()
            try:
                return res.status, json.loads(raw)
            except Exception:
                return res.status, raw
    except urllib.error.HTTPError as e:
        raw = e.read()
        try:
            return e.code, json.loads(raw)
        except Exception:
            return e.code, raw


class WS:
    def __init__(self, path, cookie=None):
        self.sock = socket.create_connection(("127.0.0.1", PORT), timeout=10)
        key = base64.b64encode(os.urandom(16)).decode()
        lines = ["GET %s HTTP/1.1" % path, "Host: 127.0.0.1:%d" % PORT,
                 "Upgrade: websocket", "Connection: Upgrade",
                 "Sec-WebSocket-Key: " + key, "Sec-WebSocket-Version: 13"]
        if cookie:
            lines.append("Cookie: " + cookie)
        self.sock.sendall(("\r\n".join(lines) + "\r\n\r\n").encode())
        buf = b""
        while b"\r\n\r\n" not in buf:
            chunk = self.sock.recv(4096)
            if not chunk:
                break
            buf += chunk
        self.head = buf.split(b"\r\n\r\n", 1)[0]
        self.rest = buf.split(b"\r\n\r\n", 1)[1] if b"\r\n\r\n" in buf else b""
        self.ok = b"101" in self.head.split(b"\r\n")[0]

    def _readn(self, n):
        out = self.rest[:n]
        self.rest = self.rest[n:]
        while len(out) < n:
            chunk = self.sock.recv(n - len(out))
            if not chunk:
                return None
            out += chunk
        return out

    def recv(self, timeout=6.0):
        self.sock.settimeout(timeout)
        try:
            head = self._readn(2)
        except socket.timeout:
            return None
        if not head:
            return None
        opcode = head[0] & 0x0F
        n = head[1] & 0x7F
        if n == 126:
            n = struct.unpack("!H", self._readn(2))[0]
        elif n == 127:
            n = struct.unpack("!Q", self._readn(8))[0]
        payload = self._readn(n) if n else b""
        return opcode, (payload or b"")

    def close(self):
        try:
            self.sock.close()
        except Exception:
            pass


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
        time.sleep(0.4)
    return False


recv_bytes = 0
proc = None
server = None
orig_settings = None

try:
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
    st, d = req("GET", "/api/health")
    check("local server up", st == 200 and d.get("ok"), d)

    OWNER = sso_cookie("u-owner-real", "站长")
    st, d = req("GET", "/api/my", cookie=OWNER)
    CODE, PIN = d["space"]["code"], d["space"]["bindPin"]
    st, d = req("POST", "/api/teams/%s/join" % CODE,
                {"deviceId": DEVICE, "deviceName": settings.get("FleetDeviceName") or "E2E", "pin": PIN})
    TOK = d.get("token", "")
    check("device pre-registered on server", d.get("ok") and TOK, d)

    # Seed the app: same token the server just issued, so it starts joined.
    settings.update({"FleetTeamCode": CODE, "FleetTeamName": "E2E 本地联调",
                     "FleetToken": TOK, "FleetEnabled": True, "FleetStatus": "在线",
                     "DebugMode": True, "FleetLeaveRequestId": ""})
    with open(SETTINGS, "w", encoding="utf-8") as f:
        json.dump(settings, f, ensure_ascii=False)
    try:
        os.remove(LOG)
    except Exception:
        pass

    env = dict(os.environ, SEVENENDPOINT_FLEET_URL=BASE)
    proc = subprocess.Popen([EXE], env=env, cwd=os.path.dirname(EXE))

    check("app starts and heartbeats the local server",
          wait_log("fleet.policy.tick: joined code=%s" % CODE, 60), tail_log()[-600:])
    check("app reports the server URL override in its log",
          ("url=" + BASE) in tail_log(), tail_log()[-400:])

    # A viewer must attach for view=true, which is exactly what makes the
    # client start capturing — so connect first, then wait for the heartbeat.
    viewer = WS("/api/teams/%s/ws/%s" % (CODE, DEVICE), cookie=OWNER)
    check("viewer attaches", viewer.ok, viewer.head[:90])

    got_codec = None
    deadline = time.time() + 30
    while time.time() < deadline:
        got = viewer.recv(6)
        if not got:
            continue
        if got[0] == 1:
            got_codec = json.loads(got[1].decode("utf-8", "replace"))
            break
    check("app negotiated H.264 with the server",
          bool(got_codec) and got_codec.get("type") == "codec"
          and str(got_codec.get("codec", "")).startswith("avc1."), got_codec)

    buf = bytearray()
    frames = 0
    deadline = time.time() + 12
    while time.time() < deadline:
        got = viewer.recv(4)
        if not got:
            continue
        if got[0] == 2 and got[1]:
            buf.extend(got[1])
            frames += 1
    recv_bytes = len(buf)
    open(RECV, "wb").write(bytes(buf))
    check("app streams H.264 access units", frames >= 20, "%d frames / %d B" % (frames, recv_bytes))
    check("stream is Annex-B", bytes(buf[:4]) == b"\x00\x00\x00\x01" or bytes(buf[:3]) == b"\x00\x00\x01",
          bytes(buf[:8]).hex(" "))

    st, d = req("POST", "/api/teams/%s/heartbeat" % CODE, {"token": TOK, "status": "x"})
    check("server reports a live viewer while streaming", d.get("view") is True, d)

    # ---- remote command round trip --------------------------------------
    st, d = req("POST", "/api/teams/%s/commands" % CODE,
                {"type": "message", "deviceId": DEVICE, "text": "E2E 通知"}, cookie=OWNER)
    check("owner pushes a command", d.get("ok"), d)
    check("app executes the command", wait_log("fleet.policy.exec: type=message", 20), tail_log()[-400:])
    time.sleep(1.0)
    st, d = req("GET", "/api/commands?code=%s&token=%s" % (CODE, TOK))
    check("command consumed (no re-delivery)", st == 200 and not (d.get("commands") or []), d)

    viewer.close()
    check("app stops streaming once the viewer leaves",
          wait_log("fleet.stream: session ended", 20), tail_log()[-400:])
finally:
    if proc is not None:
        try:
            proc.terminate()
            proc.wait(10)
        except Exception:
            try:
                proc.kill()
            except Exception:
                pass
    if server is not None:
        server.terminate()
        try:
            server.wait(5)
        except Exception:
            server.kill()
    if orig_settings is not None:
        with open(SETTINGS, "wb") as f:
            f.write(orig_settings)
        print("settings.json restored")

print("\n===== %d passed, %d failed ===== (recv %d bytes -> %s)" % (len(passed), len(failed), recv_bytes, RECV))
if failed:
    print("FAILED:", *failed, sep="\n  ")
    sys.exit(1)
