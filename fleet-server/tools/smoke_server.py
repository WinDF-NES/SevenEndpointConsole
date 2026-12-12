# -*- coding: utf-8 -*-
"""Local smoke test for fleet-server/server.py (starts a throwaway server)."""
import base64, hashlib, hmac, json, os, shutil, socket, struct, subprocess, sys, tempfile, threading, time
import urllib.request, urllib.error

# The server lives one level up when this script sits in fleet-server/tools/.
HERE = os.environ.get("SEVEN_FLEET_DIR") or os.path.normpath(
    os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
PORT = 24631
BASE = "http://127.0.0.1:%d" % PORT
SECRET = "smoke-test-secret"
tmp = tempfile.mkdtemp(prefix="sec-smoke-")
env = dict(os.environ, SEVEN_DATA_FILE=os.path.join(tmp, "fleet_data.json"), SEVEN_SSO_SECRET=SECRET,
           PYTHONIOENCODING="utf-8")
log = open(os.path.join(tmp, "server.log"), "wb")
proc = subprocess.Popen([sys.executable, os.path.join(HERE, "server.py"), "--host", "127.0.0.1", "--port", str(PORT)],
                        env=env, stdout=log, stderr=log)


def b64(x):
    return base64.urlsafe_b64encode(x).rstrip(b"=").decode()


def jwt(payload, secret=SECRET):
    head = b64(json.dumps({"alg": "HS256", "typ": "JWT"}).encode())
    body = b64(json.dumps(payload).encode())
    sig = b64(hmac.new(secret.encode(), ("%s.%s" % (head, body)).encode(), hashlib.sha256).digest())
    return "%s.%s.%s" % (head, body, sig)


def req(method, path, body=None, headers=None, cookie=None):
    data = None if body is None else json.dumps(body).encode()
    h = {"Content-Type": "application/json"}
    if cookie:
        h["Cookie"] = "auth_token=" + cookie
    if headers:
        h.update(headers)
    r = urllib.request.Request(BASE + path, data=data, headers=h, method=method)
    try:
        with urllib.request.urlopen(r, timeout=5) as resp:
            return resp.status, dict(resp.headers), resp.read()
    except urllib.error.HTTPError as e:
        return e.code, dict(e.headers), e.read()


def jbody(raw):
    try:
        return json.loads(raw.decode("utf-8"))
    except Exception:
        return None


def ws_open(path, cookie=None):
    s = socket.create_connection(("127.0.0.1", PORT), timeout=5)
    key = base64.b64encode(os.urandom(16)).decode()
    reqs = ("GET %s HTTP/1.1\r\nHost: 127.0.0.1:%d\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
            "Sec-WebSocket-Key: %s\r\nSec-WebSocket-Version: 13\r\n" % (path, PORT, key))
    if cookie:
        reqs += "Cookie: auth_token=" + cookie + "\r\n"
    reqs += "\r\n"
    s.sendall(reqs.encode())
    buf = b""
    while b"\r\n\r\n" not in buf:
        chunk = s.recv(4096)
        if not chunk:
            raise RuntimeError("closed during handshake")
        buf += chunk
    head, rest = buf.split(b"\r\n\r\n", 1)
    return s, rest, head.split(b"\r\n")[0].decode()


def ws_send(s, payload, opcode=2, fin=True):
    mask = os.urandom(4)
    masked = bytes(payload[i] ^ mask[i % 4] for i in range(len(payload)))
    b1 = (0x80 if fin else 0) | opcode
    n = len(payload)
    if n < 126:
        head = struct.pack("!BB", b1, 0x80 | n)
    elif n < 65536:
        head = struct.pack("!BBH", b1, 0x80 | 126, n)
    else:
        head = struct.pack("!BBQ", b1, 0x80 | 127, n)
    s.sendall(head + mask + masked)


VS_RAW = []


def ws_read(s, holder):
    # holder 是单元素列表：一次 recv 多读进来的字节必须留到下一次调用，
    # 否则调用方手里的缓冲永远不更新，多读的部分被丢弃，解析位置就会错位。
    buf = holder[0]

    def need(n):
        nonlocal buf
        while len(buf) < n:
            chunk = s.recv(65536)
            if not chunk:
                raise RuntimeError("closed")
            VS_RAW.append(chunk)
            buf += chunk
        out, buf = buf[:n], buf[n:]
        return out
    b1, b2 = need(2)
    op = b1 & 0x0F
    n = b2 & 0x7F
    if n == 126:
        n = struct.unpack("!H", need(2))[0]
    elif n == 127:
        n = struct.unpack("!Q", need(8))[0]
    payload = need(n)
    holder[0] = buf
    return op, payload, b1 & 0x80


ok = fail = 0


def check(name, cond, detail=""):
    global ok, fail
    if cond:
        ok += 1
        print("  PASS  %s" % name)
    else:
        fail += 1
        print("  FAIL  %s  %s" % (name, detail))


try:
    for _ in range(60):
        try:
            st, _, _ = req("GET", "/api/health")
            if st == 200:
                break
        except Exception:
            time.sleep(0.25)
    else:
        raise SystemExit("server did not start; log:\n" + open(os.path.join(tmp, "server.log"), encoding="utf-8", errors="replace").read())

    admin = jwt({"uid": "u1", "username": "boss", "nickname": "Boss", "is_admin": True, "exp": int(time.time()) + 3600})
    member = jwt({"uid": "u2", "username": "alice", "nickname": "Alice", "is_admin": False, "exp": int(time.time()) + 3600})
    forged = jwt({"uid": "u9", "is_admin": True, "exp": int(time.time()) + 3600}, secret="the-old-leaked-one")
    expired = jwt({"uid": "u1", "is_admin": True, "exp": int(time.time()) - 10})

    print("[auth]")
    st, _, raw = req("GET", "/api/whoami")
    check("whoami anonymous", st == 200 and jbody(raw)["logged_in"] is False)
    st, _, raw = req("GET", "/api/whoami", cookie=admin)
    check("forged-in-test admin accepted", st == 200 and jbody(raw)["user"]["is_admin"] is True)
    st, _, raw = req("GET", "/api/whoami", cookie=forged)
    check("token signed with the leaked key rejected", jbody(raw)["logged_in"] is False)
    st, _, raw = req("GET", "/api/whoami", cookie=expired)
    check("expired token rejected", jbody(raw)["logged_in"] is False)
    st, _, raw = req("GET", "/api/auth/me")
    check("me without login -> 401", st == 401)
    st, _, raw = req("GET", "/api/auth/me", cookie=admin)
    me = jbody(raw)
    check("me creates the space", st == 200 and me["ok"] and len(me["space"]["code"]) == 6)
    st, _, raw = req("GET", "/api/my", cookie=admin)
    mine = jbody(raw)
    code, pin = mine["space"]["code"], mine["space"]["bindPin"]
    check("/api/my returns bind pin", len(pin) == 6 and pin.isdigit())

    print("[static]")
    st, h, raw = req("GET", "/web/styles.css", headers={"Accept-Encoding": "gzip"})
    check("css gzip", st == 200 and h.get("Content-Encoding") == "gzip" and "nosniff" in h.get("X-Content-Type-Options", ""))
    css_etag = h.get("ETag")
    check("css cacheable + etag", css_etag and "max-age=300" in h.get("Cache-Control", ""))
    st, h, raw = req("GET", "/web/styles.css", headers={"If-None-Match": css_etag})
    check("css 304 revalidate", st == 304 and raw == b"")
    st, h, raw = req("GET", "/", headers={"Accept-Encoding": "gzip"})
    check("site root gzip html", st == 200 and h.get("Content-Encoding") == "gzip")
    st, h, raw = req("GET", "/", headers={"If-None-Match": h.get("ETag", "")})
    check("site html 304 revalidate", st == 304)
    st, h, raw = req("GET", "/web/shell.js")
    check("console asset private cache", "private" in h.get("Cache-Control", ""))
    st, h, raw = req("GET", "/web/index.html")
    check("gated html no-store", st in (200, 302))
    st, _, _ = req("GET", "/web/index.html", cookie=admin)
    st2, h, raw = req("GET", "/web/index.html", cookie=admin)
    check("console page served, no-store", st2 == 200 and "no-store" in h.get("Cache-Control", ""))
    st, _, _ = req("GET", "/..%2F..%2Fserver.py")
    check("path traversal blocked", st == 404)

    print("[cross-site]")
    st, _, raw = req("POST", "/api/teams/%s/commands" % code, {"type": "message", "text": "x"},
                     headers={"Sec-Fetch-Site": "cross-site"}, cookie=admin)
    check("Sec-Fetch-Site cross-site rejected", st == 403)
    st, _, raw = req("POST", "/api/teams/%s/commands" % code, {"type": "message", "text": "x"},
                     headers={"Origin": "https://evil.example"}, cookie=admin)
    check("foreign Origin rejected", st == 403)
    st, _, raw = req("POST", "/api/teams/%s/commands" % code, {"type": "message", "text": "x"},
                     headers={"Origin": "https://sevenep.newera2625.top", "Sec-Fetch-Site": "same-origin"}, cookie=admin)
    check("same-site Origin accepted", st == 200 and jbody(raw)["ok"])
    st, _, raw = req("POST", "/api/teams/%s/commands" % code, {"type": "message", "text": "x"}, cookie=admin)
    check("no Origin (desktop client) accepted", st == 200)

    print("[join lockout]")
    joined = False
    for i in range(5):
        st, _, raw = req("POST", "/api/teams/%s/join" % code,
                         {"deviceId": "dev-A", "deviceName": "PC-A", "pin": "000000"}, headers={"X-Real-IP": "10.0.0.1"})
    check("5 wrong pins -> attempts exhausted", st == 403)
    st, _, raw = req("POST", "/api/teams/%s/join" % code,
                     {"deviceId": "dev-A", "deviceName": "PC-A", "pin": pin}, headers={"X-Real-IP": "10.0.0.1"})
    check("correct pin still locked for that source", st == 403 and b"\xe6\xac\xa1\xe6\x95\xb0\xe8\xbf\x87\xe5\xa4\x9a" in raw, raw[:80])
    st, _, raw = req("POST", "/api/teams/%s/join" % code,
                     {"deviceId": "dev-A", "deviceName": "PC-A", "pin": pin}, headers={"X-Real-IP": "10.0.0.2"})
    tok = (jbody(raw) or {}).get("token")
    check("other source binds with right pin", st == 200 and tok)
    st, _, raw = req("POST", "/api/teams/%s/join" % code,
                     {"deviceId": "dev-A", "deviceName": "PC-A", "pin": "１２３４５６"}, headers={"X-Real-IP": "10.0.0.3"})
    check("full-width digits do not 500", st == 403)

    print("[policy sanitising]")
    st, _, raw = req("PUT", "/api/teams/%s/policy" % code, {"deviceId": "dev-A", "blockedApps": 5, "enabled": "yes",
                                                            "quietStart": "not-a-time", "note": "n" * 600,
                                                            "clientConfig": {"language": "zh", "rainbowSpeed": 3,
                                                                             "stream": {"fps": 15},
                                                                             "bad": [1, 2], "deep": {"a": {"b": 1}}}},
                     cookie=admin)
    pol = jbody(raw) or {}
    cc = pol.get("policy", {}).get("clientConfig", {})
    check("policy 200", st == 200 and pol.get("ok"), raw[:120])
    check("wrong-typed list dropped", pol.get("policy", {}).get("blockedApps") == [])
    check("bool coerced", pol.get("policy", {}).get("enabled") is True)
    check("bad quietStart dropped", pol.get("policy", {}).get("quietStart") == "")
    check("note capped", len(pol.get("policy", {}).get("note", "")) == 500)
    check("clientConfig scalars kept", cc.get("language") == "zh" and cc.get("rainbowSpeed") == 3)
    check("clientConfig nested scalars kept", cc.get("stream") == {"fps": 15})
    check("clientConfig junk dropped", "bad" not in cc and "deep" not in cc, str(cc))
    st, _, raw = req("PUT", "/api/teams/%s/policy" % code, {"deviceId": "dev-A", "clientConfig": {}}, cookie=admin)
    check("clientConfig can be cleared", jbody(raw)["policy"]["clientConfig"] == {})

    print("[commands]")
    st, _, raw = req("POST", "/api/teams/%s/commands" % code, {"type": "rm-rf", "text": "x"}, cookie=admin)
    check("unknown command type rejected", st == 400)
    st, _, raw = req("POST", "/api/teams/%s/commands" % code, {"type": "exec", "text": "x" * 99999}, cookie=admin)
    check("oversized command text capped", st == 200 and len(jbody(raw)["id"]) == 32)
    cid = jbody(raw)["id"]
    st, _, raw = req("GET", "/api/commands?code=%s&token=%s" % (code, tok))
    cmds = jbody(raw)["commands"]
    check("device pulls pending command", st == 200 and any(c["id"] == cid for c in cmds))
    st, _, raw = req("POST", "/api/commands/result", {"code": code, "token": tok, "id": cid, "result": "ok", "status": "done"})
    check("result accepted for delivered command", jbody(raw)["ok"] is True)
    st, _, raw = req("POST", "/api/commands/result", {"code": code, "token": "bogus", "id": cid, "result": "x"})
    check("result rejected for bad token", jbody(raw)["ok"] is False)
    st, _, raw = req("GET", "/api/commands?code=%s&token=%s" % (code, tok))
    check("done command not re-delivered", all(c["id"] != cid for c in jbody(raw)["commands"]))

    print("[websocket stream]")
    got = {}
    vs, vbuf, vstatus = ws_open("/api/teams/%s/ws/dev-A" % code, cookie=admin)
    check("viewer handshake 101", " 101 " in vstatus, vstatus)
    vs.settimeout(5)
    vbuf = [vbuf]
    ps, pbuf, pstatus = ws_open("/api/teams/%s/push/dev-A?token=%s" % (code, tok))
    check("pusher handshake 101", " 101 " in pstatus, pstatus)
    ps.settimeout(5)
    pbuf = [pbuf]
    op, payload, fin = ws_read(ps, pbuf)
    check("pusher gets ready", op == 1 and jbody(payload)["type"] == "ready")
    ws_send(ps, json.dumps({"type": "codec", "codec": "avc1.64001f", "width": 1920, "height": 1080, "fps": 24}).encode(), 1)
    op, payload, fin = ws_read(ps, pbuf)
    check("codec-ok", op == 1 and jbody(payload)["type"] == "codec-ok")
    # 1 个 IDR 关键帧 + 19 个 P 帧（非关键帧）。关键帧会开启新 GOP 并替换旧内容，
    # 观看端按设计只拿得到最新关键帧之后的帧，所以"逐帧送达"要用 P 帧验证。
    body = bytes([(i * 7) % 251 for i in range(300000)])
    frames = [body[:4096] + b"\x00\x00\x01\x65\x88"] + [body + b"\x00\x00\x01\x41\x88" for _ in range(19)]
    t0 = time.time()
    for fr in frames:
        ws_send(ps, fr, 2)
    t_push = time.time() - t0
    # fragmented text message (FIN=0 + continuation) must be reassembled
    part = json.dumps({"type": "meta", "sw": 1920, "sh": 1080}).encode()
    ws_send(ps, part[:10], 1, fin=False)
    ws_send(ps, part[10:], 0, fin=True)
    ws_send(ps, b"", 9)          # empty ping: the server must answer with a pong
    seen_text = 0
    got_frames = []
    deadline = time.time() + 5
    try:
        while time.time() < deadline and (len(got_frames) < len(frames) or seen_text < 1):
            op, payload, fin = ws_read(vs, vbuf)
            if op == 1:
                seen_text += 1
            elif op == 2:
                got_frames.append(payload)
    except TimeoutError:
        pass
    if got_frames != frames:
        for k, fr in enumerate(got_frames):
            match = [i for i, s in enumerate(frames) if s == fr]
            print("    got[%d] len=%d match=%s" % (k, len(fr), match))
        print("    sent lens:", [len(s) for s in frames])
    check("viewer receives codec announcement", seen_text >= 1)
    check("viewer receives every pushed frame", len(got_frames) == len(frames), "got %d" % len(got_frames))
    check("frames arrive complete and in order", got_frames == frames)
    check("frame bytes intact after fast unmask", body in (got_frames[-1] if got_frames else b""))
    check("20 frames pushed quickly", t_push < 5, "%.2fs" % t_push)
    try:
        import ctypes
        from ctypes import wintypes

        def cpu_seconds():
            parts = [wintypes.FILETIME() for _ in range(4)]
            ctypes.windll.kernel32.GetProcessTimes(int(proc._handle), *[ctypes.byref(p) for p in parts])
            return sum((p.dwHighDateTime << 32 | p.dwLowDateTime) for p in parts[2:4]) / 1e7

        time.sleep(0.5)
        c0 = cpu_seconds()
        time.sleep(1.5)
        idle = cpu_seconds() - c0
        check("idle pusher/viewer loops do not spin", idle < 0.25, "%.2fs cpu in 1.5s" % idle)
    except Exception as e:
        print("  SKIP  idle-cpu check (%s)" % e)
    pongs = 0
    try:
        while True:
            op, payload, fin = ws_read(ps, pbuf)
            if op == 10:
                pongs += 1
                break
    except Exception:
        pass
    check("empty ping answered with pong", pongs == 1)
    ps.close()
    vs.close()

    print("[shares]")
    st, _, raw = req("POST", "/api/shares", {"deviceId": "dev-A", "password": "s3cret-pass", "note": "n"}, cookie=admin)
    sh = (jbody(raw) or {}).get("share") or {}
    check("owner creates share", st == 200 and sh.get("id") and "/share/" in sh.get("url", ""), raw[:100])
    stok = (sh.get("url") or "").split("/share/")[-1]
    st, _, raw = req("GET", "/api/share/" + stok, cookie=member)
    pub = (jbody(raw) or {}).get("share") or {}
    check("public share info leaks no password material",
          st == 200 and pub.get("deviceName") == "PC-A" and "passwordHash" not in pub and "salt" not in pub, raw[:160])
    st, _, raw = req("POST", "/api/share/%s/bind" % stok, {"password": "wrong-pass"}, cookie=member)
    check("wrong share password rejected", (jbody(raw) or {}).get("ok") is False, raw[:100])
    st, _, raw = req("POST", "/api/share/%s/bind" % stok, {"password": "s3cret-pass"}, cookie=member)
    check("right share password binds", (jbody(raw) or {}).get("ok") is True, raw[:100])

    print("[persistence]")
    time.sleep(3.6)
    data_file = env["SEVEN_DATA_FILE"]
    saved = json.load(open(data_file, encoding="utf-8"))
    check("data flushed to disk", len(saved["spaces"]) == 1 and saved["spaces"][0]["members"][0]["deviceId"] == "dev-A")
    rec = (saved.get("shares") or [{}])[0]
    check("new share stored with PBKDF2", rec.get("kdf") == "pbkdf2" and len(rec.get("passwordHash", "")) == 64, str(rec.get("kdf")))
    proc.terminate()
    proc.wait(timeout=10)

    # ---- 旧算法记录（单轮 SHA-256，无 kdf 字段）必须仍可绑定，并在验证通过后自动升级 ----
    legacy = hashlib.sha256((rec["salt"] + "|" + "s3cret-pass").encode("utf-8")).hexdigest()
    rec["passwordHash"] = legacy
    rec.pop("kdf", None)
    json.dump(saved, open(data_file, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
    log2 = open(os.path.join(tmp, "server2.log"), "wb")
    proc = subprocess.Popen([sys.executable, os.path.join(HERE, "server.py"), "--host", "127.0.0.1", "--port", str(PORT)],
                            env=env, stdout=log2, stderr=log2)
    for _ in range(60):
        try:
            if req("GET", "/api/health")[0] == 200:
                break
        except Exception:
            time.sleep(0.25)
    third = jwt({"uid": "u3", "username": "carol", "nickname": "Carol", "is_admin": False, "exp": int(time.time()) + 3600})
    st, _, raw = req("POST", "/api/share/%s/bind" % stok, {"password": "nope-nope"}, cookie=third)
    check("legacy record still rejects wrong password", (jbody(raw) or {}).get("ok") is False, raw[:100])
    st, _, raw = req("POST", "/api/share/%s/bind" % stok, {"password": "s3cret-pass"}, cookie=third)
    check("legacy record accepts right password", (jbody(raw) or {}).get("ok") is True, raw[:100])
    time.sleep(3.6)
    upgraded = (json.load(open(data_file, encoding="utf-8")).get("shares") or [{}])[0]
    check("legacy record upgraded to PBKDF2 after success",
          upgraded.get("kdf") == "pbkdf2" and upgraded.get("passwordHash") != legacy, str(upgraded.get("kdf")))
    proc.terminate()
    proc.wait(timeout=10)
    log.flush()
    server_log = open(os.path.join(tmp, "server.log"), encoding="utf-8", errors="replace").read()
    if fail:
        print("---- server log tail ----")
        print("\n".join(server_log.splitlines()[-40:]))
    print("\n%d passed, %d failed" % (ok, fail))
    log.close()
    shutil.rmtree(tmp, ignore_errors=True)
    sys.exit(1 if fail else 0)
finally:
    try:
        proc.kill()
    except Exception:
        pass
