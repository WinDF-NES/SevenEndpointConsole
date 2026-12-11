using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

/// <summary>Serializable snapshot for GET /api/status (ClassIsland / scripts).</summary>
public sealed class BridgeStatus
{
    [JsonPropertyName("app")] public string App { get; set; } = "SevenEndpoint";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("protectionStatus")] public string ProtectionStatus { get; set; } = "";
    [JsonPropertyName("fileProtectStatus")] public string FileProtectStatus { get; set; } = "";
    [JsonPropertyName("interceptions")] public int Interceptions { get; set; }
    [JsonPropertyName("notifications")] public int Notifications { get; set; }
    [JsonPropertyName("quarantine")] public int Quarantine { get; set; }
    [JsonPropertyName("plugins")] public int Plugins { get; set; }
    [JsonPropertyName("engine")] public string Engine { get; set; } = "";
    [JsonPropertyName("uptime")] public string Uptime { get; set; } = "";
    [JsonPropertyName("cpu")] public int Cpu { get; set; }
    [JsonPropertyName("ramPercent")] public int RamPercent { get; set; }
    [JsonPropertyName("recycleBinBytes")] public long RecycleBinBytes { get; set; }
    [JsonPropertyName("autoClean")] public AutoCleanStatus? AutoClean { get; set; }
    /// <summary>Live scan progress (engine / download guard / USB). ClassIsland
    /// polls this to show a real-time notification while any scan runs.</summary>
    [JsonPropertyName("scan")] public ScanStatusSnapshot Scan { get; set; } = new();

    /// <summary>Console-pushed test notification (debug button on the plugin
    /// detail page). ClassIsland's provider shows it once when the id changes.</summary>
    [JsonPropertyName("testNotification")] public TestNotificationSnapshot? TestNotification { get; set; }
}

/// <summary>One debug/test notification queued for the ClassIsland client.
/// Monotonic <see cref="Id"/> lets the client dedupe — it only announces an
/// id it has not shown before.</summary>
public sealed class TestNotificationSnapshot
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("body")] public string Body { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "test";
    /// <summary>0 = info, 2 = warning. Mirrors Class Widgets 2's
    /// NotificationLevel so the debug button can prove the warning colour too;
    /// clients that predate this field simply show the default level.</summary>
    [JsonPropertyName("level")] public int Level { get; set; }
}

/// <summary>Serializable snapshot for GET /api/plugins.</summary>
public sealed class BridgePluginInfo
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("description")] public string Description { get; set; } = "";
}

/// <summary>
/// Localhost integration bridge: the machine-readable side door other apps use
/// to read the console's state and drive it — written for ClassIsland (a
/// ClassIsland plugin can poll <c>/api/status</c> every second and put the
/// protection state on a desktop card, or fire <c>/api/command</c> triggers),
/// but anything on the same machine can call it.
/// <para>
/// Bounded by design: bound to 127.0.0.1 only (never 0.0.0.0), disabled unless
/// the user or a plugin turns it on, and command execution goes through
/// <see cref="PluginActions"/> marshalled onto the UI thread — the exact same
/// pipeline a button click takes, so the bridge cannot do anything a plugin
/// page could not do either.
/// </para>
/// </summary>
public static class PluginBridge
{
    private static readonly object Gate = new();
    private static HttpListener? _listener;
    private static bool _started;

    private static long _testId;
    private static TestNotificationSnapshot? _testNotification;

    /// <summary>Port actually bound by <see cref="Loop"/>. A configured port
    /// blocked by another process (e.g. Windows HTTP.sys reserving 30000) makes
    /// the loop fall back to another candidate; the UI and clients must show
    /// the port that really answers, not the requested one.</summary>
    private static int _boundPort;

    /// <summary>Queues a test notification that the ClassIsland client plugin
    /// picks up on its next /api/status poll. Used by the plugin detail page's
    /// debug section to verify the whole link end-to-end.</summary>
    public static TestNotificationSnapshot PushTestNotification(string title, string body,
        string kind = "test", int level = 0)
    {
        lock (Gate)
        {
            _testNotification = new TestNotificationSnapshot
            {
                Id = Interlocked.Increment(ref _testId),
                Title = string.IsNullOrWhiteSpace(title) ? "SevenEndpoint 测试通知" : title,
                Body = body ?? "",
                Kind = string.IsNullOrWhiteSpace(kind) ? "test" : kind,
                Level = level >= 2 ? 2 : 0,
            };
            return _testNotification;
        }
    }

