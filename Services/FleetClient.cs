using System.Text;
using System.Text.Json;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Fleet client. Every operation is a real HTTP call against FleetCloud.BaseUrl
/// (the live service at sevenep.newera2625.top). The protocol mirrors the
/// SevenEndpoint-Live bundle: direct bind with the account's 6-digit PIN, member
/// token for heartbeat/policy/commands, binary JPEG frames for live view, and
/// the two-sided leave handshake.
/// </summary>
public static class FleetClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private static int _diagHits;

    private sealed class Reply
    {
        public bool ok { get; set; }
        public string error { get; set; } = "";
        public int statusCode { get; set; }   // HTTP status, for membership-invalidation detection
        public string requestId { get; set; } = "";
        public string verificationCode { get; set; } = "";
        public string token { get; set; } = "";
        public string team { get; set; } = "";
        public string code { get; set; } = "";
        public string name { get; set; } = "";
        public string mode { get; set; } = "";
        public bool alreadyJoined { get; set; }
        public bool view { get; set; }               // heartbeat: admin is watching this screen
        public StreamConfig? stream { get; set; }     // heartbeat: capture/encode parameters
        public CommandRow[]? commands { get; set; }
        public PolicyRow? policy { get; set; }
    }
    /// <summary>Capture/encode parameters the server pushes with every heartbeat
    /// (and inside policy.clientConfig.stream). Defaults match the live service.</summary>
    public sealed class StreamConfig
    {
        public string transport { get; set; } = "ws";
        public string videoCodec { get; set; } = "h264";
        public int maxW { get; set; } = 1920;
        public int maxH { get; set; } = 1080;
        public int fps { get; set; } = 24;
        public int bitrateKbps { get; set; } = 2200;
        public int keyframeSec { get; set; } = 2;

        public static StreamConfig Default => new();

        public override string ToString() =>
            $"{maxW}x{maxH}@{fps} {bitrateKbps}kbps gop={keyframeSec}s";
    }

    public sealed class PolicyRow
    {
        public bool enabled { get; set; }
        public string[]? disabledFeatures { get; set; }
        public string[]? blockedApps { get; set; }
        public bool allowScan { get; set; }
        public bool allowCommands { get; set; }
        public bool allowView { get; set; } = true;
        public bool allowControl { get; set; } = true;
        public bool silentMode { get; set; }
        public bool antiKill { get; set; }
        public string quietStart { get; set; } = "";
        public string quietEnd { get; set; } = "";
        public Dictionary<string, System.Text.Json.JsonElement>? clientConfig { get; set; }
        public string note { get; set; } = "";
        public string updatedAt { get; set; } = "";
    }
    public sealed class CommandRow
    {
        public string id { get; set; } = "";
        public string type { get; set; } = "message";
        public string text { get; set; } = "";
        public string createdAt { get; set; } = "";
        public string from { get; set; } = "";
        public Dictionary<string, object>? payload { get; set; }
    }
    private static async Task<Reply> Send(string method, string path, object? body = null)
    {
        // The cloud is now a standalone deployable service. The client never
        // starts an embedded server — it always talks to the configured URL.
        var url = FleetCloud.BaseUrl + path;
        try
        {
            using var req = new HttpRequestMessage(new HttpMethod(method), url);
            if (body is not null)
            {
                // Serialize explicitly: JsonContent.Create relies on runtime
                // reflection over anonymous types, which the single-file /
                // self-contained publish can trim away — silently emitting an
                // empty {} body. StringContent from JsonSerializer.Serialize is
                // deterministic and always carries the real payload.
                var json = JsonSerializer.Serialize(body);
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }
            using var res = await Http.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            if (path.Contains("heartbeat") && _diagHits++ < 3)
                App.DevLog("fleet.client.hb: url=" + url + " status=" + (int)res.StatusCode + " resp=" + text);
            try
            {
                var reply = JsonSerializer.Deserialize<Reply>(text) ?? new();
                reply.statusCode = (int)res.StatusCode;
                return reply;
            }
            catch (Exception) { return new Reply { ok = false, error = "云管理响应无效", statusCode = (int)res.StatusCode }; }
        }
        catch (Exception ex)
        {
            App.DevLog("fleet.client.fail: " + method + " " + url + " -> " + ex.GetType().Name + ": " + ex.Message);
            return new Reply { ok = false, error = ex.Message };
        }
    }

    /// <summary>Client side of the join handshake. Returns the request id;
    /// the verification code is deliberately NOT returned here — the operator
    /// reads it in the cloud console and tells the user, as the real flow.</summary>
    /// <summary>
    /// v1.3 server: join is a direct bind — the bind code plus the 6-digit PIN
    /// shown on the console "My devices" page; the server validates the PIN and
    /// returns the member token immediately (no approval round-trip). Legacy
    /// servers ignore the pin, create a pending request and return only a
    /// requestId, so callers must branch on whether a token came back.
    /// </summary>
    public static async Task<(bool ok, string error, string requestId, string token, string team)> RequestJoin(
        string code, string deviceId, string deviceName, string pin)
    {
        var r = await Send("POST", "/api/teams/" + Uri.EscapeDataString(code.Trim().ToUpperInvariant()) + "/join",
            new { deviceId, deviceName, pin });
        return (r.ok, r.error, r.requestId, r.token, r.team);
    }

    public static async Task<(bool ok, string error, string token, string team)> Verify(
        string code, string requestId, string verificationCode)
    {
        var r = await Send("POST", "/api/teams/" + Uri.EscapeDataString(code.Trim().ToUpperInvariant()) + "/verify",
            new { requestId, code = verificationCode.Trim() });
        return (r.ok, r.error, r.token, r.team);
    }

    /// <summary>
    /// Membership invalidation means the endpoint can no longer be managed:
    /// the team was deleted / the code is dead (404), or the member was removed
    /// so its token was revoked (heartbeat &amp; policy reply with a 401-style
    /// "成员凭证已失效"). Transient failures (timeout, bad JSON, 5xx) carry
    /// none of these markers and are deliberately NOT treated as invalidation.
    /// </summary>
    public static bool IsMembershipInvalid(string error, int statusCode)
        => error.Contains("成员凭证已失效")      // 新版：空间移除成员
           || error.Contains("绑定码无效")        // 新版：404 绑定码无效或空间不存在
           || error.Contains("空间不存在")        // 新版：空间被删除
           || error.Contains("设备不在我的空间内")
           || error.Contains("团队不存在")        // 兼容旧版服务端
           || error.Contains("集控码无效");       // 兼容旧版服务端

    public static async Task<(bool ok, bool view, bool invalidated, StreamConfig? stream)> Heartbeat(string status)
    {
        var r = await Send("POST", "/api/teams/" + Uri.EscapeDataString(AppSettings.FleetTeamCode) + "/heartbeat",
            new { token = AppSettings.FleetToken, status });
        return (r.ok, r.view, IsMembershipInvalid(r.error, r.statusCode), r.stream);
    }

    /// <summary>H.264 push endpoint: /api/teams/&lt;code&gt;/push/&lt;device&gt;?token=…
    /// Same host as the REST base, with http(s) swapped for ws(s).</summary>
    public static Uri? PushUri()
    {
        if (string.IsNullOrEmpty(AppSettings.FleetTeamCode) || string.IsNullOrEmpty(AppSettings.FleetDeviceId)
            || string.IsNullOrEmpty(AppSettings.FleetToken))
            return null;

        var baseUrl = FleetCloud.BaseUrl;
        if (baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            baseUrl = "wss://" + baseUrl[8..];
        else if (baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            baseUrl = "ws://" + baseUrl[7..];

        return new Uri($"{baseUrl.TrimEnd('/')}/api/teams/{Uri.EscapeDataString(AppSettings.FleetTeamCode)}" +
                       $"/push/{Uri.EscapeDataString(AppSettings.FleetDeviceId)}" +
                       $"?token={Uri.EscapeDataString(AppSettings.FleetToken)}");
    }

    /// <summary>
    /// Upload one JPEG frame of the screen for a live-view session.
    ///
    /// Primary path is the binary protocol the live service documents:
    ///   POST /api/teams/&lt;code&gt;/frame/&lt;device&gt;
    ///   Content-Type: image/jpeg
    ///   X-Device-Token / X-Screen-W / X-Screen-H / X-Frame-W / X-Frame-H
    /// Body is the raw JPEG — no base64 inflate, so a 4 fps stream costs a
    /// third less bandwidth than the legacy JSON call.
    ///
    /// The binary reply carries only ok/seq (the server does not repeat the
    /// viewer flag; the heartbeat owns that), so a successful upload reports
    /// view=true and the capture loop keeps running until the next heartbeat
    /// says the viewer left. Servers that predate the binary route answer 404
    /// — those fall back to the legacy JSON frame call, which does return view.
    /// </summary>
    public static async Task<(bool ok, bool view, string error)> UploadFrame(byte[] jpeg, int w, int h, int sw, int sh)
    {
        var code = Uri.EscapeDataString(AppSettings.FleetTeamCode);
        // No device id means the binary path cannot address this endpoint; the
        // legacy call carries identity in the body instead.
        if (!string.IsNullOrEmpty(AppSettings.FleetDeviceId))
        {
            var device = Uri.EscapeDataString(AppSettings.FleetDeviceId);
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post,
                    FleetCloud.BaseUrl + "/api/teams/" + code + "/frame/" + device);
                req.Headers.TryAddWithoutValidation("X-Device-Token", AppSettings.FleetToken);
                req.Headers.TryAddWithoutValidation("X-Screen-W", sw.ToString());
                req.Headers.TryAddWithoutValidation("X-Screen-H", sh.ToString());
                req.Headers.TryAddWithoutValidation("X-Frame-W", w.ToString());
                req.Headers.TryAddWithoutValidation("X-Frame-H", h.ToString());
                var content = new ByteArrayContent(jpeg);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
                req.Content = content;

                using var res = await Http.SendAsync(req);
                var text = await res.Content.ReadAsStringAsync();
                if ((int)res.StatusCode == 200)
                {
                    bool ok = true;
                    try
                    {
                        using var doc = JsonDocument.Parse(text);
                        if (doc.RootElement.TryGetProperty("ok", out var okEl))
                            ok = okEl.ValueKind != JsonValueKind.False;
                    }
                    catch { }
                    return (ok, true, ok ? "" : text);
                }
                // 404/405 -> this server has no binary route yet; use the legacy call.
                if ((int)res.StatusCode != 404 && (int)res.StatusCode != 405)
                    return (false, false, "HTTP " + (int)res.StatusCode + " " + text);
            }
            catch (Exception ex)
            {
                App.DevLog("fleet.client.frame EX: " + ex.Message);
                return (false, false, ex.Message);
            }
        }

        var legacy = await Send("POST", "/api/teams/" + code + "/frame",
            new { token = AppSettings.FleetToken, img = Convert.ToBase64String(jpeg), w, h, sw, sh });
        return (legacy.ok, legacy.view, legacy.error);
    }

    public static async Task<(bool ok, CommandRow[] commands)> PollCommands()
    {
        var path = "/api/commands?code=" + Uri.EscapeDataString(AppSettings.FleetTeamCode)
                   + "&token=" + Uri.EscapeDataString(AppSettings.FleetToken);
        var r = await Send("GET", path);
        return (r.ok, r.commands ?? Array.Empty<CommandRow>());
    }

    /// <summary>Report the outcome of an executed command back to the cloud so
    /// the operator sees a delivery receipt in the history table.</summary>
    public static async Task<bool> ReportCommandResult(string id, string result, string status = "done")
        => (await Send("POST", "/api/commands/result",
            new { code = AppSettings.FleetTeamCode, token = AppSettings.FleetToken,
                  id, result, status })).ok;

    /// <summary>Pull the current fleet policy for this team. The server returns
    /// the full policy object (feature toggles, app blacklist, global switches).
    /// The member token is required — knowing just the team code must not be
    /// enough to read remote configuration.</summary>
    public static async Task<(bool ok, PolicyRow? policy, bool invalidated)> GetPolicy()
    {
        var r = await Send("GET", "/api/teams/" + Uri.EscapeDataString(AppSettings.FleetTeamCode) + "/policy?token="
                           + Uri.EscapeDataString(AppSettings.FleetToken));
        return (r.ok, r.policy, IsMembershipInvalid(r.error, r.statusCode));
    }

    /// <summary>Step 1 of leaving a team: file a leave request. Like joining,
    /// the verification code only ever exists on the admin console — the user
    /// must ask the operator for it, so leaving is a two-sided handshake.</summary>
    public static async Task<(bool ok, string error, string requestId)> RequestLeave()
    {
        if (string.IsNullOrEmpty(AppSettings.FleetTeamCode)) return (false, "未接入云管理", "");
        var r = await Send("POST", "/api/teams/" + Uri.EscapeDataString(AppSettings.FleetTeamCode) + "/leave-request",
            new { token = AppSettings.FleetToken });
        return (r.ok, r.error, r.requestId);
    }

    /// <summary>Step 2 of leaving: confirm with the code the admin read from
    /// the console. Success means the membership (and the token) is gone.</summary>
    public static async Task<(bool ok, string error)> VerifyLeave(string requestId, string verificationCode)
    {
        if (string.IsNullOrEmpty(AppSettings.FleetTeamCode)) return (false, "未接入云管理");
        var r = await Send("POST", "/api/teams/" + Uri.EscapeDataString(AppSettings.FleetTeamCode) + "/leave-verify",
            new { token = AppSettings.FleetToken, requestId, code = verificationCode.Trim() });
        return (r.ok, r.error);
    }
}
