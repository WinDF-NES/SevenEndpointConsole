using System.Text;
using System.Text.Json;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Fleet client. Every operation is a real HTTP call against FleetCloud.BaseUrl
/// (loopback in this local build). When the central service exists, only the
/// base URL and a token scheme need to change — the page keeps using the same
/// methods and the same join/verify handshake.
/// </summary>
public static class FleetClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private static int _diagHits;

    private sealed class Reply
    {
        public bool ok { get; set; }
        public string error { get; set; } = "";
        public string requestId { get; set; } = "";
        public string verificationCode { get; set; } = "";
        public string token { get; set; } = "";
        public string team { get; set; } = "";
        public string code { get; set; } = "";
        public string name { get; set; } = "";
        public string mode { get; set; } = "";
        public bool alreadyJoined { get; set; }
        public JoinRequestRow[]? requests { get; set; }
        public MemberRow[]? members { get; set; }
        public CommandRow[]? commands { get; set; }
        public PolicyRow? policy { get; set; }
    }
    public sealed class PolicyRow
    {
        public bool enabled { get; set; }
        public string[]? disabledFeatures { get; set; }
        public string[]? blockedApps { get; set; }
        public bool allowScan { get; set; }
        public bool allowCommands { get; set; }
        public bool silentMode { get; set; }
        public string note { get; set; } = "";
        public string updatedAt { get; set; } = "";
    }
    /// <summary>A structured command delivered from the cloud.</summary>
    public sealed class CommandRow
    {
        public string id { get; set; } = "";
        public string type { get; set; } = "message";
        public string text { get; set; } = "";
        public string createdAt { get; set; } = "";
        public string from { get; set; } = "";
        public Dictionary<string, object>? payload { get; set; }
    }
    public sealed class JoinRequestRow
    {
        public string id { get; set; } = "";
        public string deviceId { get; set; } = "";
        public string deviceName { get; set; } = "";
        public string verificationCode { get; set; } = "";
        public string createdAt { get; set; } = "";
        public string status { get; set; } = "";
    }
    public sealed class MemberRow
    {
        public string deviceId { get; set; } = "";
        public string deviceName { get; set; } = "";
        public string joinedAt { get; set; } = "";
        public string lastSeen { get; set; } = "";
        public string status { get; set; } = "";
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
            try { return JsonSerializer.Deserialize<Reply>(text) ?? new(); }
            catch (Exception) { return new Reply { ok = false, error = "云端响应无效" }; }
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
    public static async Task<(bool ok, string error, string requestId, string team)> RequestJoin(
        string code, string deviceId, string deviceName)
    {
        var r = await Send("POST", "/api/teams/" + Uri.EscapeDataString(code.Trim().ToUpperInvariant()) + "/join",
            new { deviceId, deviceName });
        return (r.ok, r.error, r.requestId, r.team);
    }

    public static async Task<(bool ok, string error, string token, string team)> Verify(
        string code, string requestId, string verificationCode)
    {
        var r = await Send("POST", "/api/teams/" + Uri.EscapeDataString(code.Trim().ToUpperInvariant()) + "/verify",
            new { requestId, code = verificationCode.Trim() });
        return (r.ok, r.error, r.token, r.team);
    }

    public static async Task<bool> Heartbeat(string status)
    {
        var r = await Send("POST", "/api/teams/" + Uri.EscapeDataString(AppSettings.FleetTeamCode) + "/heartbeat",
            new { token = AppSettings.FleetToken, status });
        return r.ok;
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
    /// the full policy object (feature toggles, app blacklist, global switches).</summary>
    public static async Task<(bool ok, PolicyRow? policy)> GetPolicy()
    {
        var r = await Send("GET", "/api/teams/" + Uri.EscapeDataString(AppSettings.FleetTeamCode) + "/policy");
        return (r.ok, r.policy);
    }

    public static async Task Leave()
    {
        if (string.IsNullOrEmpty(AppSettings.FleetTeamCode)) return;
        await Send("POST", "/api/teams/" + Uri.EscapeDataString(AppSettings.FleetTeamCode) + "/leave",
            new { token = AppSettings.FleetToken });
    }

    // ---- admin (local cloud console) ----
    public static async Task<(bool ok, string error, string code)> CreateTeam(string name)
    {
        var r = await Send("POST", "/api/teams", new { name });
        return (r.ok, r.error, r.code);
    }

    public sealed class TeamRow
    {
        // UI-facing PascalCase; JSON from the local cloud is lower-case, so
        // map explicitly (Web defaults to camelCase only under specific setups).
        [System.Text.Json.Serialization.JsonPropertyName("code")]
        public string Code { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string Name { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("members")]
        public int Members { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("pending")]
        public int Pending { get; set; }
    }

    public static async Task<TeamRow[]> Teams()
    {
        try
        {
            var text = await Http.GetStringAsync(FleetCloud.BaseUrl + "/api/teams");
            return JsonSerializer.Deserialize<TeamRow[]>(text) ?? Array.Empty<TeamRow>();
        }
        catch (Exception) { return Array.Empty<TeamRow>(); }
    }

    public static async Task<(bool ok, string error, string name, JoinRequestRow[] requests, MemberRow[] members)> TeamDetail(string code)
    {
        var r = await Send("GET", "/api/teams/" + Uri.EscapeDataString(code));
        return (r.ok, r.error, r.name, r.requests ?? Array.Empty<JoinRequestRow>(), r.members ?? Array.Empty<MemberRow>());
    }

    public static async Task<bool> Reject(string code, string requestId)
    {
        var r = await Send("POST", "/api/teams/" + Uri.EscapeDataString(code) + "/reject", new { requestId });
        return r.ok;
    }

    public static async Task<bool> RemoveMember(string code, string deviceId)
    {
        var r = await Send("POST", "/api/teams/" + Uri.EscapeDataString(code) + "/remove", new { deviceId });
        return r.ok;
    }

    public static async Task<(bool ok, string error)> SendCommand(string code, string text)
    {
        var r = await Send("POST", "/api/teams/" + Uri.EscapeDataString(code) + "/commands",
            new { token = "", text });
        return (r.ok, r.error);
    }
}
