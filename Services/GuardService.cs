using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Optional SYSTEM-level Windows service (<c>SevenEndpointGuard</c>) that keeps
/// the lockout alive across Safe Boot, logoffs and attempts to strip the
/// configuration offline-in-session.
/// <para>
/// Entered with <c>--guard-service</c> from <see cref="Program.Main"/>. It
/// never touches WinUI: a Session 0 service cannot draw a window, so it does
/// three things that a user-mode process cannot —
/// <list type="number">
/// <item>Whitelisted in <c>HKLM\SYSTEM\CurrentControlSet\Control\SafeBoot\Minimal</c>
/// and <c>\Network</c>, so it runs even in Safe Mode.</item>
/// <item>Remembers the strictest <c>Deadline</c> seen for every loaded user
/// hive and restores both the registry vault and <c>settings.json</c> if they
/// are deleted or rolled back, then re-engages the HKCU policy keys.</item>
/// <item>Removes a <c>bcdedit /safeboot</c> flag set while Windows was running,
/// and starts the console in active user sessions when Safe Mode finds an
/// armed lockout so the lock screen is raised there.</item>
/// </list>
/// Note that this service protects the online OS only. Offline media access
/// requires BitLocker with TPM+PIN; see <see cref="AdminOps"/>.
/// </para>
/// </summary>
public static class GuardService
{
    public const string Arg = "--guard-service";
    private const string ServiceName = OfflineGuard.GuardServiceName;
    private const int SERVICE_RUNNING = 0x00000004;
    private const int SERVICE_STOPPED = 0x00000001;
    private const int SERVICE_ACCEPT_STOP = 0x00000001;
    private const int SERVICE_ACCEPT_SHUTDOWN = 0x00000008;
    private const uint MAXIMUM_ALLOWED = 0x02000000;
    private const int LOGON_WITH_PROFILE = 0x00000001;

    private static readonly ManualResetEventSlim StopRequested = new(false);
    private static readonly Dictionary<string, string> Deadlines = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Released = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Policed = new(StringComparer.OrdinalIgnoreCase);
    private static IntPtr _statusHandle;
    private static DateTime _lastRaise = DateTime.MinValue;
    private static DateTime _lastBitLockerCheck = DateTime.MinValue;