    /// <summary>Requested port from plugin/user preferences; default 29527.</summary>
    public static int RequestedPort
    {
        get
        {
            var raw = PluginPreferences.Get("bridgePort")
                      ?? AppSettings.PluginOverride("bridgePort")
                      ?? AppSettings.PluginOverride("flag:bridgePort");
            return int.TryParse(raw, out var p) && p is >= 1024 and <= 65535 ? p : 29527;
        }
    }

    /// <summary>Effective port shown to UI/clients. Once the loop has bound a
    /// socket this is the port that actually answers (which may differ from
    /// <see cref="RequestedPort"/> after a fallback).</summary>
    public static int Port => _boundPort > 0 ? _boundPort : RequestedPort;

    /// <summary>Fallback order when the requested port is occupied. The
    /// requested port is always first; shipped defaults follow so a hostile
    /// HTTP.sys reservation on one port does not leave the bridge permanently
    /// offline.</summary>
    private static IEnumerable<int> CandidatePorts()
    {
        yield return RequestedPort;
        foreach (var p in new[] { 29527, 40000, 30001, 29528 })
            if (p != RequestedPort) yield return p;
    }

    public static bool Enabled
        => !AppSettings.Flag("bridge_optout", false)
           && (AppSettings.Flag("bridge", false)
               || AppSettings.Flag("plugin.bridge", false)
               || HasLinkPlugin());

    /// <summary>A bridge-link plugin being enabled is itself an opt-in: its
    /// desktop widgets cannot function without the localhost listener, so an
    /// installed-and-enabled link plugin opens the Bridge automatically.
    /// An explicit user "close Bridge" action is still honoured via the
    /// bridge_optout flag, so this never re-opens a listener the user shut.</summary>
    private static bool HasLinkPlugin()
        => PluginRuntime.Enabled.Any(p =>
               string.Equals(p.Id, "com.windf.bridge-link", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.Id, "com.windf.bridge-link-cw", StringComparison.OrdinalIgnoreCase));

    /// <summary>Starts the listener once per process, on the UI thread's
    /// dispatcher so commands can be marshalled straight back.</summary>
    public static void Start()
    {
        if (!Enabled) return;
        lock (Gate)
        {
            if (_started) return;
            _started = true;
        }
        Task.Run(Loop);
        App.DevLog("bridge start requested on 127.0.0.1:" + RequestedPort);
    }

    /// <summary>Re-evaluates after an overlay refresh: a plugin just flipped
    /// the flag or the port, so restart or stop accordingly.</summary>
    public static void Restart()
    {
        lock (Gate)
        {
            try { _listener?.Stop(); _listener = null; }
            catch (Exception) { }
            _started = false;
            _boundPort = 0;
        }
        Start();
    }

    private static async Task Loop()
    {
        while (_started)
        {
            HttpListener? listener = null;
            bool bound = false;
            foreach (var port in CandidatePorts())
            {
                if (!_started) return;
                try
                {
                    var candidate = new HttpListener();
                    candidate.Prefixes.Add("http://127.0.0.1:" + port + "/");
                    candidate.Start();
                    listener = candidate;
                    lock (Gate) _boundPort = port;
                    bound = true;
                    if (port != RequestedPort)
                        App.DevLog($"bridge requested port {RequestedPort} unavailable; fell back to {port}");
                    App.DevLog("bridge listening on 127.0.0.1:" + port);
                    break;
                }
                catch (Exception ex)
                {
                    App.DevLog($"bridge port {port} unavailable: {ex.Message}");
                }
            }
            if (!bound)
            {
                App.DevLog("bridge failed to bind any candidate port; retrying in 2s");
                await Task.Delay(2000);
                continue;
            }
            var active = listener!;
            lock (Gate) _listener = active;

            try
            {
                while (_started)
                {
                    var ctx = await active.GetContextAsync();
                    _ = Task.Run(() => Handle(ctx));
                }
            }
            catch (Exception)
            {
                // Stop() races Restart()/shutdown: fall out and re-arm if needed.
            }
            finally
            {
                try { active.Close(); } catch (Exception) { }
                lock (Gate) { if (ReferenceEquals(_listener, active)) _listener = null; }
            }

            if (_started) await Task.Delay(2000);
        }
    }

