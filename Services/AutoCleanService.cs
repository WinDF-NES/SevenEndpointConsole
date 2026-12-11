using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Standalone auto-clean service: on a timer, quietly runs the same scanner the
/// Cleanup page uses over its default-selected categories and frees what it
/// finds, then pushes a notification with the freed size.
/// <para>
/// Not a plugin itself — it is a host capability plugins steer. A feature or
/// modification plugin turns it on with an overlay flag
/// (<c>"flags": { "autoClean": true }</c>) and may tune the interval with
/// <c>"settings": { "autoCleanHours": "12" }</c>; the console's own Settings
/// page can expose the same flag. When no plugin forces the flag and the user
/// has not set it, nothing ever runs — auto-clean off is the default.
/// </para>
/// </summary>
public static class AutoCleanService
{
    private static readonly object Gate = new();
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _timer;
    private static bool _running;

    /// <summary>True while a scan/clean pass is in flight; the "cleaning"
    /// bind key and the Bridge status surface read this.</summary>
    public static bool Busy { get; private set; }

    /// <summary>Last pass result, for the status endpoint.</summary>
    public static DateTime? LastRun { get; private set; }
    public static long LastFreed { get; private set; }

    private static string StampPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "SevenEndpoint", "autoclean.stamp");

    public static bool Enabled
        => AppSettings.Flag("autoClean", false)
           || AppSettings.Flag("plugin.autoClean", false);

    public static int IntervalHours
    {
        get
        {
            var raw = PluginPreferences.Get("autoCleanHours")
                      ?? AppSettings.PluginOverride("autoCleanHours")
                      ?? AppSettings.PluginOverride("flag:autoCleanHours");
            return int.TryParse(raw, out var h) && h is >= 1 and <= 24 * 30 ? h : 24;
        }
    }

    /// <summary>Starts the standing check. Safe to call once per process from
    /// the MainWindow constructor; every tick is guarded like the poll timer.</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_timer is not null) return;
            _timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
            _timer.Interval = TimeSpan.FromMinutes(20);
            // The pass itself runs on the thread pool: Check -> RunNow blocks
            // on the scanner with GetResult(), and a DispatcherQueue timer
            // ticks on the UI thread. Running it inline both froze the shell
            // for the whole scan and (before CleanupScanner stopped capturing
            // the UI context) deadlocked it permanently. RunNow never throws
            // and PluginNotifier.Push is thread-safe, so fire-and-forget is
            // safe here; _running still dedupes overlapping passes.
            _timer.Tick += (_, _) => App.GuardSync("autoclean.tick",
                () => System.Threading.Tasks.Task.Run(Check));
            _timer.Start();
        }
        App.GuardSync("autoclean.start", () => System.Threading.Tasks.Task.Run(Check));
    }

    /// <summary>Fires the pass when the flag is on and the interval has
    /// elapsed. Manual trigger (plugin action "clean-now") calls
    /// <see cref="RunNow"/> instead and bypasses the stamp.</summary>
    public static void Check()
    {
        if (!Enabled || _running) return;
        try
        {
            if (File.Exists(StampPath)
                && DateTime.TryParse(File.ReadAllText(StampPath), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var last)
                && DateTime.UtcNow - last < TimeSpan.FromHours(IntervalHours))
            {
                return;
            }
        }
        catch (Exception) { /* unreadable stamp: run now, rewrite it after */ }
        RunNow();
    }

    /// <summary>One full scan + clean pass. Never throws; every failure is
    /// logged. Returns the freed byte count.</summary>
    public static long RunNow(bool writeStamp = true)
    {
        lock (Gate)
        {
            if (_running) return 0;
            _running = true;
        }
        Busy = true;
        try
        {
            var scan = CleanupScanner.ScanAsync(System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            foreach (var cat in scan.Categories.Where(c => c.SelectedByDefault))
            {
                cat.Selected = true;
            }
            var outcome = CleanupScanner.CleanAsync(
                scan.Categories, Array.Empty<CleanupItem>(),
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            LastRun = DateTime.Now;
            LastFreed = outcome.FreedBytes;

            if (outcome.FreedBytes > 0)
            {
                PluginNotifier.Push(
                    Localization.T("Plug_AutoCleanTitle"),
                    string.Format(CultureInfo.CurrentCulture,
                        Localization.T("Plug_AutoCleanBody"), SystemLoad.Format(outcome.FreedBytes)),
                    "auto-clean");
            }
            if (writeStamp)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(StampPath)!);
                    File.WriteAllText(StampPath, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                }
                catch (Exception) { /* stamp is an optimization, not a fact */ }
            }
            return outcome.FreedBytes;
        }
        catch (Exception ex)
        {
            App.DevLog("autoclean failed: " + ex.GetType().Name + " " + ex.Message);
            return 0;
        }
        finally
        {
            Busy = false;
            lock (Gate) _running = false;
        }
    }
}

/// <summary>Shaped for the Bridge status JSON: small, serialisable, no UI types.</summary>
public sealed class AutoCleanStatus
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("busy")] public bool Busy { get; set; }
    [JsonPropertyName("intervalHours")] public int IntervalHours { get; set; }
    [JsonPropertyName("lastRun")] public string? LastRun { get; set; }
    [JsonPropertyName("lastFreed")] public long LastFreed { get; set; }
}
