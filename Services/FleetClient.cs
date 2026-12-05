using System.Net.Http.Json;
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
    public sealed class CommandRow
    {
        public string id { get; set; } = "";
        public string text { get; set; } = "";
        public string createdAt { get; set; } = "";
    }

    private static async Task<Reply> Send(string method, string path, object? body = null)
    {
        FleetCloud.EnsureStarted();
        using var req = new HttpRequestMessage(new HttpMethod(method), FleetCloud.BaseUrl + path);
        if (body is not null)
            req.Content = JsonContent.Create(body);
        using var res = await Http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        try { return JsonSerializer.Deserialize<Reply>(text) ?? new(); }
        catch (Exception) { return new Reply { ok = false, error = "云端响应无效" }; }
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

    public static async Task<(bool ok, string[] commands)> PollCommands()
    {
        var path = "/api/commands?code=" + Uri.EscapeDataString(AppSettings.FleetTeamCode)
                   + "&token=" + Uri.EscapeDataString(AppSettings.FleetToken);
        var r = await Send("GET", path);
        return (r.ok, r.commands?.Select(c => c.text).ToArray() ?? Array.Empty<string>());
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
        FleetCloud.EnsureStarted();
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
