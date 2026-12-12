// Real-browser smoke for the web console: boot, remote-desktop auto start,
// in-place navigation, and teardown of the old page (stream must be closed).
import { spawn } from "node:child_process";
import { createHmac } from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

// The server lives one level up when this script sits in fleet-server/tools/.
const FLEET = process.env.SEVEN_FLEET_DIR || path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const PORT = 24632, BASE = "http://127.0.0.1:" + PORT, SECRET = "web-smoke-secret";
const CHROME = ["C:/Program Files/Google/Chrome/Application/chrome.exe",
  "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe"].find(p => fs.existsSync(p));
const tmp = fs.mkdtempSync(path.join(os.tmpdir(), "sec-web-"));
const sleep = ms => new Promise(r => setTimeout(r, ms));
let ok = 0, fail = 0;
const check = (name, cond, detail = "") => { if (cond) ok++; else fail++; console.log((cond ? "  PASS  " : "  FAIL  ") + name + (cond ? "" : "  " + detail)); };

const b64 = x => Buffer.from(x).toString("base64url");
const jwt = payload => b64(JSON.stringify({ alg: "HS256", typ: "JWT" })) + "." + b64(JSON.stringify(payload)) + "." +
  b64(createHmac("sha256", SECRET).update(b64(JSON.stringify({ alg: "HS256", typ: "JWT" })) + "." + b64(JSON.stringify(payload))).digest());

const server = spawn("python", [path.join(FLEET, "server.py"), "--host", "127.0.0.1", "--port", String(PORT)], {
  env: { ...process.env, SEVEN_SSO_SECRET: SECRET, SEVEN_DATA_FILE: path.join(tmp, "fleet_data.json"), PYTHONIOENCODING: "utf-8" },
  stdio: "ignore" });
const chrome = spawn(CHROME, ["--headless=new", "--remote-debugging-port=9333", "--user-data-dir=" + path.join(tmp, "chrome"),
  "--no-first-run", "--disable-gpu", "--window-size=1280,800", "about:blank"], { stdio: "ignore" });

async function req(method, p, body, cookie) {
  const r = await fetch(BASE + p, { method, headers: { "Content-Type": "application/json", ...(cookie ? { Cookie: "auth_token=" + cookie } : {}) },
    body: body === undefined ? undefined : JSON.stringify(body) });
  return { status: r.status, body: await r.json().catch(() => ({})) };
}