    private static void Handle(HttpListenerContext ctx)
    {
        try
        {
            var path = ctx.Request.Url?.AbsolutePath ?? "/";
            switch (ctx.Request.HttpMethod)
            {
                case "GET" when path is "/" or "/api":
                    WriteJson(ctx, new
                    {
                        app = "SevenEndpoint",
                        bridge = "v1",
                        @ref = "https://github.com/WinDF-NES/SevenEndpointConsole",
                        endpoints = new[]
                        {
                            "GET  /api/status  — protection / load / cleaning / live scan snapshot",
                            "GET  /api/plugins — installed plugin list",
                            "POST /api/command {\"cmd\":\"open:scan\"} — run a plugin action",
                        },
                        actions = new[]
                        {
                            "open:<tag>", "open-plugin:<id>", "open-url:<url>", "set-theme:<mode>",
                            "set-backdrop:<kind>", "set-accent:<#hex>", "set-language:<id>",
                            "set:<key>=<value>", "copy:<bind>", "run:<exe args>", "notify:<title>|<body>",
                            "test-notify:<title>|<body>", "clean-now", "boost-now",
                            "export-csv[:<plugin-id>]", "homepage",
                        },
                    });
                    return;

                case "GET" when path == "/api/status":
                    WriteJson(ctx, Snapshot());
                    return;

                case "GET" when path == "/api/plugins":
                    WriteJson(ctx, PluginRuntime.Installed.Select(p => new BridgePluginInfo
                    {
                        Id = p.Id,
                        Name = p.Name,
                        Version = p.Version,
                        Type = p.Type,
                        Enabled = p.Enabled,
                        Description = p.Description,
                    }).ToList());
                    return;

                case "POST" when path == "/api/command":
                {
                    using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    var raw = reader.ReadToEnd();
                    string? cmd = null;
                    try
                    {
                        using var doc = JsonDocument.Parse(raw);
                        if (doc.RootElement.TryGetProperty("cmd", out var el)
                            && el.ValueKind == JsonValueKind.String) cmd = el.GetString();
                    }
                    catch (Exception)
                    {
                        // Plain text body also accepted: the whole payload is the cmd.
                        cmd = raw.Trim();
                    }
                    if (string.IsNullOrWhiteSpace(cmd))
                    {
                        WriteJson(ctx, new { ok = false, error = "missing cmd" }, 400);
                        return;
                    }
                    // Same-thread rule as buttons: PluginActions touches the
                    // shell (navigation, theme), so it runs on the UI thread.
                    MainWindow.Shell?.DispatcherQueue.TryEnqueue(async () =>
                    {
                        try { await PluginActions.RunAsync(cmd, "bridge", null); }
                        catch (Exception) { }
                    });
                    WriteJson(ctx, new { ok = true, cmd });
                    return;
                }

                default:
                    WriteJson(ctx, new { ok = false, error = "not found" }, 404);
                    return;
            }
        }
        catch (Exception ex)
        {
            try { ctx.Response.StatusCode = 500; ctx.Response.Close(); }
            catch (Exception) { }
            App.DevLog("bridge handle failed: " + ex.Message);
        }
    }

    /// <summary>One serialisable snapshot, built off the same bind surface the
    /// widgets use — the numbers ClassIsland sees are the numbers on screen.</summary>
    public static BridgeStatus Snapshot()
    {
        var vm = MainWindow.Shell?.Vm;
        SystemLoad load = new() { MemoryPercent = 0, CpuPercent = 0 };
        try { load = PerformanceTools.ReadLoad(); } catch (Exception) { }
        return new BridgeStatus
        {
            Version = (typeof(MainWindow).Assembly.GetName().Version is { } v)
                ? $"{v.Major}.{v.Minor}.{v.Build}" : "",
            ProtectionStatus = vm?.ProtectionStatus ?? "",
            FileProtectStatus = vm?.FileProtectStatus ?? "",
            Interceptions = vm?.Interceptions.Count ?? 0,
            Notifications = vm?.Notifications.Count ?? 0,
            Quarantine = QuarantineStore.Entries.Count,
            Plugins = PluginRuntime.Installed.Count,
            Engine = vm is { IsConnected: true } ? "on" : "off",
            Uptime = vm?.UptimeText ?? "",
            Cpu = load.CpuPercent,
            RamPercent = load.MemoryPercent,
            RecycleBinBytes = CleanupScanner.RecycleBinSize(),
            AutoClean = new AutoCleanStatus
            {
                Enabled = AutoCleanService.Enabled,
                Busy = AutoCleanService.Busy,
                IntervalHours = AutoCleanService.IntervalHours,
                LastRun = AutoCleanService.LastRun?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                LastFreed = AutoCleanService.LastFreed,
            },
            Scan = ScanStatusHub.Snapshot(),
            TestNotification = _testNotification,
        };
    }

    private static void WriteJson(HttpListenerContext ctx, object payload, int code = 200)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            ctx.Response.StatusCode = code;
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.OutputStream.Close();
        }
        catch (Exception) { }
    }
}
