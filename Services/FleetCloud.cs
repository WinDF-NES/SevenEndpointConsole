using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Local stand-in for the central fleet service. It is a real HTTP server on
/// loopback (127.0.0.1:29531) — the console client talks to it with HttpClient
/// exactly as it will talk to the cloud later, so swapping BaseUrl is the only
/// change needed when a real backend exists. Data is a small JSON file in
/// LocalAppData; no account, no external network, no dependency.
/// </summary>
public static class FleetCloud
{
    public const int Port = 29531;
    /// <summary>The cloud endpoint the client talks to. Hard-locked to the
    /// deployment const — the address cannot be changed from the UI, settings
    /// file or a policy. The single exception is the integration harness, which
    /// points the real client at a throwaway server with
    /// <c>SEVENENDPOINT_FLEET_URL</c>; the variable is unset in normal use.</summary>
    public static string BaseUrl => _baseOverride ?? AppSettings.DefaultFleetServerUrl;

    private static readonly string? _baseOverride = ReadBaseOverride();

    private static string? ReadBaseOverride()
    {
        try
        {
            var v = Environment.GetEnvironmentVariable("SEVENENDPOINT_FLEET_URL");
            return string.IsNullOrWhiteSpace(v) ? null : v.Trim().TrimEnd('/');
        }
        catch (Exception) { return null; }
    }
    /// <summary>The endpoint is a public domain, never loopback, so the embedded
    /// fallback server is never started.</summary>
    public static bool IsLocal => false;

    private static readonly object Gate = new();
    private static TcpListener? _listener;
    private static CloudData _data = new();
    private static string DataPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SevenEndpoint", "FleetCloud.json");

    public static bool Running => _listener is not null;

