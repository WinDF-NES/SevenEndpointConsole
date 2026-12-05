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

            // ---- extended machine surface (battery / network / disk / os) ----
            case "battery": return Power().HasBattery ? $"{Power().BatteryPercent} %" : "无电池";
            case "battery-status": return Power().StatusText;
            case "net-status": return Network().IsUp ? Localization.T("Plug_StatusOn") : Localization.T("Plug_StatusOff");
            case "net-name": return Network().Name;
            case "net-type": return Network().Type;
            case "net-speed": return Network().SpeedText;
            case "proc-count": return LoadProcesses().ToString("N0");
            case "os-build": return System.Runtime.InteropServices.RuntimeInformation.OSDescription.ToString();
            case "net-version": return Environment.Version.ToString();
            case "time": return DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            case "date": return DateTime.Now.ToString("yyyy-MM-dd dddd", CultureInfo.CurrentUICulture);
        }

        // Per-drive probes: "disk-c" -> "剩余 123 GB（24%）", plus explicit
        // metric suffixes "disk-c:free" / ":total" / ":used-percent".
        if (key.StartsWith("disk-", StringComparison.OrdinalIgnoreCase) && key.Length >= 6
            && char.IsAsciiLetter(key[5]))
        {
            var letter = char.ToUpperInvariant(key[5]);
            var metric = key.Length > 6 && key[6] == ':' ? key[7..].Trim().ToLowerInvariant() : "";
            try
            {
                var drive = new System.IO.DriveInfo(letter + ":\\");
                if (!drive.IsReady) return "未就绪";
                var free = SystemLoad.Format(drive.AvailableFreeSpace);
                var total = SystemLoad.Format(drive.TotalSize);
                var usedPct = drive.TotalSize > 0
                    ? (int)Math.Round(100.0 * (drive.TotalSize - drive.AvailableFreeSpace) / drive.TotalSize)
                    : 0;
                return metric switch
                {
                    "free" => free,
                    "total" => total,
                    "used-percent" => $"{usedPct} %",
                    _ => $"剩余 {free}（{usedPct}% 已用）",
                };
            }
            catch (Exception) { return ""; }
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

    // ---- battery snapshot (P/Invoke, cached 5 s) ----

    private sealed record PowerSnapshot(bool HasBattery, int BatteryPercent, string StatusText);

    private static PowerSnapshot _lastPower = new(false, 0, "");
    private static DateTime _powerStamp;
    private static readonly object PowerGate = new();

    private static PowerSnapshot Power()
    {
        lock (PowerGate)
        {
            if (DateTime.UtcNow - _powerStamp < TimeSpan.FromSeconds(5)) return _lastPower;
            try
            {
                var sps = new Native.SYSTEM_POWER_STATUS();
                if (Native.GetSystemPowerStatus(ref sps))
                {
                    var has = sps.BatteryFlag is not 128 and not 255;
                    var pct = sps.BatteryLifePercent is >= 0 and <= 100 ? sps.BatteryLifePercent : 0;
                    var status = (sps.ACLineStatus, sps.BatteryFlag) switch
                    {
                        (1, 8) => "充电中",
                        (1, _) => "已接电源",
                        (0, _) => $"电池供电（{pct} %）",
                        _ => "未知",
                    };
                    _lastPower = new PowerSnapshot(has, pct, has ? status : "无电池");
                }
                else
                {
                    _lastPower = new PowerSnapshot(false, 0, "不可用");
                }
            }
            catch (Exception) { /* keep previous */ }
            _powerStamp = DateTime.UtcNow;
            return _lastPower;
        }
    }

    // ---- network snapshot (cached 5 s) ----

    private sealed record NetSnapshot(bool IsUp, string Name, string Type, string SpeedText);

    private static NetSnapshot _lastNet = new(false, "", "", "");
    private static DateTime _netStamp;
    private static readonly object NetGate = new();

    private static NetSnapshot Network()
    {
        lock (NetGate)
        {
            if (DateTime.UtcNow - _netStamp < TimeSpan.FromSeconds(5)) return _lastNet;
            try
            {
                System.Net.NetworkInformation.NetworkInterface? best = null;
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    if (best is null
                        || ni.Speed > best.Speed
                        || (best.Speed == ni.Speed && ni.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Ethernet))
                    {
                        best = ni;
                    }
                }
                if (best is null)
                {
                    _lastNet = new NetSnapshot(false, "无活动连接", "", "");
                }
                else
                {
                    var type = best.NetworkInterfaceType switch
                    {
                        System.Net.NetworkInformation.NetworkInterfaceType.Ethernet => "以太网",
                        System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                        _ => best.NetworkInterfaceType.ToString(),
                    };
                    _lastNet = new NetSnapshot(true, best.Name, type,
                        $"{best.Speed / 1_000_000.0:0.#} Mbps");
                }
            }
            catch (Exception) { /* keep previous */ }
            _netStamp = DateTime.UtcNow;
            return _lastNet;
        }
    }

    // ---- process count (cached 5 s) ----

    private static int _lastProcCount;
    private static DateTime _procStamp;
    private static readonly object ProcGate = new();

    private static int LoadProcesses()
    {
        lock (ProcGate)
        {
            if (DateTime.UtcNow - _procStamp < TimeSpan.FromSeconds(5)) return _lastProcCount;
            try { _lastProcCount = System.Diagnostics.Process.GetProcesses().Length; }
            catch (Exception) { /* keep previous */ }
            _procStamp = DateTime.UtcNow;
            return _lastProcCount;
        }
    }

    private static class Native
    {
        [System.Runtime.InteropServices.StructLayout(
            System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;       // 0 offline, 1 online, 255 unknown
            public byte BatteryFlag;        // 1 high .. 4 low, 8 charging, 128 none, 255 unknown
            public byte BatteryLifePercent; // 0-100, 255 unknown
            public byte Reserved;
            public int BatteryLifeTime;     // seconds, -1 unknown
            public int BatteryFullLifeTime;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetSystemPowerStatus(ref SYSTEM_POWER_STATUS status);
    }
}
