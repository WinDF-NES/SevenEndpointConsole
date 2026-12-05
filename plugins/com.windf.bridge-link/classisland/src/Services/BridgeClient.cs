using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SevenEndpoint.ClassIsland.Services;

/// <summary>
/// Shared client for the local SevenEndpoint Bridge. Resolves the port by
/// probing candidates once and caching the first that answers — the console
/// lets users move the Bridge off the 29527 default (29527 occupied, multi
/// instance…), and a hard-coded default would silently break every consumer.
/// </summary>
public static class BridgeClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private static int? _resolvedPort;
    private static readonly object Gate = new();

    /// <summary>Last JSON error shown by consumers ("未连接" hint etc.).</summary>
    public static bool LastProbeFailed { get; private set; }

    public static async Task<BridgeStatus?> GetStatusAsync()
    {
        // Fast path: a port that answered before keeps answering until the
        // console moves or closes it — one probe instead of N.
        var port = _resolvedPort ?? 0;
        var status = await TryPortAsync(port).ConfigureAwait(true);
        if (status is not null) { LastProbeFailed = false; return status; }

        lock (Gate)
        {
            _resolvedPort = null;
        }
        foreach (var candidate in CandidatePorts())
        {
            status = await TryPortAsync(candidate).ConfigureAwait(true);
            if (status is null) continue;
            lock (Gate) { _resolvedPort = candidate; }
            LastProbeFailed = false;
            return status;
        }
        LastProbeFailed = true;
        return null;
    }

    /// <summary>Probe order: env override, then the shipped defaults. The
    /// 30000/40000 entries mirror the console's own quick-port actions.</summary>
    private static IEnumerable<int> CandidatePorts()
    {
        var raw = Environment.GetEnvironmentVariable("SEVENENDPOINT_BRIDGE_PORT");
        if (int.TryParse(raw, out var env) && env is >= 1024 and <= 65535) yield return env;
        yield return 29527;
        yield return 30000;
        yield return 40000;
    }

    private static async Task<BridgeStatus?> TryPortAsync(int port)
    {
        if (port is < 1024 or > 65535) return null;
        try
        {
            var json = await Http.GetStringAsync($"http://127.0.0.1:{port}/api/status").ConfigureAwait(true);
            var status = JsonSerializer.Deserialize<BridgeStatus>(json, JsonOpts);
            return status is null ? null : status with { Port = port };
        }
        catch
        {
            return null;
        }
    }

    public static string StatusUrl(int port) => $"http://127.0.0.1:{port}/api/status";

    public sealed record BridgeStatus
    {
        [JsonPropertyName("protectionStatus")] public string ProtectionStatus { get; init; } = "";
        [JsonPropertyName("engine")] public string Engine { get; init; } = "";
        [JsonPropertyName("interceptions")] public int Interceptions { get; init; }
        [JsonPropertyName("quarantine")] public int Quarantine { get; init; }
        [JsonPropertyName("scan")] public ScanSnapshot? Scan { get; init; }
        [JsonPropertyName("testNotification")] public TestNotificationSnapshot? TestNotification { get; init; }
        [JsonPropertyName("port")] public int Port { get; init; }
    }

    public sealed record TestNotificationSnapshot
    {
        [JsonPropertyName("id")] public long Id { get; init; }
        [JsonPropertyName("title")] public string Title { get; init; } = "";
        [JsonPropertyName("body")] public string Body { get; init; } = "";
    }

    public sealed record ScanSnapshot
    {
        [JsonPropertyName("active")] public bool Active { get; init; }
        [JsonPropertyName("percent")] public int Percent { get; init; }
        [JsonPropertyName("checked")] public int Checked { get; init; }
        [JsonPropertyName("total")] public int Total { get; init; }
        [JsonPropertyName("threats")] public int Threats { get; init; }
        [JsonPropertyName("source")] public string Source { get; init; } = "";
        [JsonPropertyName("phase")] public string Phase { get; init; } = "";
        [JsonPropertyName("verdict")] public string Verdict { get; init; } = "";
    }
}
