# -*- coding: utf-8 -*-
"""E2E for the v1.3 H.264 remote-screen path (REMOTE-STREAM-H264.md).

Flow, exactly as the Windows client and the browser do it:

  heartbeat(stream cfg) -> /push/<dev> WS (device token)
    -> server "ready" -> client "codec" -> "codec-ok"
    -> binary Annex-B access units (one per WS message)
    -> /ws/<dev> WS (SSO cookie) -> server "codec" text -> binary AUs

The Annex-B fixture is produced by the client's own Media Foundation encoder
(shots/_h264_test/out_720.h264), so this also proves the encoder output is
what the server and WebCodecs expect.
"""
import base64, hashlib, hmac, json, os, shutil, socket, struct, subprocess, sys
import threading, time
import urllib.error
import urllib.request

ROOT = r"F:\图恒宇の数字生命\550C备份\WorkBuddy\2026-10-23-20-30-27\SevenEndpointConsole\fleet-server"
H264_FILE = os.path.join(os.path.dirname(ROOT), "shots", "_h264_test", "out_720.h264")
TMP = os.path.join(os.environ["TEMP"], "fleet_h264_e2e")
PORT = 29702
BASE = "http://127.0.0.1:%d" % PORT
# 只打本脚本自己起的本地临时服务端：签名密钥每次运行随机生成，
# 通过环境变量 SEVEN_SSO_SECRET 交给临时服务端。真实密钥不得写进源码。
import secrets
SECRET = secrets.token_hex(32)
MAX_FRAME = 3 * 1024 * 1024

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


def req(method, path, body=None, cookie=None, headers=None):
    data = json.dumps(body).encode() if body is not None else None
    h = {"Content-Type": "application/json"}
    if cookie:
        h["Cookie"] = cookie
    if headers:
        h.update(headers)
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


# ---- minimal WebSocket client (masked frames, like a browser) --------------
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

    def recv(self):
        head = self._readn(2)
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

    def send(self, payload, opcode=2):
        n = len(payload)
        head = bytearray([0x80 | opcode])
        if n < 126:
            head.append(0x80 | n)
        elif n < 65536:
            head.append(0x80 | 126)
            head.extend(struct.pack("!H", n))
        else:
            head.append(0x80 | 127)
            head.extend(struct.pack("!Q", n))
        mask = os.urandom(4)
        head.extend(mask)
        self.sock.sendall(bytes(head) + bytes(payload[i] ^ mask[i % 4] for i in range(n)))

    def send_text(self, obj):
        self.send(json.dumps(obj).encode(), 1)

    def wait_binary(self, timeout=8.0):
        """Skip text/ping frames; return the first binary payload."""
        self.sock.settimeout(timeout)
        deadline = time.time() + timeout
        while time.time() < deadline:
            got = self.recv()
            if not got:
                return None
            op, payload = got
            if op == 2:
                return payload
            if op == 8:
                return None
        return None

    def wait_text(self, timeout=6.0):
        self.sock.settimeout(timeout)
        deadline = time.time() + timeout
        while time.time() < deadline:
            got = self.recv()
            if not got:
                return None
            op, payload = got
            if op == 1:
                return payload.decode("utf-8", "replace")
            if op == 8:
                return None
        return None

    def close(self):
        try:
            self.sock.close()
        except Exception:
            pass


# ---- Annex-B helpers ------------------------------------------------------
def split_au(stream):
    """Split Annex-B into access units at each AUD (NAL type 9)."""
    starts = []
    pos = 0
    while True:
        j = stream.find(b"\x00\x00\x01", pos)
        if j < 0:
            break
        starts.append((j, stream[j + 3] & 0x1F))
        pos = j + 3
    aus, cur = [], None
    for idx, (off, nal) in enumerate(starts):
        begin = off - 1 if off > 0 and stream[off - 1] == 0 else off
        if nal == 9:
            if cur is not None:
                aus.append(stream[cur:begin])
            cur = begin
    if cur is not None:
        aus.append(stream[cur:])
    return [a for a in aus if a]


def nal_types(au):
    out, pos = [], 0
    while True:
        j = au.find(b"\x00\x00\x01", pos)
        if j < 0 or j + 3 >= len(au):
            break
        out.append(au[j + 3] & 0x1F)
        pos = j + 3
    return out