    public static bool TryRun(string[] args)
    {
        if (Array.IndexOf(args, Arg) < 0) return false;
        RunService();
        return true;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_TABLE_ENTRY
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string ServiceName;
        public IntPtr ServiceProc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public int ServiceType;
        public int CurrentState;
        public int ControlsAccepted;
        public int Win32ExitCode;
        public int ServiceSpecificExitCode;
        public int CheckPoint;
        public int WaitHint;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ServiceMainDelegate(int argc, IntPtr argv);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void HandlerExDelegate(int control, int eventType, IntPtr eventData, IntPtr context);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceCtrlDispatcher([In] SERVICE_TABLE_ENTRY[] table);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandlerEx(
        string serviceName, HandlerExDelegate handler, IntPtr context);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr handle, ref SERVICE_STATUS status);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnumerateSessions(
        IntPtr server, int reserved, int version, out IntPtr info, out int count);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(
        IntPtr existing, uint desiredAccess, IntPtr attributes,
        int impersonationLevel, int tokenType, out IntPtr duplicated);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessAsUser(
        IntPtr token, string? applicationName, string commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles,
        uint creationFlags, IntPtr environment, string? currentDirectory,
        ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize;
        public int dwXCountChars, dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO
    {
        public uint SessionId;
        [MarshalAs(UnmanagedType.LPWStr)] public string WinStationName;
        public int State; // 0 = WTSActive
    }

    private static void RunService()
    {
        ServiceMainDelegate main = ServiceMain;
        HandlerExDelegate handler = Handler;
        var table = new[]
        {
            new SERVICE_TABLE_ENTRY
            {
                ServiceName = ServiceName,
                ServiceProc = Marshal.GetFunctionPointerForDelegate(main),
            },
        };
        // Keep delegates rooted for the entire dispatcher lifetime.
        GC.KeepAlive(main);
        GC.KeepAlive(handler);
        StartServiceCtrlDispatcher(table);
    }

    private static void Handler(int control, int eventType, IntPtr eventData, IntPtr context)
    {
        if (control == 5 /* SERVICE_CONTROL_SHUTDOWN */)
        {
            StopRequested.Set();
            Report(SERVICE_STOPPED, 0);
            return;
        }
        if (control == 1 /* SERVICE_CONTROL_STOP */)
        {
            // Reject ad-hoc "sc stop SevenEndpointGuard" during an armed lockout.
            // Only the uninstall path (which writes AllowStop under HKLM) can
            // stop the service, and Windows shutdown always can.
            if (!StopAllowed())
            {
                Audit("blocked ad-hoc service stop request");
                Report(SERVICE_RUNNING, 0);
                return;
            }
            StopRequested.Set();
            Report(SERVICE_STOPPED, 0);
        }
    }

    private static bool StopAllowed()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\SevenEndpoint\Guard", writable: false);
            return key?.GetValue("AllowStop") is int v && v == 1;
        }
        catch { return false; }
    }

    private static void ServiceMain(int argc, IntPtr argv)
    {
        _statusHandle = RegisterServiceCtrlHandlerEx(ServiceName, Handler, IntPtr.Zero);
        Report(SERVICE_RUNNING, 0);
        Audit("safeBoot guard started (mode=" + OfflineGuard.SafeBootMode + ")");

        try
        {
            while (!StopRequested.IsSet)
            {
                try
                {
                    if (OfflineGuard.SafeBootMode == 0) StripSafeBootFlag();
                    var anyActive = SweepUsers();
                    if (anyActive && DateTime.UtcNow - _lastBitLockerCheck >= TimeSpan.FromSeconds(10))
                    {
                        _lastBitLockerCheck = DateTime.UtcNow;
                        GuardBitLocker();
                    }
                    if (OfflineGuard.InSafeMode) RaiseConsoleInSessions();
                }
                catch (Exception ex)
                {
                    Audit("tick error: " + ex.Message);
                }
                StopRequested.Wait(2_000);
            }
        }
        finally
        {
            Audit("safeBoot guard stopped");
            Report(SERVICE_STOPPED, 0);
        }
    }

    private static void Report(int state, int hint)
    {
        if (_statusHandle == IntPtr.Zero) return;
        var s = new SERVICE_STATUS
        {
            ServiceType = 0x00000010, // SERVICE_WIN32_OWN_PROCESS
            CurrentState = state,
            ControlsAccepted = state == SERVICE_RUNNING
                ? SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN : 0,
            WaitHint = hint,
        };
        SetServiceStatus(_statusHandle, ref s);
    }

    /// <summary>Undo <c>bcdedit /set {current} safeboot ...</c> when the OS is
    /// running normally, so a Safeboot configured from a live session cannot
    /// survive the next reboot. In Safe Mode the flag is left alone.</summary>
    private static void StripSafeBootFlag()
    {
        var output = RunTool("bcdedit.exe", "/enum", "{current}");
        if (string.IsNullOrEmpty(output)) return;
        foreach (var line in output.Split('\n'))
        {
            if (!line.TrimStart().StartsWith("safeboot", StringComparison.OrdinalIgnoreCase)) continue;
            var r = RunTool("bcdedit.exe", "/deletevalue", "{current}", "safeboot");
            Audit("cleared bcdedit safeboot flag: " + (string.IsNullOrEmpty(r) ? "ok" : r));
            return;
        }
    }

    /// <summary>Returns true when any loaded user hive carries an armed,
    /// unexpired lockout. Honours the recovery-drive release proof and expiry
    /// so a legitimate unlock can never be re-locked by this service.</summary>
    private static bool SweepUsers()
    {
        using var hku = Registry.Users.OpenSubKey("");
        if (hku is null) return false;

        var anyActive = false;
        foreach (var sid in hku.GetSubKeyNames())
        {
            if (!sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) ||
                sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                using var key = Registry.Users.OpenSubKey(
                    sid + @"\Software\SevenEndpoint\LockGuard", writable: true);
                if (key is null) continue;

                var proof = key.GetValue("ReleaseProof") as string;
                var deadline = key.GetValue("Deadline") as string;

                if (LockStateVault.VerifyReleaseProof(proof))
                {
                    if (Released.Add(sid))
                    {
                        Deadlines.Remove(sid);
                        RelaxPolicies(sid);
                        Audit($"honoured recovery-drive release for {sid}");
                    }
                    continue;
                }

                if (!string.IsNullOrEmpty(deadline) && !LockStateVault.IsActive(deadline))
                {
                    if (Released.Add(sid))
                    {
                        Deadlines.Remove(sid);
                        RelaxPolicies(sid);
                        Audit($"lockout expired for {sid}");
                    }
                    continue;
                }
                Released.Remove(sid);

                if (string.IsNullOrEmpty(deadline))
                {
                    if (Deadlines.TryGetValue(sid, out var saved) && LockStateVault.IsActive(saved))
                    {
                        key.SetValue("Deadline", saved, RegistryValueKind.String);
                        key.SetValue("LastArmedUtc", DateTime.UtcNow.ToString("o"), RegistryValueKind.String);
                        Audit($"restored registry deadline for {sid}");
                        anyActive = true;
                        RestoreSettingsJson(sid, saved);
                        EnsurePolicies(sid);
                    }
                    else
                    {
                        Deadlines.Remove(sid);
                        RelaxPolicies(sid);
                    }
                    continue;
                }

                if (!Deadlines.TryGetValue(sid, out var known) ||
                    Stricter(deadline, known) != known)
                {
                    Deadlines[sid] = deadline;
                }
                var strict = Deadlines[sid];
                if (!LockStateVault.IsActive(strict))
                {
                    Deadlines.Remove(sid);
                    RelaxPolicies(sid);
                    continue;
                }

                anyActive = true;
                RestoreSettingsJson(sid, strict);
                EnsurePolicies(sid);
            }
            catch (Exception ex)
            {
                Audit($"sweep {sid}: {ex.Message}");
            }
        }
        return anyActive;
    }

    private static void RestoreSettingsJson(string sid, string deadline)
    {
        var path = ResolveSettingsPath(sid);
        if (path is null || !File.Exists(path)) return;
        try
        {
            var text = File.ReadAllText(path);
            if (!Regex.IsMatch(text, @"""LockUntilUtc""\s*:\s*(null|"""")")) return;
            var patched = Regex.Replace(text, @"""LockUntilUtc""\s*:\s*(null|"""")",
                "\"LockUntilUtc\": " + JsonSerializer.Serialize(deadline));
            File.WriteAllText(path, patched, new UTF8Encoding(false));
            Audit($"restored settings.json deadline for {sid}");
        }
        catch (Exception ex)
        {
            Audit($"settings restore {sid}: {ex.Message}");
        }
    }

    private static string? ResolveSettingsPath(string sid)
    {
        try
        {
            using var profile = Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}", false);
            var profilePath = profile?.GetValue("ProfileImagePath") as string;
            if (string.IsNullOrEmpty(profilePath)) return null;

            using var folders = Registry.Users.OpenSubKey(
                sid + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders", false);
            var local = folders?.GetValue("Local AppData") as string;
            if (string.IsNullOrEmpty(local)) local = @"%USERPROFILE%\AppData\Local";
            local = Environment.ExpandEnvironmentVariables(local)
                .Replace("%USERPROFILE%", profilePath, StringComparison.OrdinalIgnoreCase);
            return Path.Combine(local, "SevenEndpoint", "settings.json");
        }
        catch { return null; }
    }

    private static readonly (string SubKey, string[] Names)[] PolicyValues =
    {
        (@"\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer",
            new[] { "NoLogoff", "NoClose", "NoRun", "NoFind" }),
        (@"\Software\Microsoft\Windows\CurrentVersion\Policies\System",
            new[] { "DisableChangePassword", "DisableLockWorkstation" }),
    };

    private static void EnsurePolicies(string sid)
    {
        try
        {
            foreach (var (subKey, names) in PolicyValues)
            {
                using var key = Registry.Users.CreateSubKey(sid + subKey, true);
                if (key is null) continue;
                foreach (var name in names)
                    key.SetValue(name, 1, RegistryValueKind.DWord);
            }
            Policed.Add(sid);
        }
        catch { }
    }

    /// <summary>Undoes policy keys this service wrote once the lock is lifted,
    /// deleting only values equal to 1 so unrelated group policy is untouched.</summary>
    private static void RelaxPolicies(string sid)
    {
        if (!Policed.Remove(sid)) return;
        try
        {
            foreach (var (subKey, names) in PolicyValues)
            {
                using var key = Registry.Users.OpenSubKey(sid + subKey, writable: true);
                if (key is null) continue;
                foreach (var name in names)
                {
                    if (key.GetValue(name) is int v && v == 1)
                        key.DeleteValue(name, throwOnMissingValue: false);
                }
            }
            Audit($"relaxed policies for {sid}");
        }
        catch (Exception ex)
        {
            Audit($"relax policies {sid}: {ex.Message}");
        }
    }

    // ===================== BitLocker runtime guard =====================

    private const string GuardKey = @"SOFTWARE\SevenEndpoint\Guard";
    private const string PinBlobValue = "PinBlob";

    /// <summary>While any lockout is armed, undo a live-session attempt to
    /// suspend BitLocker protection, remove the TPM+PIN protector, or start
    /// an offline decryption. None of this runs after a normal unlock.</summary>
    private static void GuardBitLocker()
    {
        var volume = RunTool("manage-bde.exe", "-status", "C:");
        var protectors = RunTool("manage-bde.exe", "-protectors", "-get", "C:");
        if (string.IsNullOrEmpty(volume) || string.IsNullOrEmpty(protectors)) return;
        if (volume.Contains("没有运行", StringComparison.OrdinalIgnoreCase) ||
            volume.Contains("not found", StringComparison.OrdinalIgnoreCase)) return;

        var suspended =
            Regex.IsMatch(volume, @"保护状态\s*:\s*已关闭", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(volume, @"Protection Status\s*:\s*Protection Off", RegexOptions.IgnoreCase);
        var decrypting =
            Regex.IsMatch(volume, @"解密进行中|正在解密", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(volume, @"Decryption in Progress", RegexOptions.IgnoreCase);
        if (suspended || decrypting)
        {
            var enable = RunTool("manage-bde.exe", "-protectors", "-enable", "C:");
            Audit($"BitLocker {(suspended ? "suspension" : "decryption")} reversed: " +
                  (string.IsNullOrEmpty(enable) ? "ok" : enable.Trim()));
        }

        var hasPin = Regex.IsMatch(protectors, @"TPM \+ PIN|TPM And PIN", RegexOptions.IgnoreCase);
        if (!hasPin)
        {
            var pin = LoadPin();
            if (!string.IsNullOrEmpty(pin))
            {
                var added = AddTpmAndPin(pin!);
                Audit("restored TPM+PIN protector: " + (added.Ok ? "ok" : added.Message));
            }
        }
    }

    private static string? LoadPin()
    {
        try { return PinVault.Load(); }
        catch (Exception ex)
        {
            Audit("load pin: " + ex.Message);
            return null;
        }
    }

    private static (bool Ok, string Message) AddTpmAndPin(string pin)
    {
        var command =
            "$p = [Console]::In.ReadLine() | ConvertTo-SecureString -AsPlainText -Force; " +
            "Add-BitLockerKeyProtector -MountPoint 'C:' -TPMAndPINProtector -Pin $p -ErrorAction Stop";
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(command);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return (false, "cannot start powershell");
            p.StandardInput.WriteLine(pin);
            p.StandardInput.Flush();
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(60_000)) { try { p.Kill(true); } catch { } return (false, "timed out"); }
            return p.ExitCode == 0
                ? (true, stdout.Trim())
                : (false, (stderr + "\n" + stdout).Trim());
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private static string Stricter(string a, string b)
    {
        if (string.Equals(a, LockStateVault.Forever, StringComparison.Ordinal) ||
            string.Equals(b, LockStateVault.Forever, StringComparison.Ordinal)) return LockStateVault.Forever;
        if (DateTime.TryParse(a, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var ta) &&
            DateTime.TryParse(b, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var tb))
        {
            return ta >= tb ? a : b;
        }
        return a;
    }

    /// <summary>In Safe Mode with an armed lockout, launch the console into
    /// every active user session so <see cref="OfflineGuard.CheckSafeModeAndArm"/>
    /// raises the lock screen where the user can actually see it.</summary>
    private static void RaiseConsoleInSessions()
    {
        if (Deadlines.Count == 0) return;
        if ((DateTime.UtcNow - _lastRaise) < TimeSpan.FromSeconds(45)) return;

        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;

        var ptr = IntPtr.Zero;
        try
        {
            if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out ptr, out var count)) return;
            var stride = Marshal.SizeOf<WTS_SESSION_INFO>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WTS_SESSION_INFO>(ptr + i * stride);
                if (info.State != 0) continue; // WTSActive
                LaunchInSession(info.SessionId, exe);
            }
        }
        finally
        {
            if (ptr != IntPtr.Zero) WTSFreeMemory(ptr);
        }
    }

    private static void LaunchInSession(uint sessionId, string exe)
    {
        if (!WTSQueryUserToken(sessionId, out var userToken)) return;
        IntPtr dup = IntPtr.Zero, env = IntPtr.Zero;
        try
        {
            if (!DuplicateTokenEx(userToken, MAXIMUM_ALLOWED, IntPtr.Zero,
                    2 /* SecurityImpersonation */, 1 /* TokenPrimary */, out dup)) return;
            if (!CreateEnvironmentBlock(out env, dup, false)) env = IntPtr.Zero;

            var si = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                lpDesktop = "winsta0\\default",
            };
            var command = $"\"{exe}\"";
            if (CreateProcessAsUser(dup, null, command, IntPtr.Zero, IntPtr.Zero,
                    false, LOGON_WITH_PROFILE, env, Path.GetDirectoryName(exe),
                    ref si, out var pi))
            {
                _lastRaise = DateTime.UtcNow;
                Audit($"raised console in session {sessionId}");
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
            }
        }
        finally
        {
            if (env != IntPtr.Zero) DestroyEnvironmentBlock(env);
            if (dup != IntPtr.Zero) CloseHandle(dup);
            CloseHandle(userToken);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private static string RunTool(string file, params string[] args)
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
            using var p = Process.Start(psi);
            if (p is null) return "";
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(15_000)) { try { p.Kill(true); } catch { } return ""; }
            return p.ExitCode == 0 ? stdout : stderr;
        }
        catch { return ""; }
    }

    private static void Audit(string action)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.CommonApplicationData), "SevenEndpoint");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "guard-audit.log"),
                $"{DateTime.UtcNow:o}\t{action}\r\n", new UTF8Encoding(false));
        }
        catch { }
    }
}
