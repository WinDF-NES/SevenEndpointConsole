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
    private static IntPtr _statusHandle;
    private static DateTime _lastRaise = DateTime.MinValue;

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
        if (control == 1 /* SERVICE_CONTROL_STOP */ || control == 5 /* SHUTDOWN */)
        {
            StopRequested.Set();
            Report(SERVICE_STOPPED, 0);
        }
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
                    SweepUsers();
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

    private static void SweepUsers()
    {
        using var hku = Registry.Users.OpenSubKey("");
        if (hku is null) return;

        foreach (var sid in hku.GetSubKeyNames())
        {
            if (!sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) ||
                sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                using var key = Registry.Users.OpenSubKey(
                    sid + @"\Software\SevenEndpoint\LockGuard", writable: true);
                if (key is null) continue;

                var deadline = key.GetValue("Deadline") as string;
                if (string.IsNullOrEmpty(deadline))
                {
                    if (Deadlines.TryGetValue(sid, out var saved))
                    {
                        key.SetValue("Deadline", saved, RegistryValueKind.String);
                        key.SetValue("LastArmedUtc", DateTime.UtcNow.ToString("o"), RegistryValueKind.String);
                        Audit($"restored registry deadline for {sid}");
                    }
                    continue;
                }

                if (!Deadlines.TryGetValue(sid, out var known) ||
                    Stricter(deadline, known) != known)
                {
                    Deadlines[sid] = deadline;
                }
                var strict = Deadlines[sid];

                RestoreSettingsJson(sid, strict);
                EnsurePolicies(sid);
            }
            catch (Exception ex)
            {
                Audit($"sweep {sid}: {ex.Message}");
            }
        }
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

    private static void EnsurePolicies(string sid)
    {
        try
        {
            using var explorer = Registry.Users.CreateSubKey(
                sid + @"\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer", true);
            if (explorer is not null)
            {
                explorer.SetValue("NoLogoff", 1, RegistryValueKind.DWord);
                explorer.SetValue("NoClose", 1, RegistryValueKind.DWord);
                explorer.SetValue("NoRun", 1, RegistryValueKind.DWord);
                explorer.SetValue("NoFind", 1, RegistryValueKind.DWord);
            }
            using var system = Registry.Users.CreateSubKey(
                sid + @"\Software\Microsoft\Windows\CurrentVersion\Policies\System", true);
            if (system is not null)
            {
                system.SetValue("DisableChangePassword", 1, RegistryValueKind.DWord);
                system.SetValue("DisableLockWorkstation", 1, RegistryValueKind.DWord);
            }
        }
        catch { }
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
