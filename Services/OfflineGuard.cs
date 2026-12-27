using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Guards the two things a user-mode lock screen cannot defend on its own:
/// booting into Safe Mode (which skips HKCU Run, Startup and Task Scheduler)
/// and taking the disk offline (which reads settings.json and NTUSER.DAT with
/// no process running at all).
/// <para>
/// Safe Mode is detected with SM_CLEANBOOT. When the machine is booted into
/// Safe Mode while a lockout is armed, the console re-raises the lock screen
/// immediately and a one-second sentinel restores the mirrored deadline and
/// policy keys if they are deleted. The <c>SevenEndpointGuard</c> SYSTEM
/// service (installed on demand by the user through elevation) extends that
/// protection across logons and into Safe Boot itself, and clears a
/// <c>bcdedit /safeboot</c"> flag set while the machine was running.
/// </para>
/// <para>
/// Offline disk access is addressed by BitLocker with TPM+PIN: the state is
/// probed here via <c>manage-bde</c>, and enabling it is an explicit elevated
/// action in <see cref="AdminOps"/> that also exports the 48-digit recovery
/// password to a file the owner chooses.
/// </para>
/// </summary>
public static class OfflineGuard
{
    public const string GuardServiceName = "SevenEndpointGuard";
    private const int SM_CLEANBOOT = 67;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    /// <summary>0 = normal, 1 = Safe Mode, 2 = Safe Mode with Networking,
    /// 3 = Safe Mode with Command Prompt.</summary>
    public static int SafeBootMode => GetSystemMetrics(SM_CLEANBOOT);

    public static bool InSafeMode => SafeBootMode != 0;

    private static DispatcherTimer? _sentinel;
    private static string? _sentinelDeadline;

    public sealed class Status
    {
        public int BootMode { get; set; }
        public bool NeedElevation { get; set; }
        public bool Encrypted { get; set; }
        public bool ProtectionOn { get; set; }
        public bool TpmProtector { get; set; }
        public bool PinProtector { get; set; }
        public bool GuardServiceInstalled { get; set; }
        public bool GuardServiceSafeBoot { get; set; }
        public string EncryptionText { get; set; } = "";
        public string ProtectionText { get; set; } = "";
        public string ProtectorsText { get; set; } = "";
        public string Raw { get; set; } = "";
    }

    /// <summary>Best-effort read of BitLocker and guard-service state without
    /// elevation. On Windows 11 <c>manage-bde -status</c> requires admin, so a
    /// non-elevated console gets <see cref="Status.NeedElevation"/> set and a
    /// summary that tells the user to authorise the check.</summary>
    public static Status Probe()
    {
        var status = new Status
        {
            BootMode = SafeBootMode,
            GuardServiceInstalled = ServiceInstalled(),
            GuardServiceSafeBoot = SafeBootWhitelisted(),
        };

        var volume = RunTool("manage-bde", "-status", "C:");
        var protectors = RunTool("manage-bde", "-protectors", "-get", "C:");
        status.Raw = (volume.Item2 + "\n" + protectors.Item2).Trim();

        if (volume.Item1 != 0 || protectors.Item1 != 0)
        {
            status.NeedElevation = true;
            return status;
        }

        Parse(volume.Item2, protectors.Item2, status);
        return status;
    }

    /// <summary>Called by the elevated admin worker; returns the same parsed
    /// fields in a single line so the UI can display the protected state.</summary>
    public static Status ProbeElevated()
    {
        var status = new Status
        {
            BootMode = SafeBootMode,
            GuardServiceInstalled = ServiceInstalled(),
            GuardServiceSafeBoot = SafeBootWhitelisted(),
        };

        var volume = RunTool("manage-bde", "-status", "C:");
        var protectors = RunTool("manage-bde", "-protectors", "-get", "C:");
        status.Raw = (volume.Item2 + "\n" + protectors.Item2).Trim();
        Parse(volume.Item2, protectors.Item2, status);
        if (volume.Item1 != 0 || protectors.Item1 != 0) status.NeedElevation = true;
        return status;
    }

    public static string Summarize(Status s)
    {
        var bits = new System.Collections.Generic.List<string>();
        if (s.BootMode != 0)
        {
            bits.Add(s.BootMode == 1 ? "Safe Mode"
                : s.BootMode == 2 ? "Safe Mode (Network)" : "Safe Mode (Command Prompt)");
        }
        if (s.NeedElevation)
        {
            bits.Add("BitLocker status requires administrator authorisation");
        }
        else
        {
            bits.Add(s.Encrypted ? (s.ProtectionOn ? "BitLocker: on" : "BitLocker: encrypted, protection suspended")
                                 : "BitLocker: off (disk readable offline)");
            if (s.PinProtector) bits.Add("TPM+PIN");
            else if (s.TpmProtector) bits.Add("TPM only");
        }
        bits.Add(s.GuardServiceInstalled
            ? (s.GuardServiceSafeBoot ? "SafeBoot guard: active" : "SafeBoot guard: installed")
            : "SafeBoot guard: not installed");
        return string.Join(" · ", bits);
    }

