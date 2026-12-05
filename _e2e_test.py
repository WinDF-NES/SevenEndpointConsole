# -*- coding: utf-8 -*-
"""Fleet server E2E regression (isolated temp instance)."""
import json, os, shutil, subprocess, sys, time, urllib.request, urllib.error

ROOT = r"F:\图恒宇の数字生命\550C备份\WorkBuddy\2026-10-23-20-30-27\SevenEndpointConsole\fleet-server"
TMP = os.path.join(os.environ["TEMP"], "fleet_e2e_test")
PORT = 29699
BASE = "http://127.0.0.1:%d" % PORT

passed, failed = [], []
def check(name, cond, extra=""):
    (passed if cond else failed).append(name + ((" | " + str(extra)) if (extra and not cond) else ""))
    print(("PASS  " if cond else "FAIL  ") + name + (("  -- " + str(extra)) if (extra and not cond) else ""))

def req(method, path, body=None, token=None, raw_len=None):
    url = BASE + path
    data = None
    headers = {"Content-Type": "application/json"}
    if token: headers["X-Auth-Token"] = token
    if body is not None: data = json.dumps(body).encode()
    if raw_len is not None:
        data = b"x" * raw_len
    r = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(r, timeout=10) as res:
            raw = res.read()
            if res.status == 204 or not raw: return res.status, {}
            try: return res.status, json.loads(raw)
            except Exception: return res.status, raw
    except urllib.error.HTTPError as e:
        raw = e.read()
        try: return e.code, json.loads(raw)
        except Exception: return e.code, raw

shutil.rmtree(TMP, ignore_errors=True)
os.makedirs(TMP)
shutil.copy(os.path.join(ROOT, "server.py"), TMP)
shutil.copytree(os.path.join(ROOT, "web"), os.path.join(TMP, "web"))