try {
  for (let i = 0; i < 60; i++) { try { if ((await req("GET", "/api/health")).status === 200) break; } catch { } await sleep(250); }
  const admin = jwt({ uid: "u1", username: "boss", nickname: "Boss", is_admin: true, exp: Math.floor(Date.now() / 1000) + 3600 });
  await req("GET", "/api/auth/me", undefined, admin);
  const mine = (await req("GET", "/api/my", undefined, admin)).body;
  const code = mine.space.code;
  const joined = await req("POST", "/api/teams/" + code + "/join", { deviceId: "dev-A", deviceName: "PC-A", pin: mine.space.bindPin });
  check("device bound", joined.status === 200 && joined.body.token, JSON.stringify(joined.body).slice(0, 80));

  let targets = null;
  for (let i = 0; i < 60 && !targets; i++) {
    try { targets = (await (await fetch("http://127.0.0.1:9333/json")).json()).filter(t => t.type === "page"); } catch { }
    if (!targets.length) { targets = null; await sleep(250); }
  }
  const ws = new WebSocket(targets[0].webSocketDebuggerUrl);
  await new Promise(r => ws.addEventListener("open", r));
  let id = 0; const pending = new Map(); const errors = [];
  ws.addEventListener("message", ev => {
    const m = JSON.parse(ev.data);
    if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); }
    if (m.method === "Runtime.exceptionThrown") errors.push("exception: " + (m.params.exceptionDetails.exception?.description || m.params.exceptionDetails.text).slice(0, 160));
    if (m.method === "Log.entryAdded" && m.params.entry.level === "error") errors.push("log: " + m.params.entry.text.slice(0, 160) + " <" + (m.params.entry.url || "") + ">");
    if (m.method === "Runtime.consoleAPICalled" && m.params.type === "error") errors.push("console: " + m.params.args.map(a => a.value ?? a.description ?? "").join(" ").slice(0, 160));
  });
  const cdp = (method, params = {}) => new Promise(r => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
  const evaluate = async expr => (await cdp("Runtime.evaluate", { expression: expr, returnByValue: true })).result?.result?.value;

  await cdp("Runtime.enable"); await cdp("Log.enable"); await cdp("Page.enable");
  const set = await cdp("Network.setCookie", { name: "auth_token", value: admin, url: BASE + "/", path: "/" });
  check("login cookie installed", set.result?.success === true, JSON.stringify(set.result || set.error));

  const viewing = async () => {
    const m = (await req("GET", "/api/my", undefined, admin)).body.members[0] || {};
    return !!m.viewing;
  };

  await cdp("Page.navigate", { url: BASE + "/web/rdp.html?device=dev-A" });
  await sleep(2500);
  let st = JSON.parse(await evaluate("JSON.stringify({page: document.body.getAttribute('data-page'), title: document.title, watch: (document.getElementById('btnWatch')||{}).textContent, status: (document.getElementById('rdpStatus')||{}).textContent, shell: !!window.SE, apiTimeout: typeof AbortController})"));
  check("remote desktop page boots", st.page === "rdp" && st.shell, JSON.stringify(st));
  check("auto start begins watching", /停止|stop/i.test(st.watch || ""), JSON.stringify(st));
  check("viewer stream is live on the server", await viewing(), "members[0].viewing should be true");

  await evaluate("document.querySelector('a.nav-item[data-page=\"devices\"]').click()");
  await sleep(2200);
  st = JSON.parse(await evaluate("JSON.stringify({page: document.body.getAttribute('data-page'), rdpGone: !document.getElementById('rdpStage'), hasContent: !!document.querySelector('.content') && document.querySelector('.content').children.length > 0, url: location.pathname})"));
  check("in-place navigation lands on devices page", st.page === "devices" && st.rdpGone && st.hasContent, JSON.stringify(st));
  check("address bar unchanged (single document)", st.url === "/web/rdp.html", JSON.stringify(st));
  await sleep(600);
  check("old page released its stream after navigation", !(await viewing()), "members[0].viewing should be false");

  await evaluate("window.__seOpen('/web/rdp.html?device=dev-A')");
  await sleep(2500);
  st = JSON.parse(await evaluate("JSON.stringify({page: document.body.getAttribute('data-page'), watch: (document.getElementById('btnWatch')||{}).textContent, canvas: !!document.getElementById('rdpCanvas')})"));
  check("navigating back re-mounts remote desktop", st.page === "rdp" && st.canvas && /停止|stop/i.test(st.watch || ""), JSON.stringify(st));
  check("stream is live again", await viewing());
  await cdp("Page.navigate", { url: BASE + "/web/index.html" });
  await sleep(2000);
  check("full page load releases the stream", !(await viewing()));
  st = JSON.parse(await evaluate("JSON.stringify({page: document.body.getAttribute('data-page'), app: !(document.getElementById('app')||{hidden:true}).hidden})"));
  check("dashboard renders after full load", st.page === "dashboard" && st.app, JSON.stringify(st));

  await cdp("Page.navigate", { url: BASE + "/share/does-not-exist-token" });
  await sleep(1500);
  st = JSON.parse(await evaluate("JSON.stringify({title: document.getElementById('title').textContent, sub: document.getElementById('sub').textContent})"));
  check("dead share link shows a clear message", /失效/.test(st.title), JSON.stringify(st));

  // The deliberately dead share link answers 404 by design; everything else must be clean.
  const real = errors.filter(e => !e.includes("/api/share/does-not-exist-token"));
  check("no script errors in the browser", real.length === 0, real.slice(0, 4).join(" | "));
  ws.close();
} catch (e) {
  fail++; console.log("  FAIL  harness error: " + (e && e.stack || e));
} finally {
  try { chrome.kill(); } catch { }
  try { server.kill(); } catch { }
  await sleep(300);
  console.log("\n%d passed, %d failed", ok, fail);
  fs.rmSync(tmp, { recursive: true, force: true, maxRetries: 3, retryDelay: 200 });
  process.exit(fail ? 1 : 0);
}
