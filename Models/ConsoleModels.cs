using System.Text.Json;
using System.Text.Json.Serialization;

namespace SevenEndpoint.Console.Models;

/// <summary>GET /api/state payload.</summary>
public sealed class ApiState
{
    [JsonPropertyName("settings")]
    public SettingsPayload? Settings { get; set; }

    [JsonPropertyName("notifications")]
    public List<NotificationItem>? Notifications { get; set; }

    [JsonPropertyName("interceptions")]
    public List<InterceptionItem>? Interceptions { get; set; }

    /// <summary>SevenAgent ETA event stream: newest first, at most 300 entries.
    /// The engine keeps a ring buffer of them and hands the whole ring over
    /// with every state refresh — a separate page reads this, the dashboard
    /// only reads the counters in <see cref="StatsInfo"/>.</summary>
    [JsonPropertyName("events")]
    public List<AgentEventItem>? Events { get; set; }

    [JsonPropertyName("stats")]
    public StatsInfo? Stats { get; set; }

    [JsonPropertyName("chains")]
    public List<ChainItem>? Chains { get; set; }

    [JsonPropertyName("logs")]
    public List<string>? Logs { get; set; }
}

/// <summary>
/// Flat settings object: scan_model (string) plus arbitrary boolean flags.
/// Kept as JsonElement pairs so unknown flags survive a round trip, like the web client.
/// </summary>
public sealed class SettingsPayload : Dictionary<string, JsonElement>
{
}

public sealed class NotificationItem
{
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("body")] public string? Body { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("pid")] public long? Pid { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("time")] public string? Time { get; set; }
}

public sealed class InterceptionItem
{
    [JsonPropertyName("time_str")] public string? TimeStr { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("threat_type")] public string? ThreatType { get; set; }
    [JsonPropertyName("confidence")] public string? Confidence { get; set; }
    [JsonPropertyName("action")] public string? Action { get; set; }
}

public sealed class StatsInfo
{
    [JsonPropertyName("interception_count")] public int InterceptionCount { get; set; }
    [JsonPropertyName("uptime_sec")] public long UptimeSec { get; set; }

    /// <summary>Total ETA events ever recorded, including the ones that
    /// already rolled out of the 300-entry ring.</summary>
    [JsonPropertyName("event_count")] public int EventCount { get; set; }

    /// <summary>Events that were observed and let through: released
    /// interceptions plus every non-blocking event.</summary>
    [JsonPropertyName("released_count")] public int ReleasedCount { get; set; }

    /// <summary>Threats that were actually stopped: terminated, blocked or
    /// quarantined interceptions plus every blocking event.</summary>
    [JsonPropertyName("blocked_count")] public int BlockedCount { get; set; }
}

/// <summary>
/// One SevenAgent ETA event. The agent (native ETW watcher) sends a JSON line
/// to the engine over a named pipe, the engine turns it into one of these and
/// keeps the latest 300 in a ring buffer.
/// </summary>
public sealed class AgentEventItem
{
    [JsonPropertyName("time")] public string? Time { get; set; }

    /// <summary>Engine-internal unix timestamp. Kept so a consumer can sort
    /// by real time; the console only shows the formatted <see cref="Time"/>.</summary>
    [JsonPropertyName("_ts")] public double Timestamp { get; set; }

    /// <summary>Behaviour name, already mapped to its English label by the
    /// engine ("Suspicious DLL Sideload Chain", …).</summary>
    [JsonPropertyName("event")] public string? Event { get; set; }

    /// <summary>Rule, module and score in one line, truncated to 300 chars
    /// by the engine.</summary>
    [JsonPropertyName("detail")] public string? Detail { get; set; }

    [JsonPropertyName("pid")] public long Pid { get; set; }
    [JsonPropertyName("score")] public int Score { get; set; }

    /// <summary>True when the event produced an actual block.</summary>
    [JsonPropertyName("blocked")] public bool Blocked { get; set; }

    [JsonPropertyName("module")] public string? Module { get; set; }
}

public sealed class ChainItem
{
    [JsonPropertyName("file")] public string? File { get; set; }
    [JsonPropertyName("mtime")] public string? Mtime { get; set; }
}

/// <summary>GET /api/proc?pid=N payload.</summary>
public sealed class ProcInfo
{
    [JsonPropertyName("alive")] public bool Alive { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("cmdline")] public string? Cmdline { get; set; }
    [JsonPropertyName("net")] public List<NetConn>? Net { get; set; }
}

public sealed class NetConn
{
    [JsonPropertyName("proto")] public string? Proto { get; set; }
    [JsonPropertyName("local")] public string? Local { get; set; }
    [JsonPropertyName("remote")] public string? Remote { get; set; }
    [JsonPropertyName("state")] public string? State { get; set; }
}