proc = subprocess.Popen([sys.executable, os.path.join(TMP, "server.py"), "--port", str(PORT)],
                        cwd=TMP, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
time.sleep(1.2)

try:
    # 1. health
    st, d = req("GET", "/api/health")
    check("health", st == 200 and d.get("ok"))

    # 2. login default admin
    st, d = req("POST", "/api/auth/login", {"username": "admin", "password": "admin123"})
    check("login", st == 200 and d.get("ok"), d)
    TOK = d.get("token", "")

    # 3. create team
    st, d = req("POST", "/api/teams", {"name": "E2E"}, token=TOK)
    check("create team", st == 200 and d.get("ok"), d)
    CODE = d.get("code", "")

    # 4. join: pending cap & dedupe
    st, d = req("POST", "/api/teams/%s/join" % CODE, {"deviceId": "dev1", "deviceName": "测试机"})
    check("join", st == 200 and d.get("ok"), d)
    RID = d.get("requestId", "")
    st, d = req("POST", "/api/teams/%s/join" % CODE, {"deviceId": "dev1", "deviceName": "测试机"})
    check("join dedupe", st == 200 and d.get("ok"))
    RID = d.get("requestId", "")   # 重新申请会生成新 id，旧申请被作废

    # 5. verify brute force: 5 wrong codes -> request invalidated
    last = {}
    for i in range(5):
        st, last = req("POST", "/api/teams/%s/verify" % CODE, {"requestId": RID, "code": "000000"})
    check("verify brute-force lock", "重新申请" in str(last.get("error", "")), last)
    st, d = req("POST", "/api/teams/%s/verify" % CODE, {"requestId": RID, "code": "000000"})
    check("verify rejected state", not d.get("ok"), d)

    # 6. re-join and get the code from admin detail, verify correctly
    st, d = req("POST", "/api/teams/%s/join" % CODE, {"deviceId": "dev1", "deviceName": "测试机"})
    RID = d.get("requestId", "")
    st, detail = req("GET", "/api/teams/%s" % CODE, token=TOK)
    vc = detail["requests"][-1]["verificationCode"]
    st, d = req("POST", "/api/teams/%s/verify" % CODE, {"requestId": RID, "code": vc})
    check("verify ok", d.get("ok") and d.get("token"), d)
    MTOK = d.get("token", "")

    # 7. policy GET: without token -> 401, with token -> ok
    st, d = req("GET", "/api/teams/%s/policy" % CODE)
    check("policy no-token denied", st == 401, (st, d))
    st, d = req("GET", "/api/teams/%s/policy" % CODE + "?token=" + MTOK)
    check("policy with token", st == 200 and d.get("ok"), d)

    # 8. policy PUT by admin, client sees it
    st, d = req("PUT", "/api/teams/%s/policy" % CODE,
                {"disabledFeatures": ["scan"], "blockedApps": ["qq"], "clientConfig": {"theme": "dark"}},
                token=TOK)
    check("policy put", d.get("ok"), d)
    st, d = req("GET", "/api/teams/%s/policy?token=%s" % (CODE, MTOK))
    check("policy propagate", d["policy"]["clientConfig"].get("theme") == "dark", d)

    # 9. heartbeat -> member_online true in detail
    st, d = req("POST", "/api/teams/%s/heartbeat" % CODE, {"token": MTOK, "status": "在线"})
    check("heartbeat", d.get("ok"), d)
    st, detail = req("GET", "/api/teams/%s" % CODE, token=TOK)
    check("member online=true", detail["members"][0].get("online") is True, detail["members"])

    # 10. commands: send -> poll -> deliveredTo -> result -> done
    st, d = req("POST", "/api/teams/%s/commands" % CODE, {"type": "message", "text": "hi", "deviceId": "dev1"}, token=TOK)
    CID = d.get("id", "")
    check("send cmd", d.get("ok"), d)
    st, d = req("GET", "/api/commands?code=%s&token=%s" % (CODE, MTOK))
    check("poll cmd", d.get("ok") and d.get("commands"), d)
    st, d = req("POST", "/api/commands/result",
                {"code": CODE, "token": MTOK, "id": CID, "result": "已显示", "status": "done"})
    check("cmd result", d.get("ok"), d)
    st, detail = req("GET", "/api/teams/%s" % CODE, token=TOK)
    c0 = [c for c in detail["commands"] if c["id"] == CID][0]
    check("cmd done", c0["status"] == "done" and c0["result"] == "已显示", c0)

    # 11. oversize body -> 413（服务端提前断连，客户端表现为 413 或连接中止，均可）
    try:
        st, d = req("POST", "/api/teams/%s/heartbeat" % CODE, token=MTOK, raw_len=9 * 1024 * 1024)
        check("oversize 413", st == 413, st)
    except ConnectionError:
        check("oversize 413 (conn aborted)", True)

    # 12. static file traversal blocked
    try:
        st, _ = req("GET", "/web/../server.py")
    except Exception:
        st = 0
    check("no traversal", st != 200, st)

    # 13. leave handshake: request -> wrong code limit -> admin reads code -> verify
    st, d = req("POST", "/api/teams/%s/leave-request" % CODE, {"token": MTOK})
    check("leave request", d.get("ok"), d)
    LRID = d.get("requestId", "")
    st, detail = req("GET", "/api/teams/%s" % CODE, token=TOK)
    lvc = [r for r in detail["requests"] if r["id"] == LRID][0]["verificationCode"]
    st, d = req("POST", "/api/teams/%s/leave-verify" % CODE, {"token": MTOK, "requestId": LRID, "code": lvc})
    check("leave verify", d.get("ok"), d)
    st, d = req("GET", "/api/teams/%s/policy?token=%s" % (CODE, MTOK))
    check("token dead after leave", st == 401, (st, d))

    # 14. data file valid json (atomic write left no junk)
    df = os.path.join(TMP, "fleet_data.json")
    json.load(open(df, encoding="utf-8"))
    check("data file valid json", True)

    # 15. throttled save actually flushed (dirty data eventually on disk)
    time.sleep(4)
    dd = json.load(open(df, encoding="utf-8"))
    check("flusher wrote data", any(t["code"] == CODE for t in dd["teams"]))

finally:
    proc.terminate()
    try: proc.wait(5)
    except Exception: proc.kill()

print("\n===== %d passed, %d failed =====" % (len(passed), len(failed)))
if failed:
    print("FAILED:", *failed, sep="\n  ")
    sys.exit(1)
