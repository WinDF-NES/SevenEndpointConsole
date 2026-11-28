using System.Collections.Generic;
using SevenEndpoint.Console.Models;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// The developer "demo data" switch: one fixed sample of everything the console
/// draws, so the shell can be shown — or screenshotted — on a machine with no
/// SevenEngine running.
/// <para>
/// Deliberately static and boring: every host, path and pid below is obviously
/// fake (<c>DEMO-PC</c>, <c>C:\Demo\…</c>), the timestamps are literals so
/// nothing ticks between polls, and <see cref="ApiState.Settings"/> stays null
/// so the sample never overwrites the real security switches the user set. No
/// scan runs and nothing is uploaded: this is a picture, not an engine.
/// </para>
/// </summary>
public static class DemoData
{
    public static ApiState Build() => new()
    {
        Settings = null,
        Notifications = new List<NotificationItem>
        {
            new()
            {
                Title = "Threat blocked",
                Body = "Ransomware behaviour stopped before the first file was encrypted.",
                Name = "invoice-scanner.exe",
                Pid = 7312,
                Path = @"C:\Demo\Downloads\invoice-scanner.exe",
                Time = "09:41",
            },
            new()
            {
                Title = "Quarantined",
                Body = "Unsigned binary matching a known loader family.",
                Name = "updater.exe",
                Pid = 5140,
                Path = @"C:\Demo\Temp\updater.exe",
                Time = "09:12",
            },
            new()
            {
                Title = "Intercepted",
                Body = "DLL side-load attempt against a signed system process.",
                Name = "explorer.exe",
                Pid = 2044,
                Path = @"C:\Demo\AppData\version.dll",
                Time = "08:58",
            },
            new()
            {
                Title = "Signature updated",
                Body = "Rules 2024.11.03 applied; no restart required.",
                Name = "SevenEngine",
                Pid = 1180,
                Path = @"C:\Demo\SevenEngine\engine.exe",
                Time = "08:00",
            },
        },
        Interceptions = new List<InterceptionItem>
        {
            new()
            {
                TimeStr = "09:41:07", Type = "Process", Name = "invoice-scanner.exe",
                Path = @"C:\Demo\Downloads\invoice-scanner.exe",
                ThreatType = "Ransomware", Confidence = "0.97", Action = "Blocked",
            },
            new()
            {
                TimeStr = "09:12:44", Type = "File", Name = "updater.exe",
                Path = @"C:\Demo\Temp\updater.exe",
                ThreatType = "Loader", Confidence = "0.91", Action = "Quarantined",
            },
            new()
            {
                TimeStr = "08:58:31", Type = "DLL", Name = "explorer.exe",
                Path = @"C:\Demo\AppData\version.dll",
                ThreatType = "Side-loading", Confidence = "0.88", Action = "Blocked",
            },
            new()
            {
                TimeStr = "08:47:12", Type = "Process", Name = "svchost.exe",
                Path = @"C:\Demo\Temp\svchost.exe",
                ThreatType = "Masquerading", Confidence = "0.84", Action = "Blocked",
            },
            new()
            {
                TimeStr = "08:33:56", Type = "Registry", Name = "regsvr32.exe",
                Path = @"HKCU\Software\Classes\CLSID\{DEMO}",
                ThreatType = "Persistence", Confidence = "0.79", Action = "Blocked",
            },
            new()
            {
                TimeStr = "08:21:02", Type = "Network", Name = "chrome.exe",
                Path = @"C:\Demo\Downloads\update.bin",
                ThreatType = "Dropper", Confidence = "0.76", Action = "Quarantined",
            },
        },
        Chains = new List<ChainItem>
        {
            new() { File = @"C:\Demo\Downloads\invoice-scanner.exe", Mtime = "2024-11-03 09:41" },
            new() { File = @"C:\Demo\Temp\updater.exe", Mtime = "2024-11-03 09:12" },
            new() { File = @"C:\Demo\AppData\version.dll", Mtime = "2024-11-03 08:58" },
        },
        Stats = new StatsInfo { InterceptionCount = 6, UptimeSec = 6103 },
        Logs = new List<string>
        {
            "[09:41:07] demo: process scored 0.97 -> blocked (invoice-scanner.exe)",
            "[09:41:07] demo: chain 4f2a closed, 0 files encrypted",
            "[09:12:44] demo: file quarantined (updater.exe)",
            "[08:58:31] demo: dll side-load blocked (version.dll)",
            "[08:47:12] demo: masquerading process blocked (svchost.exe)",
            "[08:33:56] demo: registry persistence blocked (regsvr32.exe)",
            "[08:21:02] demo: dropper quarantined (update.bin)",
            "[08:00:00] demo: rules 2024.11.03 applied",
            "[08:00:00] demo: watchdog ok",
            "[07:59:58] demo: ETW session attached",
        },
    };
}