shutil.rmtree(TMP, ignore_errors=True)
os.makedirs(TMP)
shutil.copy(os.path.join(ROOT, "server.py"), TMP)
for sub in ("web", "site"):
    shutil.copytree(os.path.join(ROOT, sub), os.path.join(TMP, sub))

proc = subprocess.Popen([sys.executable, os.path.join(TMP, "server.py"), "--port", str(PORT)],
                        cwd=TMP, env=dict(os.environ, SEVEN_SSO_SECRET=SECRET), stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
time.sleep(1.4)

AUS = split_au(open(H264_FILE, "rb").read())

try:
    st, d = req("GET", "/api/health")
    check("health", st == 200 and d.get("ok"), d)

    OWNER = sso_cookie("u-owner-h264", "站长")
    st, d = req("GET", "/api/my", cookie=OWNER)
    CODE, PIN = d["space"]["code"], d["space"]["bindPin"]
    check("owner space", st == 200 and CODE and PIN, d)

    DEV = "h264-device-0001"
    st, d = req("POST", "/api/teams/%s/join" % CODE,
                {"deviceId": DEV, "deviceName": "H.264 测试机", "pin": PIN})
    TOK = d.get("token", "")
    check("device joins", d.get("ok") and TOK, d)

    st, d = req("POST", "/api/teams/%s/heartbeat" % CODE, {"token": TOK, "status": "在线"})
    stream = d.get("stream") or {}
    check("heartbeat carries stream config",
          d.get("view") is False and stream.get("transport") == "ws"
          and stream.get("videoCodec") == "h264"
          and stream.get("maxW") == 1920 and stream.get("maxH") == 1080
          and stream.get("fps") == 24 and stream.get("bitrateKbps") == 2200
          and stream.get("keyframeSec") == 2, d)

    # ---- push socket: the device side ------------------------------------
    push = WS("/api/teams/%s/push/%s?token=%s" % (CODE, DEV, TOK))
    check("push ws handshake", push.ok, push.head[:90])
    ready = json.loads(push.wait_text() or "{}")
    check("push ready frame", ready.get("type") == "ready"
          and ready.get("transport") == "ws-h264"
          and ready.get("maxFrameBytes") == MAX_FRAME
          and (ready.get("stream") or {}).get("maxW") == 1920, ready)

    push.send_text({"type": "codec", "codec": "vp8", "width": 1280, "height": 720, "fps": 24})
    err = json.loads(push.wait_text() or "{}")
    check("non-h264 codec rejected", err.get("type") == "error", err)

    push.send_text({"type": "codec", "codec": "avc1.4D401F", "width": 1280, "height": 720, "fps": 24})
    ack = json.loads(push.wait_text() or "{}")
    check("codec accepted", ack.get("type") == "codec-ok", ack)

    push.send_text({"type": "meta", "sw": 1280, "sh": 720, "w": 1280, "h": 720})

    # Heartbeat must stay false: nobody is watching yet.
    st, d = req("POST", "/api/teams/%s/heartbeat" % CODE, {"token": TOK, "status": "在线"})
    check("view=false without a viewer", d.get("view") is False, d)

    # ---- pusher thread: 12 AUs at ~20 fps --------------------------------
    stop = threading.Event()
    sent_aus = []

    def pump():
        for au in AUS[:12]:
            if stop.is_set():
                return
            try:
                push.send(au, 2)
                sent_aus.append(au)
            except Exception:
                return
            time.sleep(0.05)

    th = threading.Thread(target=pump, daemon=True)
    th.start()

    # ---- viewer socket: the browser side ---------------------------------
    viewer = WS("/api/teams/%s/ws/%s" % (CODE, DEV), cookie=OWNER)
    check("viewer ws handshake", viewer.ok, viewer.head[:90])
    vcodec = json.loads(viewer.wait_text() or "{}")
    check("viewer gets codec text", vcodec.get("type") == "codec"
          and vcodec.get("codec") == "avc1.4D401F"
          and vcodec.get("width") == 1280 and vcodec.get("height") == 720
          and vcodec.get("fps") == 24, vcodec)

    first = viewer.wait_binary(8)
    check("viewer receives binary AU", bool(first) and len(first) > 100, len(first) if first else first)
    if first:
        t = nal_types(first)
        check("first AU is AUD+SPS+PPS+IDR",
              t[:1] == [9] and 7 in t and 8 in t and 5 in t, t)
        check("first AU is valid Annex-B start code",
              first[:4] == b"\x00\x00\x00\x01" or first[:3] == b"\x00\x00\x01", first[:6])

    second = viewer.wait_binary(6)
    check("viewer keeps receiving frames", bool(second) and len(second) > 50,
          len(second) if second else second)
    check("relayed AU is byte-identical", bool(first) and first in sent_aus,
          "%d B not in %d sent" % (len(first or b""), len(sent_aus)))

    st, d = req("POST", "/api/teams/%s/heartbeat" % CODE, {"token": TOK, "status": "在线"})
    check("view=true while watched", d.get("view") is True, d)

    # ---- policy override flows into the stream config --------------------
    st, d = req("PUT", "/api/teams/%s/policy" % CODE,
                {"deviceId": DEV, "clientConfig": {"stream": {"maxW": 1280, "maxH": 720,
                                                              "fps": 15, "bitrateKbps": 900,
                                                              "keyframeSec": 3}}}, cookie=OWNER)
    check("policy with stream override accepted", d.get("ok"), d)
    st, d = req("POST", "/api/teams/%s/heartbeat" % CODE, {"token": TOK, "status": "在线"})
    stream = d.get("stream") or {}
    check("heartbeat reflects stream override",
          stream.get("maxW") == 1280 and stream.get("fps") == 15
          and stream.get("bitrateKbps") == 900 and stream.get("keyframeSec") == 3, stream)
    st, d = req("GET", "/api/teams/%s/policy?token=%s" % (CODE, TOK))
    pstream = ((d.get("policy") or {}).get("clientConfig") or {}).get("stream") or {}
    check("policy endpoint exposes stream", pstream.get("maxW") == 1280 and pstream.get("fps") == 15, pstream)

    # out-of-range values are clamped, not stored raw
    req("PUT", "/api/teams/%s/policy" % CODE,
        {"deviceId": DEV, "clientConfig": {"stream": {"maxW": 99999, "fps": 999}}}, cookie=OWNER)
    st, d = req("POST", "/api/teams/%s/heartbeat" % CODE, {"token": TOK, "status": "在线"})
    stream = d.get("stream") or {}
    check("stream values clamped", stream.get("maxW") == 3840 and stream.get("fps") == 60, stream)

    # ---- oversize frame is refused --------------------------------------
    big = WS("/api/teams/%s/push/%s?token=%s" % (CODE, DEV, TOK))
    big.wait_text()
    big.send_text({"type": "codec", "codec": "avc1.4D401F", "width": 1280, "height": 720, "fps": 24})
    big.wait_text()
    big.send(b"\x00\x00\x00\x01\x09\xf0" + b"\x00" * (MAX_FRAME + 16), 2)
    oerr = json.loads(big.wait_text(8) or "{}")
    check("oversize frame rejected", oerr.get("type") == "error" and "3MB" in str(oerr.get("error")), oerr)
    big.close()

    # ---- bad device token is refused at the handshake --------------------
    bad = WS("/api/teams/%s/push/%s?token=bogus" % (CODE, DEV))
    check("bad push token refused", not bad.ok, bad.head[:90])
    bad.close()

    stop.set()
    viewer.close()
    push.close()

    # ---- JPEG path still works on the same server ------------------------
    jpeg = base64.b64decode(
        "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0a"
        "HBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPDs0NDT/wAALCAABAAEBAREA/8QAFAABAAAAAAAA"
        "AAAAAAAAAAAACf/EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AKp//2Q==")
    r = urllib.request.Request(BASE + "/api/teams/%s/frame/%s" % (CODE, DEV), data=jpeg,
                               headers={"Content-Type": "image/jpeg", "X-Device-Token": TOK,
                                        "X-Screen-W": "1280", "X-Screen-H": "720",
                                        "X-Frame-W": "1280", "X-Frame-H": "720"}, method="POST")
    with urllib.request.urlopen(r, timeout=10) as res:
        jd = json.loads(res.read())
    check("legacy jpeg upload still works", jd.get("ok") and jd.get("seq", 0) >= 1, jd)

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
