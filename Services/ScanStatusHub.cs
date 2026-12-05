using System;
using System.Text.Json.Serialization;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Process-wide snapshot of whatever scan is currently running. Three scan
/// producers feed it — the local engine (ScanPage), the download guard, and
/// the USB scanner — so the localhost Bridge can expose one honest progress
/// value to ClassIsland (or any other local client) through GET /api/status.
/// <para>
/// Writes happen from UI-thread callbacks and pool threads alike, so every
/// access is under a lock. Reads never block on the engine: Snapshot copies
/// the immutable record under the lock and returns.
/// </para>
/// </summary>
public sealed record ScanStatusSnapshot
{
    [JsonPropertyName("active")] public bool Active { get; set; }
    [JsonPropertyName("source")] public string Source { get; set; } = "";
    [JsonPropertyName("percent")] public int Percent { get; set; }
    [JsonPropertyName("checked")] public int Checked { get; set; }
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("threats")] public int Threats { get; set; }
    [JsonPropertyName("current")] public string Current { get; set; } = "";
    [JsonPropertyName("phase")] public string Phase { get; set; } = "";
    [JsonPropertyName("verdict")] public string Verdict { get; set; } = "";
}

public static class ScanStatusHub
{
    private static readonly object Gate = new();
    private static ScanStatusSnapshot _current = new();
    private static DateTime _lastUpdate = DateTime.MinValue;

    /// <summary>Latest snapshot. Ages out to inactive if no producer has
    /// reported for a while, so a crashed scan never pins "active=true".</summary>
    public static ScanStatusSnapshot Snapshot()
    {
        lock (Gate)
        {
            if (_current.Active && (DateTime.UtcNow - _lastUpdate) > TimeSpan.FromSeconds(15))
                return new ScanStatusSnapshot { Verdict = _current.Verdict };
            return _current with { };
        }
    }

    // ---- local engine (ScanPage) ----
    public static void EngineProgress(EngineScanProgress p, int index, int count, string target)
    {
        int percent;
        string phase;
        if (p.Phase == "scan" && p.Total > 0)
        {
            var slice = 100.0 / Math.Max(count, 1);
            var inside = Math.Min(1.0, (double)p.Checked / p.Total);
            percent = (int)Math.Min(99, slice * (index + inside));
            phase = "scan";
        }
        else
        {
            percent = 0;
            phase = p.Phase;
        }
        Update(new ScanStatusSnapshot
        {
            Active = true,
            Source = "engine",
            Percent = percent,
            Checked = p.Checked,
            Total = p.Total,
            Threats = p.Threats,
            Current = string.IsNullOrEmpty(p.Current) ? target : p.Current,
            Phase = phase,
        });
    }

    public static void EngineStart(string target) => Update(new ScanStatusSnapshot
    {
        Active = true, Source = "engine", Phase = "prepare", Current = target,
    });

    public static void EngineEnd(int threats, string verdict) => Update(new ScanStatusSnapshot
    {
        Active = false, Source = "engine", Threats = threats, Verdict = verdict, Percent = 100,
    });

    // ---- download guard (single-file realtime scan) ----
    public static void GuardStart(string fileName) => Update(new ScanStatusSnapshot
    {
        Active = true, Source = "guard", Phase = "scan", Current = fileName,
    });

    public static void GuardProgress(string fileName, double fraction) => Update(new ScanStatusSnapshot
    {
        Active = true, Source = "guard", Phase = "scan",
        Percent = (int)Math.Clamp(fraction * 100, 0, 99), Current = fileName,
    });

    public static void GuardEnd(string verdict) => Update(new ScanStatusSnapshot
    {
        Active = false, Source = "guard", Verdict = verdict, Percent = 100,
    });

    // ---- USB drive scan ----
    public static void UsbProgress(UsbScanProgress p) => Update(new ScanStatusSnapshot
    {
        Active = true, Source = "usb", Phase = "scan",
        Percent = p.Total > 0 ? (int)Math.Min(99, (double)p.Scanned / p.Total * 100) : 0,
        Checked = p.Scanned, Total = p.Total, Threats = p.Threats, Current = p.Current,
    });

    public static void UsbEnd(int threats, string verdict) => Update(new ScanStatusSnapshot
    {
        Active = false, Source = "usb", Threats = threats, Verdict = verdict, Percent = 100,
    });

    private static void Update(ScanStatusSnapshot next)
    {
        lock (Gate)
        {
            _current = next;
            _lastUpdate = DateTime.UtcNow;
        }
    }
}
