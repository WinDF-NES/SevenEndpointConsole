using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Second, independent store for the armed lockout deadline plus a logon-triggered
/// watchdog. Deleting or rolling back settings.json used to be enough to drop a
/// lockout; now the deadline is mirrored into HKCU\Software\SevenEndpoint\LockGuard
/// and the stricter of the two always wins. A user-level scheduled task starts the
/// console again at every sign-in, so removing the HKCU Run entry does not stop
/// the console from re-arming after a logoff or reboot.
///
/// Both stores are cleared together by <see cref="AppSettings.SetLockUntilUtc"/>,
/// so the recovery drive still lifts the lockout completely.
/// </summary>
public static class LockStateVault
{
    private const string VaultKey = @"Software\SevenEndpoint\LockGuard";
    private const string DeadlineValue = "Deadline";
    private const string LastArmedValue = "LastArmedUtc";
    private const string ReleaseValue = "ReleaseProof";
    public const string Forever = "forever";
    public const string TaskName = "SevenEndpointLockGuard";

    // Shared with the SYSTEM guard service so a legitimate recovery-drive
    // unlock is distinguishable from simply deleting the Deadline value.
    private static readonly byte[] ProofKey =
        Encoding.UTF8.GetBytes("SevenEndpoint.Guard.ReleaseProof.v1.5.5");

    private static bool _taskChecked;

