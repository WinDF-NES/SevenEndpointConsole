using System;
using System.Globalization;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Static resolver for the plugin data-bind surface. A plugin writes a bind key
/// anywhere it wants live console data (page rows, widget values, copy sources)
/// and this class answers with the real number.
/// <para>
/// Kept static and free of page state so every consumer — PluginPage,
/// dashboard widgets, the Bridge status endpoint — resolves the exact same
/// keys. Previously the resolver lived inside PluginPage; widgets needed it
/// too, so it moved here and the page now delegates.
/// </para>
/// </summary>
public static class PluginBindings
{
    /// <summary>Raw key without a fallback pass-through: null when unknown.</summary>
    public static string? Raw(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var vm = MainWindow.Shell?.Vm;
        switch (key.Trim().ToLowerInvariant())
        {
            case "protection": return vm?.ProtectionScoreText ?? "";
            case "protection-status": return vm?.ProtectionStatus ?? "";
            case "file-protect-status": return vm?.FileProtectStatus ?? "";
            case "blocked": return vm?.BlockedCountText ?? "";
            case "released": return vm?.ReleasedCountText ?? "";
            case "interceptions": return vm is null ? "" : vm.Interceptions.Count.ToString("N0");
            case "notifications": return vm is null ? "" : vm.Notifications.Count.ToString("N0");
            case "chains": return vm is null ? "" : vm.Chains.Count.ToString("N0");
            case "events": return vm is null ? "" : vm.Events.Count.ToString("N0");
            case "quarantine": return QuarantineStore.Entries.Count.ToString("N0");
            case "rules": return PluginRuntime.ResourceRuleCount().ToString("N0");
            case "plugins": return PluginRuntime.Installed.Count.ToString("N0");
            case "engine": return vm is { IsConnected: true } ? Localization.T("Plug_StatusOn") : Localization.T("Plug_StatusOff");
            case "uptime": return vm?.UptimeText ?? "";
            case "poll": return AppSettings.PollIntervalMs + " ms";
            case "version":
                return (typeof(MainWindow).Assembly.GetName().Version is { } v)
                    ? $"{v.Major}.{v.Minor}.{v.Build}" : "";
            case "channel": return AppSettings.Channel.ToString();
            case "backdrop": return AppSettings.Backdrop.ToString();
            case "accent": return "#" + AppSettings.Accent.TrimStart('#').ToUpperInvariant();
            case "language": return AppSettings.LanguageId;

            // ---- machine-load surface (widgets) ----
            case "cpu":
            case "ram": return $"{Load().CpuPercent} %";
            case "ram-percent": return $"{Load().MemoryPercent} %";
            case "ram-used": return SystemLoad.Format(Load().UsedPhysical);
            case "ram-free": return SystemLoad.Format(Load().AvailablePhysical);
            case "disk-free":
            {
                try
                {
                    var drive = new System.IO.DriveInfo(System.IO.Path.GetPathRoot(AppContext.BaseDirectory) ?? "C:\\");
                    return SystemLoad.Format(drive.AvailableFreeSpace);
                }
                catch (Exception) { return ""; }
            }

            // ---- cleaning surface ----
            case "recycle": return SystemLoad.Format(CleanupScanner.RecycleBinSize());
            case "cleaning": return AutoCleanService.Busy
                ? Localization.T("Plug_CleanRunning") : Localization.T("Plug_CleanIdle");

            // ---- bridge surface ----
            case "bridge-port": return PluginBridge.Port.ToString(CultureInfo.InvariantCulture);
            case "bridge-url": return "http://127.0.0.1:" + PluginBridge.Port + "/api/status";
        }

        // Generic surfaces a plugin may read:
        //   "flag:<key>"    -> AppSettings.Flag(key) as on/off wording
        //   "setting:<key>" -> the raw plugin-override table entry
        if (key.StartsWith("flag:", StringComparison.OrdinalIgnoreCase))
        {
            var flag = key["flag:".Length..].Trim();
            return AppSettings.Flag(flag, false)
                ? Localization.T("Plug_StatusOn") : Localization.T("Plug_StatusOff");
        }
        if (key.StartsWith("setting:", StringComparison.OrdinalIgnoreCase))
        {
            var settingKey = key["setting:".Length..].Trim();
            return AppSettings.PluginOverride(settingKey)
                   ?? PluginPreferences.Get(settingKey)
                   ?? "";
        }
        return null;
    }

    /// <summary>Theme-aware variant of the page's old lookup: the theme key
    /// needs the element's ActualTheme, which the resolver cannot know.</summary>
    public static string? Raw(string? key, bool isDark)
    {
        if (string.Equals(key?.Trim(), "theme", StringComparison.OrdinalIgnoreCase))
        {
            return isDark ? Localization.T("Plug_ThemeDark") : Localization.T("Plug_ThemeLight");
        }
        return Raw(key);
    }

    private static SystemLoad _lastLoad = new() { MemoryPercent = 0, CpuPercent = 0 };
    private static DateTime _loadStamp;
    private static readonly object LoadGate = new();

    /// <summary>Caches the load sample for two seconds: ReadLoad deliberately
    /// takes a moment (CPU needs two counter samples) and a dashboard with five
    /// widgets binding cpu/ram must not re-sample five times per paint.</summary>
    private static SystemLoad Load()
    {
        lock (LoadGate)
        {
            if (DateTime.UtcNow - _loadStamp < TimeSpan.FromSeconds(2)) return _lastLoad;
            try { _lastLoad = PerformanceTools.ReadLoad(); }
            catch (Exception) { /* keep the previous sample */ }
            _loadStamp = DateTime.UtcNow;
            return _lastLoad;
        }
    }
}