    private static void Parse(string volume, string protectors, Status s)
    {
        s.EncryptionText = Find(volume, @"加密状态\s*:\s*(.+)", @"Encryption Status\s*:\s*(.+)");
        s.ProtectionText = Find(volume, @"保护状态\s*:\s*(.+)", @"Protection Status\s*:\s*(.+)");
        s.ProtectorsText = protectors.Trim();

        s.Encrypted = s.EncryptionText.Contains("已加密", StringComparison.OrdinalIgnoreCase)
                      || s.EncryptionText.Contains("Encrypted", StringComparison.OrdinalIgnoreCase);
        s.ProtectionOn = s.ProtectionText.Contains("已启用", StringComparison.OrdinalIgnoreCase)
                         || s.ProtectionText.Contains("Protection On", StringComparison.OrdinalIgnoreCase);

        foreach (var line in protectors.Split('\n'))
        {
            var t = line.Trim();
            if (t.Contains("TPM + PIN", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("TPM And PIN", StringComparison.OrdinalIgnoreCase))
            {
                s.PinProtector = true;
                s.TpmProtector = true;
            }
            else if (t.Contains("TPM", StringComparison.OrdinalIgnoreCase) &&
                     !t.Contains("PIN", StringComparison.OrdinalIgnoreCase))
            {
                s.TpmProtector = true;
            }
        }
    }

    private static string Find(string text, string cnPattern, string enPattern)
    {
        foreach (var pattern in new[] { cnPattern, enPattern })
        {
            var m = Regex.Match(text, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (m.Success) return m.Groups[1].Value.Trim();
        }
        return "";
    }

    private static (int ExitCode, string Output) RunTool(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            var r = ConsoleProcess.Run(psi, 15_000);
            return (r.ExitCode, r.ExitCode == 0 ? r.StdOut : r.StdErr + "\n" + r.StdOut);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    public static bool ServiceInstalled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Services\{GuardServiceName}", writable: false);
            return key is not null;
        }
        catch { return false; }
    }

    public static bool SafeBootWhitelisted()
    {
        try
        {
            foreach (var profile in new[] { "Minimal", "Network" })
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    $@"SYSTEM\CurrentControlSet\Control\SafeBoot\{profile}\{GuardServiceName}",
                    writable: false);
                if (key is null) return false;
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>Called once at startup. In Safe Mode with an armed lockout the
    /// screen goes straight up, and a sentinel keeps the two deadline stores and
    /// the policy keys from being stripped while the session is live.</summary>
    public static void CheckSafeModeAndArm()
    {
        if (!InSafeMode) return;

        LockStateVault.Audit("safe mode detected: mode=" + SafeBootMode);
        App.DevLog("safe mode detected: mode=" + SafeBootMode);

        var armed = LockStateVault.Read();
        try
        {
            if (string.IsNullOrEmpty(armed) && !string.IsNullOrEmpty(AppSettings.LockUntilUtc))
                armed = AppSettings.LockUntilUtc;
        }
        catch { }

        if (!string.IsNullOrEmpty(armed))
        {
            StartSentinel(armed);
            try
            {
                if (App.MainWindow is not null || Microsoft.UI.Xaml.Application.Current is not null)
                {
                    Views.LockScreenHost.Show();
                }
            }
            catch (Exception ex)
            {
                App.DevLog("safe mode lock raise failed: " + ex.Message);
            }
        }
    }

    public static void StartSentinel(string deadline)
    {
        _sentinelDeadline = deadline;
        if (_sentinel is not null) return;

        _sentinel = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _sentinel.Tick += (_, _) =>
        {
            try
            {
                var vault = LockStateVault.Read();
                if (string.IsNullOrEmpty(vault))
                {
                    LockStateVault.Write(_sentinelDeadline);
                    LockStateVault.Audit("safe mode sentinel restored vault");
                }
                if (string.IsNullOrEmpty(AppSettings.LockUntilUtc))
                {
                    AppSettings.SetLockUntilUtc(_sentinelDeadline);
                    LockStateVault.Audit("safe mode sentinel restored settings");
                }
                if (InSafeMode) LockHardening.Engage();
            }
            catch (Exception ex)
            {
                App.DevLog("safe mode sentinel tick failed: " + ex.Message);
            }
        };
        _sentinel.Start();
    }

    public static void StopSentinel()
    {
        _sentinel?.Stop();
        _sentinel = null;
        _sentinelDeadline = null;
    }
}