    public static void Write(string? deadline)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(VaultKey, writable: true);
            if (key is null) return;
            if (string.IsNullOrEmpty(deadline))
            {
                key.DeleteValue(DeadlineValue, throwOnMissingValue: false);
                key.SetValue(ReleaseValue, MakeProof(), RegistryValueKind.String);
                Audit("release");
            }
            else
            {
                key.DeleteValue(ReleaseValue, throwOnMissingValue: false);
                key.SetValue(DeadlineValue, deadline, RegistryValueKind.String);
                key.SetValue(LastArmedValue, DateTime.UtcNow.ToString("o"), RegistryValueKind.String);
                Audit("arm " + deadline);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("lock vault write failed: " + ex.Message);
        }
    }

    private static string MakeProof()
    {
        var stamp = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        return stamp + "|" + nonce + "|" + ComputeProof(stamp, nonce, Environment.MachineName);
    }

    /// <summary>Validates the release proof written by the recovery-drive
    /// unlock path. Used by the SYSTEM guard service; a plain deletion of
    /// <c>Deadline</c> carries no proof and is treated as tampering.</summary>
    public static bool VerifyReleaseProof(string? proof)
    {
        if (string.IsNullOrEmpty(proof)) return false;
        var parts = proof!.Split('|');
        if (parts.Length != 3) return false;
        if (!DateTime.TryParse(parts[0], CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var stamp)) return false;
        if (DateTime.UtcNow - stamp > TimeSpan.FromDays(365)) return false;
        var expected = ComputeProof(parts[0], parts[1], Environment.MachineName);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected.ToLowerInvariant()),
            Encoding.UTF8.GetBytes(parts[2].ToLowerInvariant()));
    }

    private static string ComputeProof(string stamp, string nonce, string machine)
    {
        using var hmac = new HMACSHA256(ProofKey);
        return Convert.ToHexString(hmac.ComputeHash(
            Encoding.UTF8.GetBytes(stamp + "|" + nonce + "|" + machine))).ToLowerInvariant();
    }

    /// <summary>True only while a deadline is still in the future (or forever).
    /// An expired deadline is a released lock, not an armed one.</summary>
    public static bool IsActive(string? deadline)
    {
        if (string.IsNullOrEmpty(deadline)) return false;
        if (string.Equals(deadline, Forever, StringComparison.Ordinal)) return true;
        return DateTime.TryParse(deadline, CultureInfo.InvariantCulture,
                   DateTimeStyles.RoundtripKind, out var until) && until > DateTime.UtcNow;
    }

    public static string? Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(VaultKey, writable: false);
            return key?.GetValue(DeadlineValue) as string;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Returns whichever deadline is stricter: forever beats any date,
    /// and a later date beats an earlier one. Called on settings load.</summary>
    public static string? Merge(string? jsonDeadline)
    {
        var vault = Read();
        var strict = Stricter(jsonDeadline, vault);
        if (strict != jsonDeadline || strict != vault)
        {
            Write(strict);
            App.DevLog("lock vault reconciled: json=" + (jsonDeadline ?? "null")
                       + " vault=" + (vault ?? "null") + " -> " + (strict ?? "null"));
        }
        return strict;
    }

    private static string? Stricter(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a)) return string.IsNullOrEmpty(b) ? null : b;
        if (string.IsNullOrEmpty(b)) return a;
        if (string.Equals(a, Forever, StringComparison.Ordinal) ||
            string.Equals(b, Forever, StringComparison.Ordinal))
        {
            return Forever;
        }

        var okA = DateTime.TryParse(a, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var ta);
        var okB = DateTime.TryParse(b, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var tb);
        if (!okA) return b;
        if (!okB) return a;
        return ta >= tb ? a : b;
    }

    /// <summary>Independent second logon start point. A Startup-folder shortcut
    /// needs no elevation and survives deletion of the HKCU Run entry; it simply
    /// launches the console, which reconciles the two deadline stores and
    /// re-arms the screen. An ONLOGON scheduled task is added too when the host
    /// allows it (it is best-effort — some machines deny schtasks to users).</summary>
    public static void EnsureLogonTask()
    {
        if (_taskChecked) return;
        _taskChecked = true;

        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;

        try
        {
            var startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (!string.IsNullOrEmpty(startup))
            {
                Directory.CreateDirectory(startup);
                var lnk = Path.Combine(startup, "SevenEndpointLockGuard.lnk");
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType is not null)
                {
                    object? shell = null;
                    object? shortcut = null;
                    try
                    {
                        shell = Activator.CreateInstance(shellType);
                        dynamic sc = shellType.InvokeMember("CreateShortcut",
                            System.Reflection.BindingFlags.InvokeMethod, null, shell,
                            new object[] { lnk })!;
                        shortcut = sc;
                        sc.TargetPath = exe;
                        sc.WorkingDirectory = Path.GetDirectoryName(exe) ?? "";
                        sc.Description = "SevenEndpoint Lock Guard";
                        sc.Save();
                        App.DevLog("startup watchdog shortcut installed: " + lnk);
                        Audit("startup shortcut installed");
                    }
                    finally
                    {
                        if (shortcut is not null) Marshal.ReleaseComObject(shortcut);
                        if (shell is not null) Marshal.ReleaseComObject(shell);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog("startup watchdog shortcut failed: " + ex.Message);
        }

        try
        {
            var psi = new ProcessStartInfo("schtasks.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            psi.ArgumentList.Add("/Create");
            psi.ArgumentList.Add("/SC");
            psi.ArgumentList.Add("ONLOGON");
            psi.ArgumentList.Add("/TN");
            psi.ArgumentList.Add(TaskName);
            psi.ArgumentList.Add("/TR");
            psi.ArgumentList.Add($"\"{exe}\"");
            psi.ArgumentList.Add("/RL");
            psi.ArgumentList.Add("LIMITED");
            psi.ArgumentList.Add("/F");
            using var p = Process.Start(psi);
            if (p is null) return;
            _ = p.StandardOutput.ReadToEnd();
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            App.DevLog($"logon watchdog task exit={p.ExitCode} {(p.ExitCode == 0 ? "ok" : err.Trim())}");
            if (p.ExitCode == 0) Audit("watchdog task installed");
        }
        catch (Exception ex)
        {
            App.DevLog("logon watchdog task failed: " + ex.Message);
        }
    }

    public static void RemoveLogonTask()
    {
        try
        {
            var startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (!string.IsNullOrEmpty(startup))
            {
                var lnk = Path.Combine(startup, "SevenEndpointLockGuard.lnk");
                if (File.Exists(lnk)) File.Delete(lnk);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("startup watchdog shortcut removal failed: " + ex.Message);
        }

        try
        {
            var psi = new ProcessStartInfo("schtasks.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            psi.ArgumentList.Add("/Delete");
            psi.ArgumentList.Add("/TN");
            psi.ArgumentList.Add(TaskName);
            psi.ArgumentList.Add("/F");
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
            _taskChecked = false;
            Audit("watchdog task removed");
        }
        catch (Exception ex)
        {
            App.DevLog("logon watchdog task removal failed: " + ex.Message);
        }
    }

    /// <summary>Append-only audit trail of arm/release/watchdog events.</summary>
    public static void Audit(string action)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "SevenEndpoint");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "lock-audit.log");
            var line = $"{DateTime.UtcNow:o}\tpid={Environment.ProcessId}\t{action}{Environment.NewLine}";
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
            {
                var tail = File.ReadAllLines(path, Encoding.UTF8).TakeLast(200);
                File.WriteAllLines(path, tail, Encoding.UTF8);
            }
            File.AppendAllText(path, line, Encoding.UTF8);
        }
        catch
        {
            // Audit is diagnostic; never let it break arming or recovery.
        }
    }
}