    public static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_listener is not null) return;
            Load();
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, Port);
                _listener.Start();
                _ = Task.Run(ServeLoop);
            }
            catch (Exception)
            {
                _listener = null; // another process owns the port; client will report it
            }
        }
    }

    private static void Load()
    {
        try
        {
            if (File.Exists(DataPath))
                _data = JsonSerializer.Deserialize<CloudData>(File.ReadAllText(DataPath)) ?? new();
        }
        catch (Exception) { _data = new(); }
        _data.Teams ??= new();
        _data.Commands ??= new();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DataPath)!);
            File.WriteAllText(DataPath, JsonSerializer.Serialize(_data));
        }
        catch (Exception) { }
    }

    // ---------------------------------------------------------------- server
    private static async Task ServeLoop()
    {
        while (true)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(); }
            catch (ObjectDisposedException) { return; }
            catch (Exception) { return; }
            _ = Task.Run(() => Handle(client));
        }
    }

    private static async Task Handle(TcpClient client)
    {
        try
        {
            client.ReceiveTimeout = 8000;
            client.SendTimeout = 8000;
            using var stream = client.GetStream();
            var raw = new StringBuilder();
            var buf = new byte[8192];
            // Read until the blank line that ends the headers.
            while (!raw.ToString().Contains("\r\n\r\n"))
            {
                var n = await stream.ReadAsync(buf);
                if (n == 0) return;
                raw.Append(Encoding.UTF8.GetString(buf, 0, n));
                if (raw.Length > 1024 * 1024) return;
            }
            var text = raw.ToString();
            var head = text[..text.IndexOf("\r\n\r\n", StringComparison.Ordinal)];
            var lines = head.Split("\r\n");
            var parts = lines[0].Split(' ');
            if (parts.Length < 2) return;
            var method = parts[0].ToUpperInvariant();
            var path = parts[1];

            var contentLength = 0;
            foreach (var line in lines.Skip(1))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(line["Content-Length:".Length..].Trim(), out contentLength);
            }
            var bodyStart = text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
            var body = "";
            if (contentLength > 0)
            {
                var extra = text.Length - bodyStart;
                var ms = new MemoryStream();
                if (extra > 0) ms.Write(Encoding.UTF8.GetBytes(text[bodyStart..]));
                while (ms.Length < contentLength)
                {
                    var n = await stream.ReadAsync(buf);
                    if (n == 0) break;
                    ms.Write(buf, 0, n);
                }
                body = Encoding.UTF8.GetString(ms.ToArray(), 0, (int)Math.Min(ms.Length, contentLength));
            }

            var (status, payload, html) = Route(method, path, body);
            var bytes = Encoding.UTF8.GetBytes(payload);
            var statusText = status == 200 ? "OK" : status == 404 ? "Not Found" : "Bad Request";
            var response = $"HTTP/1.1 {status} {statusText}\r\n" +
                           $"Content-Type: {(html ? "text/html; charset=utf-8" : "application/json; charset=utf-8")}\r\n" +
                           $"Content-Length: {bytes.Length}\r\n" +
                           "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response));
            await stream.WriteAsync(bytes);
        }
        catch (Exception ex)
        {
            try
            {
                var msg = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = false, error = ex.Message }));
                await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 500 Error\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {msg.Length}\r\nConnection: close\r\n\r\n"));
                await client.GetStream().WriteAsync(msg);
            }
            catch (Exception) { }
        }
        finally { client.Dispose(); }
    }

    private static (int, string, bool) Route(string method, string path, string body)
    {
        // The browser-side admin console lives at the root of the local server.
        if (method == "GET" && (path == "/" || path == "/index.html"))
            return (200, AdminHtml, true);

        if (method == "GET" && path == "/api/health")
            return Ok(new { ok = true, mode = "local", port = Port, teams = _data.Teams.Count });

        // admin: list / create teams
        if (method == "GET" && path == "/api/teams")
        {
            lock (Gate)
                return Ok(_data.Teams.Select(t => new
                {
                    code = t.Code, name = t.Name, createdAt = t.CreatedAt,
                    members = t.Members.Count, pending = t.Requests.Count(r => r.Status == "pending"),
                }).ToArray());
        }
        if (method == "POST" && path == "/api/teams")
        {
            var name = JsonString(body, "name");
            if (string.IsNullOrWhiteSpace(name)) return Bad("云管理名称不能为空");
            lock (Gate)
            {
                var team = new Team
                {
                    Code = NewCode(), Name = name.Trim(),
                    CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                };
                _data.Teams.Add(team);
                Save();
                return Ok(new { ok = true, code = team.Code, name = team.Name });
            }
        }

        // split: /api/teams/{code}/...
        if (path.StartsWith("/api/teams/", StringComparison.Ordinal))
        {
            var rest = path["/api/teams/".Length..];
            var slash = rest.IndexOf('/');
            var code = (slash < 0 ? rest : rest[..slash]).ToUpperInvariant();
            var action = slash < 0 ? "" : rest[(slash + 1)..];

            if (method == "GET" && action == "")
            {
                lock (Gate)
                {
                    var t = _data.Teams.FirstOrDefault(x => x.Code == code);
                    if (t is null) return NotFound("团队不存在");
                    // Verification codes are intentionally visible here: this is
                    // the "cloud side" where the operator reads them out to the
                    // client user, exactly as the real flow will work.
                    return Ok(new
                    {
                        ok = true, code = t.Code, name = t.Name, createdAt = t.CreatedAt,
                        requests = t.Requests.Select(r => new
                        {
                            id = r.Id, deviceId = r.DeviceId, deviceName = r.DeviceName,
                            verificationCode = r.VerificationCode, createdAt = r.CreatedAt, status = r.Status,
                        }).ToArray(),
                        members = t.Members.Select(m => new
                        {
                            deviceId = m.DeviceId, deviceName = m.DeviceName,
                            joinedAt = m.JoinedAt, lastSeen = m.LastSeen, status = m.StatusText,
                        }).ToArray(),
                    });
                }
            }
            if (method == "POST" && action == "join")
            {
                var deviceId = JsonString(body, "deviceId");
                var deviceName = JsonString(body, "deviceName");
                if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(deviceName))
                    return Bad("设备信息不完整");
                lock (Gate)
                {
                    var t = _data.Teams.FirstOrDefault(x => x.Code == code);
                    if (t is null) return NotFound("集控码无效");
                    if (t.Members.Any(m => m.DeviceId == deviceId))
                        return Ok(new { ok = true, alreadyJoined = true });
                    // Rejoin replaces an older pending request from the same device.
                    t.Requests.RemoveAll(r => r.DeviceId == deviceId && r.Status == "pending");
                    var req = new JoinRequest
                    {
                        Id = Guid.NewGuid().ToString("N"), DeviceId = deviceId,
                        DeviceName = deviceName.Trim(), VerificationCode = NewDigits(6),
                        CreatedAt = DateTime.Now.ToString("HH:mm:ss"), Status = "pending",
                    };
                    t.Requests.Add(req);
                    Save();
                    return Ok(new { ok = true, requestId = req.Id, team = t.Name });
                }
            }
            if (method == "POST" && action == "verify")
            {
                var requestId = JsonString(body, "requestId");
                var codeIn = JsonString(body, "code");
                lock (Gate)
                {
                    var t = _data.Teams.FirstOrDefault(x => x.Code == code);
                    if (t is null) return NotFound("团队不存在");
                    var req = t.Requests.FirstOrDefault(r => r.Id == requestId);
                    if (req is null) return Bad("加入请求不存在，请重新发送");
                    if (req.Status != "pending") return Bad("该请求已处理");
                    if (!string.Equals(req.VerificationCode, codeIn, StringComparison.OrdinalIgnoreCase))
                        return Bad("验证码不正确");
                    var token = Guid.NewGuid().ToString("N");
                    req.Status = "approved";
                    t.Members.Add(new Member
                    {
                        DeviceId = req.DeviceId, DeviceName = req.DeviceName,
                        Token = token, JoinedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                        LastSeen = DateTime.Now.ToString("HH:mm:ss"), StatusText = "在线",
                    });
                    Save();
                    return Ok(new { ok = true, token = token, deviceId = req.DeviceId, team = t.Name });
                }
            }
            if (method == "POST" && action == "reject")
            {
                var requestId = JsonString(body, "requestId");
                lock (Gate)
                {
                    var t = _data.Teams.FirstOrDefault(x => x.Code == code);
                    var req = t?.Requests.FirstOrDefault(r => r.Id == requestId);
                    if (req is null) return NotFound("请求不存在");
                    req.Status = "rejected";
                    Save();
                    return Ok(new { ok = true });
                }
            }
            if (method == "POST" && action == "heartbeat")
            {
                var token = JsonString(body, "token");
                var status = JsonString(body, "status");
                lock (Gate)
                {
                    var t = _data.Teams.FirstOrDefault(x => x.Code == code);
                    var m = t?.Members.FirstOrDefault(x => x.Token == token && token.Length > 0);
                    if (m is null) return Ok(new { ok = false, error = "成员凭证已失效" });
                    m.LastSeen = DateTime.Now.ToString("HH:mm:ss");
                    m.StatusText = string.IsNullOrWhiteSpace(status) ? "在线" : status;
                    Save();
                    return Ok(new { ok = true });
                }
            }
            if (method == "POST" && action == "commands")
            {
                var token = JsonString(body, "token");
                var text = JsonString(body, "text");
                if (string.IsNullOrWhiteSpace(text)) return Bad("命令不能为空");
                lock (Gate)
                {
                    var t = _data.Teams.FirstOrDefault(x => x.Code == code);
                    // The browser console on this machine has no member token;
                    // local simulation allows the admin (empty token) to send.
                    if (t is null || (token.Length > 0 && !t.Members.Any(m => m.Token == token)))
                        return Bad("无权向该设备下发命令");
                    _data.Commands.Add(new CommandRow
                    {
                        Id = Guid.NewGuid().ToString("N"), TeamCode = code,
                        Text = text.Trim(), CreatedAt = DateTime.Now.ToString("HH:mm:ss"),
                    });
                    Save();
                    return Ok(new { ok = true });
                }
            }
            if (method == "POST" && action == "leave")
            {
                var token = JsonString(body, "token");
                lock (Gate)
                {
                    var t = _data.Teams.FirstOrDefault(x => x.Code == code);
                    t?.Members.RemoveAll(m => m.Token == token && token.Length > 0);
                    Save();
                    return Ok(new { ok = true });
                }
            }
            if (method == "POST" && action == "remove")
            {
                var deviceId = JsonString(body, "deviceId");
                lock (Gate)
                {
                    var t = _data.Teams.FirstOrDefault(x => x.Code == code);
                    t?.Members.RemoveAll(m => m.DeviceId == deviceId);
                    Save();
                    return Ok(new { ok = true });
                }
            }
        }

        // client: pending commands since a cursor
        if (method == "GET" && path.StartsWith("/api/commands", StringComparison.Ordinal))
        {
            var q = ParseQuery(path);
            var code = q.GetValueOrDefault("code") ?? "";
            var token = q.GetValueOrDefault("token") ?? "";
            lock (Gate)
            {
                var t = _data.Teams.FirstOrDefault(x => x.Code == code.ToUpperInvariant());
                var m = t?.Members.FirstOrDefault(x => x.Token == token && token.Length > 0);
                if (m is null) return Ok(new { ok = false, commands = Array.Empty<object>() });
                var list = _data.Commands
                    .Where(c => c.TeamCode == t!.Code && !c.DeliveredTo.Contains(m.DeviceId))
                    .Select(c => new { id = c.Id, text = c.Text, createdAt = c.CreatedAt })
                    .ToArray();
                // Mark delivered at poll time, not at heartbeat: otherwise a
                // heartbeat sent just before the poll would swallow the command.
                foreach (var c in _data.Commands.Where(c => c.TeamCode == t!.Code && !c.DeliveredTo.Contains(m.DeviceId)))
                    c.DeliveredTo.Add(m.DeviceId);
                if (list.Length > 0) Save();
                return Ok(new { ok = true, commands = list });
            }
        }
        return NotFound("未知接口");
    }

    private static (int, string, bool) Ok(object value) => (200, JsonSerializer.Serialize(value), false);
    private static (int, string, bool) Bad(string error) => (400, JsonSerializer.Serialize(new { ok = false, error }), false);
    private static (int, string, bool) NotFound(string error) => (404, JsonSerializer.Serialize(new { ok = false, error }), false);

    private static string JsonString(string body, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(name, out var v) &&
                v.ValueKind == JsonValueKind.String)
                return v.GetString() ?? "";
        }
        catch (Exception) { }
        return "";
    }

    private static Dictionary<string, string> ParseQuery(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = path.IndexOf('?');
        if (i < 0) return result;
        foreach (var pair in path[(i + 1)..].Split('&'))
        {
            var j = pair.IndexOf('=');
            if (j <= 0) continue;
            result[Uri.UnescapeDataString(pair[..j])] = Uri.UnescapeDataString(pair[(j + 1)..]);
        }
        return result;
    }

    private static string NewCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var bytes = RandomNumberGenerator.GetBytes(6);
        return new string(bytes.Select(b => alphabet[b % alphabet.Length]).ToArray());
    }

    private static string NewDigits(int n)
    {
        var bytes = RandomNumberGenerator.GetBytes(n);
        return new string(bytes.Select(b => (char)('0' + b % 10)).ToArray());
    }

    // ------------------------------------------------------------- data model
    private sealed class CloudData
    {
        public List<Team> Teams { get; set; } = new();
        public List<CommandRow> Commands { get; set; } = new();
    }
    private sealed class Team
    {
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public List<JoinRequest> Requests { get; set; } = new();
        public List<Member> Members { get; set; } = new();
    }
    private sealed class JoinRequest
    {
        public string Id { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string VerificationCode { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public string Status { get; set; } = "pending";
    }
    private sealed class Member
    {
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string Token { get; set; } = "";
        public string JoinedAt { get; set; } = "";
        public string LastSeen { get; set; } = "";
        public string StatusText { get; set; } = "在线";
    }
    private sealed class CommandRow
    {
        public string Id { get; set; } = "";
        public string TeamCode { get; set; } = "";
        public string Text { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public List<string> DeliveredTo { get; set; } = new();
    }

    // --------------------------------------------------------- browser console
    private const string AdminHtml = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>SevenEndpoint 云管理（本地模拟）</title>
<style>
:root{color-scheme:dark;--bg:#11151a;--panel:#1a2027;--line:#2b333d;--text:#e8edf2;--muted:#93a0ae;--accent:#4aa8ff;--gold:#eac54f;--danger:#e06666}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text);font:14px/1.6 "Segoe UI","Microsoft YaHei",sans-serif}
.wrap{max-width:1040px;margin:0 auto;padding:32px 24px 64px}
h1{font-size:24px;margin:0 0 4px}h2{font-size:16px;margin:0 0 14px}
.sub{color:var(--muted);font-size:13px;margin-bottom:28px}
.card{background:var(--panel);border:1px solid var(--line);border-radius:12px;padding:20px;margin-bottom:18px}
.row{display:flex;gap:10px;align-items:center;flex-wrap:wrap}
input,button,select{font:inherit;color:var(--text);background:#11161c;border:1px solid var(--line);border-radius:8px;padding:9px 12px;outline:none}
input:focus,select:focus{border-color:var(--accent)}button{cursor:pointer;background:#22303d;border-color:#33465a}
button:hover{background:#2a3b4b}button.primary{background:#1a5c96;border-color:#2878bd;color:white}
code,.code{font:600 20px/1.2 Consolas,monospace;letter-spacing:3px;color:var(--gold)}
.pill{font-size:11px;padding:2px 8px;border-radius:10px;background:#26323e;color:var(--muted)}
table{width:100%;border-collapse:collapse}th,td{text-align:left;padding:9px 8px;border-bottom:1px solid var(--line);font-size:13px}
th{color:var(--muted);font-weight:500}.verify{color:var(--gold);font:700 17px Consolas,monospace;letter-spacing:2px}
.empty{color:var(--muted);padding:12px 0}.note{color:var(--muted);font-size:12px;margin-top:10px}
.danger{color:var(--danger);border-color:#663333}
</style>
</head>
<body><div class="wrap">
<h1>云管理 <span class="pill">本地模拟</span></h1>
<div class="sub">127.0.0.1:29531 · 数据仅保存在本机 · 客户端填入绑定码后，在这里读取验证码并告知客户端</div>

<div class="card">
  <h2>创建云管理</h2>
  <div class="row"><input id="teamName" placeholder="云管理名称，例如：机房 A 区" style="min-width:280px">
  <button class="primary" id="createBtn">创建云管理</button></div>
  <div id="created" class="note"></div>
</div>

<div class="card">
  <h2>云管理列表</h2>
  <div id="teams"><div class="empty">加载中…</div></div>
</div>

<div class="card">
  <h2>云管理详情 · 接入申请 / 设备 / 命令</h2>
  <div class="row"><select id="teamSelect"></select></div>
  <div id="detail" style="margin-top:16px"><div class="empty">选择一个云管理</div></div>
</div>

<script>
const $ = id => document.getElementById(id);
async function api(path, opts={}) {
  const r = await fetch(path, {headers:{'Content-Type':'application/json'}, ...opts});
  return await r.json();
}
async function refreshTeams(){
  const d = await api('/api/teams');
  const sel = $('teamSelect'); const old = sel.value;
  sel.innerHTML = (d||[]).map(t=>`<option value="${t.code}">${t.name} · ${t.code} · ${t.members} 成员 / ${t.pending} 待审</option>`).join('');
  if(old && (d||[]).some(t=>t.code===old)) sel.value=old;
  $('teams').innerHTML = (d&&d.length) ? `<table><tr><th>云管理</th><th>绑定码</th><th>设备</th><th>待审</th><th>创建于</th></tr>`+
    d.map(t=>`<tr><td>${t.name}</td><td class="code">${t.code}</td><td>${t.members}</td><td>${t.pending}</td><td>${t.createdAt}</td></tr>`).join('')+`</table>`
    : '<div class="empty">还没有云管理，先创建一个。</div>';
  if(sel.value) detail(sel.value); else $('detail').innerHTML='<div class="empty">选择一个云管理</div>';
}
async function detail(code){
  const d = await api('/api/teams/'+code);
  if(!d.ok){ $('detail').innerHTML='<div class="empty">'+d.error+'</div>'; return; }
  const reqs = (d.requests||[]).filter(r=>r.status==='pending');
  const requestHtml = reqs.length ? `<table><tr><th>设备</th><th>验证码</th><th>时间</th><th></th></tr>`+
    reqs.map(r=>`<tr><td>${r.deviceName}</td><td class="verify">${r.verificationCode}</td><td>${r.createdAt}</td><td><button onclick="reject('${code}','${r.id}')">拒绝</button></td></tr>`).join('')+`</table>`
    : '<div class="empty">暂无待处理加入请求</div>';
  const members = (d.members||[]).length ? `<table><tr><th>设备</th><th>状态</th><th>加入时间</th><th>最后心跳</th><th></th></tr>`+
    d.members.map(m=>`<tr><td>${m.deviceName}</td><td>${m.status}</td><td>${m.joinedAt}</td><td>${m.lastSeen}</td><td><button class="danger" onclick="remove('${code}','${m.deviceId}')">移除</button></td></tr>`).join('')+`</table>`
    : '<div class="empty">还没有成员</div>';
  $('detail').innerHTML = `<div class="row" style="margin-bottom:14px"><span>绑定码</span><span class="code">${d.code}</span><span class="pill">${d.name}</span></div>`+
    `<h2>待处理加入请求 <span class="pill">验证码给客户端输入</span></h2>${requestHtml}`+
    `<h2 style="margin-top:22px">成员</h2>${members}`+
    `<h2 style="margin-top:22px">下发命令</h2><div class="row"><input id="cmdText" placeholder="例如：立即扫描 / 锁定屏幕" style="min-width:300px">
     <button class="primary" onclick="sendCmd('${code}')">发送命令</button></div>`;
}
$('createBtn').onclick = async () => {
  const d = await api('/api/teams',{method:'POST',body:JSON.stringify({name:$('teamName').value})});
  if(d.ok){ $('created').innerHTML = `云管理创建成功，绑定码：<span class="code">${d.code}</span> — 在控制台客户端输入此码`; $('teamName').value=''; refreshTeams(); }
  else $('created').textContent = d.error || '创建失败';
};
$('teamSelect').onchange = e => detail(e.target.value);
async function reject(code,id){ await api('/api/teams/'+code+'/reject',{method:'POST',body:JSON.stringify({requestId:id})}); detail(code); }
async function remove(code,id){ await api('/api/teams/'+code+'/remove',{method:'POST',body:JSON.stringify({deviceId:id})}); refreshTeams(); }
async function sendCmd(code){ const t=$('cmdText').value; if(!t)return; const d=await api('/api/teams/'+code+'/commands',{method:'POST',body:JSON.stringify({token:'',text:t})}); if(!d.ok) alert(d.error); else $('cmdText').value=''; }
refreshTeams(); setInterval(refreshTeams, 5000);
</script>
</div></body></html>
""";
}
