using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>One behaviour request waiting for the user's verdict.</summary>
public sealed record ConsentRequest(
    string Behavior,   // cam | mic | autorun | network | system
    string Program,    // absolute exe path, or "(system)" for config changes
    string Detail);    // what exactly was requested / what changed

/// <summary>
/// The behaviour-consent engine. Five independent watchers turn real Windows
/// state changes into <see cref="ConsentRequest"/> events:
/// <list type="bullet">
/// <item>Camera / microphone — polls the OS ConsentStore (the exact store the
/// Windows privacy page drives): a desktop program's "last used" timestamp
/// changing means it opened the device. Deny writes Value=Deny there, which
/// the OS then enforces for that program.</item>
/// <item>Auto-start — diffs HKCU/HKLM Run values and the startup folder; a new
/// entry is a request, deny deletes it (HKLM deletion needs admin).</item>
/// <item>Network — polls the TCP connection table with owning PIDs; a
/// program's first outbound connection is a request. Deny adds a Windows
/// Firewall outbound block rule (needs admin; without it the denial is
/// recorded and the user is warned in the dialog).</item>
/// <item>System tamper — hashes the hosts file and diffs the HKLM Image File
/// Execution Options debugger hijacks; a change is a request whose deny
/// restores the previous state.</item>
/// </list>
/// Programs already carrying a permanent TrustStore verdict never raise an
/// event; programs in OS-owned directories are exempt from the network watcher
/// to keep the noise sane.
/// </summary>
public static class BehaviorMonitor
{
    private static readonly object Gate = new();
    private static Timer? _timer;
    private static int _inTick;
    private static int _tick;

    /// <summary>Raised on a worker thread for every request that needs a
    /// verdict. The consent dialog owns the queueing.</summary>
    public static event Action<ConsentRequest>? Requested;

    public static bool Running { get; private set; }

    public static void Start()
    {
        lock (Gate)
        {
            if (Running) return;
            Running = true;
            SnapshotAutoRun();          // baseline: what exists now is not new
            _hostsHash = HashHosts();
            _hostsSnapshot = ReadHostsText();   // pre-change copy for real rollback
            _ifeoKeys = SnapshotIfeo();
            _winlogon = SnapshotWinlogon();
            SnapshotAssoc();
            SnapshotBrowser();
            SnapshotTasks();
            foreach (var kv in ReadDeviceStamp())
                _deviceStamp[kv.Key] = kv.Value;
            _timer = new Timer(_ => Tick(), null, 2500, 2500);
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _timer?.Dispose();
            _timer = null;
            Running = false;
        }
    }

    // ============================ tick ============================

    private static void Tick()
    {
        if (Interlocked.Exchange(ref _inTick, 1) == 1) return;
        try
        {
            var n = Interlocked.Increment(ref _tick);
            if (AppSettings.PermCam) WatchDevices("webcam", "cam");
            if (AppSettings.PermMic) WatchDevices("microphone", "mic");
            if (AppSettings.PermAutoRun) WatchAutoRun();
            if (AppSettings.PermNetwork) WatchNetwork();
            if (AppSettings.PermSystem) WatchSystem();
            // Registry reads are cheap enough for every tick.
            if (AppSettings.PermAssoc) WatchAssoc();
            // The browser watcher hashes Preference files and the task watcher
            // enumerates the Tasks folder — both are file I/O that would add
            // up at 2.5 s cadence. Stagger them to every ~10 s on distinct
            // phases so they never pile onto one tick.
            if (AppSettings.PermBrowser && n % 4 == 1) WatchBrowser();
            if (AppSettings.PermTasks && n % 4 == 3) WatchTasks();
        }
        catch (Exception ex)
        {
            App.DevLog($"behavior: tick — {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
        }
        finally
        {
            Interlocked.Exchange(ref _inTick, 0);
        }
    }

    private static void Raise(ConsentRequest req)
    {
        // Permanent verdicts short-circuit: no dialog, execute immediately.
        var existing = TrustStore.GetDecision(req.Program);
        if (existing is not null)
        {
            TrustStore.AddLog(Path.GetFileName(req.Program), req.Behavior, req.Detail,
                TrustStore.GetAdvice(req.Program) ?? "cached", existing);
            Execute(req, existing);
            return;
        }

        TrustStore.AddLog(Path.GetFileName(req.Program), req.Behavior, req.Detail, "pending", "asked");
        try { Requested?.Invoke(req); }
        catch (Exception ex) { App.DevLog("behavior: raise — " + ex.Message); }
    }

    /// <summary>Carries a deny/allow into real system state.</summary>
    public static void Execute(ConsentRequest req, string decision)
    {
        try
        {
            switch (req.Behavior)
            {
                case "cam":
                case "mic":
                    SetDeviceConsent(req.Behavior == "cam" ? "webcam" : "microphone",
                        req.Program, decision == "deny" ? "Deny" : "Allow");
                    break;

                case "autorun":
                    if (decision == "deny") RemoveAutoRun(req.Detail);
                    break;

                case "network":
                    if (decision == "deny" && req.Program is not "(system)")
                        AddFirewallBlock(req.Program);
                    break;

                case "system":
                    if (decision == "deny") RestoreSystem(req.Detail);
                    else RefreshSystemBaseline();
                    break;

                case "assoc":
                    if (decision == "deny") RestoreAssoc(req.Detail);
                    break;

                case "browser":
                    if (decision == "deny") RestoreBrowser(req.Detail);
                    break;

                case "tasks":
                    if (decision == "deny") RestoreTask(req.Detail);
                    break;
            }
        }
        catch (Exception ex)
        {
            App.DevLog($"behavior: execute {req.Behavior}/{decision} — " + ex.Message);
        }
    }

    // ============================ camera / microphone ============================

    private const string ConsentRoot =
        @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

    /// <summary>Last-seen "device in use" stamps per program, per device kind.</summary>
    private static readonly Dictionary<string, Dictionary<string, long>> _deviceStamp = new();

    private static void WatchDevices(string kind, string behavior)
    {
        if (!_deviceStamp.TryGetValue(kind, out var map))
            _deviceStamp[kind] = map = new Dictionary<string, long>();

        using var root = Registry.CurrentUser.OpenSubKey(
            $@"{ConsentRoot}\{kind}\NonPackaged");
        if (root is null) return;

        foreach (var sub in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(sub);
            if (key is null) continue;
            // The key name is the program path with '\' escaped as '#'.
            var exePath = sub.Replace('#', '\\');
            if (!File.Exists(exePath)) continue;
            if (IsOurs(exePath)) continue;

            var start = key.GetValue("LastUsedTimeStart") is long s ? s : 0L;
            if (start <= 0) continue; // never used

            map.TryGetValue(exePath, out var seen);
            if (seen == 0)
            {
                // Baseline adoption on first sight: devices already in use
                // before the console started do not fire dialogs.
                map[exePath] = start;
                continue;
            }
            if (start == seen) continue;
            map[exePath] = start;

            var decision = TrustStore.GetDecision(exePath);
            if (decision is not null)
            {
                // OS consent already matches the stored verdict via Execute;
                // just log the reuse.
                TrustStore.AddLog(Path.GetFileName(exePath), behavior,
                    Localization.T("Perm_Detail_Device"), "cached", decision);
                continue;
            }

            Raise(new ConsentRequest(behavior, exePath,
                Localization.T("Perm_Detail_Device")));
        }
    }

    /// <summary>Writes Allow/Deny into the OS ConsentStore for a desktop
    /// program — the same switch the Windows privacy page drives.</summary>
    private static void SetDeviceConsent(string kind, string programPath, string value)
    {
        var subName = programPath.Replace('\\', '#');
        using var root = Registry.CurrentUser.CreateSubKey(
            $@"{ConsentRoot}\{kind}\NonPackaged\{subName}");
        if (root is null) { App.DevLog("behavior: consent store open failed for " + programPath); return; }
        root.SetValue("Value", value);
        if (root.GetValue("LastUsedTimeStop") is null) root.SetValue("LastUsedTimeStop", 0L);
        App.DevLog($"behavior: consent {kind} {value} for {programPath}");
    }

    // ============================ auto-run ============================

    private static readonly Dictionary<string, string> AutoRunSeen = new(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<(string Key, string Name, string Command, bool UserHive)> AutoRunSources()
    {
        foreach (var (hive, path, userHive) in new[]
                 {
                     (Registry.CurrentUser,
                         @"Software\Microsoft\Windows\CurrentVersion\Run", true),
                     (Registry.LocalMachine,
                         @"Software\Microsoft\Windows\CurrentVersion\Run", false),
                 })
        {
            using var key = hive.OpenSubKey(path);
            if (key is null) continue;
            foreach (var name in key.GetValueNames())
            {
                var cmd = key.GetValue(name) as string ?? "";
                if (cmd.Length > 0) yield return ($"{(userHive ? "HKCU" : "HKLM")}\\Run\\{name}", name, cmd, userHive);
            }
        }

        var startup = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.Startup));
        if (Directory.Exists(startup))
            foreach (var f in Directory.EnumerateFiles(startup))
                yield return ("startup\\" + Path.GetFileName(f), Path.GetFileName(f), f, true);
    }

    private static void SnapshotAutoRun()
    {
        AutoRunSeen.Clear();
        foreach (var (key, _, cmd, _) in AutoRunSources()) AutoRunSeen[key] = cmd;
    }

    private static void WatchAutoRun()
    {
        foreach (var (key, name, cmd, userHive) in AutoRunSources())
        {
            if (AutoRunSeen.TryGetValue(key, out var seen) && seen == cmd) continue;
            AutoRunSeen[key] = cmd;

            // New entry (or command changed): that is the request.
            var exePath = ExtractExeFromCommand(cmd);
            // Ours / unparsable entries are baselined by the assignment above —
            // a full re-snapshot here would swallow every not-yet-enumerated
            // new entry in the same tick, so just skip this one.
            if (exePath.Length == 0 || IsOurs(exePath)) continue;

            var decision = TrustStore.GetDecision(exePath);
            if (decision is not null)
            {
                TrustStore.AddLog(Path.GetFileName(exePath), "autorun",
                    (userHive ? "HKCU\\" : "HKLM\\") + "Run", "cached", decision);
                if (decision == "deny") RemoveAutoRun(key);
                continue;
            }

            Raise(new ConsentRequest("autorun", exePath,
                (userHive ? "HKCU\\" : "HKLM\\") + "Run\\" + name));
        }
    }

    /// <summary>Pulls the executable path out of a Run command line
    /// ("\"C:\x\a.exe\" -flag" → C:\x\a.exe; "C:\x\a.exe" stays).</summary>
    private static string ExtractExeFromCommand(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : "";
        }
        var space = command.IndexOf(' ');
        return space > 0 ? command[..space] : command;
    }

    private static void RemoveAutoRun(string key)
    {
        try
        {
            if (key.StartsWith("startup\\", StringComparison.OrdinalIgnoreCase))
            {
                var file = key["startup\\".Length..];
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), file);
                if (File.Exists(path)) File.Delete(path);
                App.DevLog("behavior: autorun removed " + path);
                return;
            }

            var hive = key.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase)
                ? Registry.LocalMachine : Registry.CurrentUser;
            var parts = key.Split('\\');
            // HKCU\Run\Name → hive, Run subkey path, value name
            using var runKey = hive.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (runKey is null) { App.DevLog("behavior: autorun remove failed (no key) " + key); return; }
            runKey.DeleteValue(parts[^1], throwOnMissingValue: false);
            App.DevLog("behavior: autorun removed " + key);
        }
        catch (Exception ex)
        {
            // HKLM without admin lands here: logged, surfaced in the dialog.
            App.DevLog("behavior: autorun remove failed — " + ex.Message);
        }
    }

    // ============================ network ============================

    private static readonly HashSet<string> NetSeen = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<int, (string Path, long Stamp)> PidCache = new();
    // PIDs get reused; never trust a path forever.
    private static readonly TimeSpan PidCacheTtl = TimeSpan.FromSeconds(30);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen,
        bool sort, int ipVersion, int tblClass, int reserved);

    private const int AF_INET = 2;
    private const int TCP_TABLE_OWNER_MODULE_CONNECTIONS = 4;

    // 6*DWORD + LARGE_INTEGER + ULONGLONG[16] — fixed by the Windows SDK on
    // both bitnesses. Parsed by hand from a managed copy below, never through
    // Marshal.PtrToStructure (two distinct CLR marshaler crashes traced here).
    private const int TcpRowSize = 160;

    private static void WatchNetwork()
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET,
            TCP_TABLE_OWNER_MODULE_CONNECTIONS, 0);
        if (size <= 0) return;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, true, AF_INET,
                    TCP_TABLE_OWNER_MODULE_CONNECTIONS, 0) != 0) return;

            // Copy once into managed memory and parse by hand: every field
            // read is bounds-checked against managed.Length, so a shrunken
            // table or a size race can never fault the process here.
            var managed = new byte[size];
            Marshal.Copy(buf, managed, 0, size);
            var count = managed.Length >= 4 ? BitConverter.ToInt32(managed, 0) : 0;
            var seenNow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < count; i++)
            {
                var off = 4 + i * TcpRowSize;
                if (off + TcpRowSize > managed.Length) break; // defensive: table shrank

                uint State(int o) => BitConverter.ToUInt32(managed, off + o);
                var state = State(0);
                var remote = State(12);
                var remotePortRaw = State(16);
                var owningPid = (int)State(20);
                if (owningPid <= 4) continue;
                if (owningPid == Environment.ProcessId) continue;

                var remotePort = (int)((remotePortRaw >> 8) & 0xFFFF);
                // Only outbound attempts to real remote endpoints: established
                // or actively connecting, not loopback, not a local listener.
                if (state is not (2u or 5u)) continue; // 2=SYN_SENT 5=ESTABLISHED
                var r0 = remote & 0xFF; var r1 = (remote >> 8) & 0xFF;
                var r2 = (remote >> 16) & 0xFF; var r3 = (remote >> 24) & 0xFF;
                if (r0 == 127 || r0 == 0) continue;
                var remoteIp = $"{r0}.{r1}.{r2}.{r3}:{remotePort}";

                var path = PathForPid(owningPid);
                if (path.Length == 0 || IsOurs(path)) continue;
                if (path.StartsWith(Environment.GetFolderPath(
                        Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase))
                    continue; // OS components: exempt, otherwise every svchost asks

                var decision = TrustStore.GetDecision(path);
                if (decision is not null)
                {
                    // A denied program that still tries: log, firewall rule
                    // already in place from Execute.
                    // The old tag was path+"|asked", so this test could never
                    // match and every tick rewrote the trust store.
                    if (decision == "deny" && NetSeen.Add(path + "|" + remoteIp))
                        TrustStore.AddLog(Path.GetFileName(path), "network", remoteIp,
                            "cached", decision);
                    continue;
                }

                var tag = path + "|asked";
                if (!NetSeen.Add(tag)) continue; // one dialog per program per session
                Raise(new ConsentRequest("network", path, remoteIp));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static string PathForPid(int pid)
    {
        var now = Environment.TickCount64;
        if (PidCache.TryGetValue(pid, out var cached)
            && now - cached.Stamp < PidCacheTtl.TotalMilliseconds) return cached.Path;
        string path = "";
        try
        {
            using var proc = Process.GetProcessById(pid);
            path = proc.MainModule?.FileName ?? "";
        }
        catch { /* access denied / gone */ }
        PidCache[pid] = (path, now);
        if (PidCache.Count > 512)
            PidCache.Clear(); // bounded: a long-running console must not grow forever
        return path;
    }

    private static void AddFirewallBlock(string programPath)
    {
        try
        {
            var psi = new ProcessStartInfo("netsh",
                $"advfirewall firewall add rule name=\"SevenEndpoint · {Path.GetFileName(programPath)}\" " +
                $"dir=out action=block program=\"{programPath}\" enable=yes")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                // An unread stdout pipe can deadlock netsh; we never used it.
                RedirectStandardOutput = false,
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(8000);
            var exit = proc is not null && proc.HasExited ? proc.ExitCode : -1;
            App.DevLog($"behavior: firewall block for {programPath} exit={exit}");
        }
        catch (Exception ex)
        {
            // Needs admin; the dialog warned the user beforehand.
            App.DevLog("behavior: firewall block failed — " + ex.Message);
        }
    }

    // ============================ system tamper ============================

    private static string _hostsHash = "";
    private static Dictionary<string, string> _ifeoKeys = new();
    /// <summary>The hosts file content as seen at start (or after the last
    /// allowed change). A deny writes it back — the old behaviour kept a .bak
    /// for manual rollback, which in practice meant the tamper stayed.</summary>
    private static string _hostsSnapshot = "";
    /// <summary>Winlogon Shell / Userinit as seen at start. A hijacked Shell
    /// value survives reboot, so it belongs in the same tamper net.</summary>
    private static Dictionary<string, string> _winlogon = new();

    private static string HostsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "drivers", "etc", "hosts");

    private static string HashHosts()
    {
        try
        {
            if (!File.Exists(HostsPath)) return "";
            using var fs = File.OpenRead(HostsPath);
            return Convert.ToHexString(SHA256.HashData(fs));
        }
        catch { return ""; }
    }

    private static string ReadHostsText()
    {
        try { return File.Exists(HostsPath) ? File.ReadAllText(HostsPath) : ""; }
        catch { return ""; }
    }

    private static Dictionary<string, string> SnapshotIfeo()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var ifeo = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options");
            if (ifeo is null) return map;
            foreach (var sub in ifeo.GetSubKeyNames())
            {
                using var k = ifeo.OpenSubKey(sub);
                var debugger = k?.GetValue("Debugger") as string;
                if (!string.IsNullOrEmpty(debugger)) map[sub] = debugger;
            }
        }
        catch (Exception ex) { App.DevLog("behavior: IFEO snapshot failed — " + ex.Message); }
        return map;
    }

    private static Dictionary<string, string> SnapshotWinlogon()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var wl = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon");
            foreach (var name in new[] { "Shell", "Userinit" })
            {
                var v = wl?.GetValue(name) as string;
                if (!string.IsNullOrEmpty(v)) map[name] = v;
            }
        }
        catch (Exception ex) { App.DevLog("behavior: Winlogon snapshot failed — " + ex.Message); }
        return map;
    }

    private static void WatchSystem()
    {
        var hosts = HashHosts();
        if (hosts.Length > 0 && _hostsHash.Length > 0 && hosts != _hostsHash)
        {
            _hostsHash = hosts;
            Raise(new ConsentRequest("system", "(hosts)", HostsPath));
        }
        else if (hosts.Length > 0) _hostsHash = hosts;

        var ifeo = SnapshotIfeo();
        foreach (var (exe, debugger) in ifeo)
        {
            if (_ifeoKeys.TryGetValue(exe, out var known) && known == debugger) continue;
            _ifeoKeys[exe] = debugger;
            Raise(new ConsentRequest("system", "(ifeo)", exe + " → " + debugger));
        }

        // Winlogon Shell / Userinit: the values that decide what runs at logon
        // before anything else. A change here is the classic "survives every
        // cleanup" persistence trick, so it gets the same consent flow.
        var wl = SnapshotWinlogon();
        foreach (var (name, value) in wl)
        {
            if (_winlogon.TryGetValue(name, out var known2) && known2 == value) continue;
            _winlogon[name] = value;
            Raise(new ConsentRequest("system", "(winlogon)", "Winlogon\\" + name + " → " + value));
        }
    }

    /// <summary>A deny rolls the tamper back: hosts is rewritten from the
    /// pre-change snapshot (plus a timestamped .bak of the tampered content),
    /// IFEO debugger values and Winlogon hijacks are restored. HKLM writes
    /// need admin; without it the attempt is logged for the dialog.</summary>
    private static void RestoreSystem(string detail)
    {
        try
        {
            if (detail.EndsWith("hosts", StringComparison.OrdinalIgnoreCase))
            {
                var hosts = HostsPath;
                if (File.Exists(hosts))
                {
                    // Keep the tampered content for review, then roll back.
                    File.Copy(hosts, hosts + ".SevenEndpoint." +
                        DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak", overwrite: true);
                    if (_hostsSnapshot.Length == 0)
                    {
                        App.DevLog("behavior: hosts rollback skipped — no trusted snapshot");
                        return;
                    }
                    File.WriteAllText(hosts, _hostsSnapshot);
                }
                _hostsHash = HashHosts();
                App.DevLog("behavior: hosts rolled back from snapshot");
            }
            else if (detail.StartsWith("Winlogon\\", StringComparison.Ordinal))
            {
                var rest = detail["Winlogon\\".Length..];
                var name = rest[..rest.IndexOf(" → ")];
                if (_winlogon.TryGetValue(name, out var original))
                {
                    using var wl = Registry.LocalMachine.OpenSubKey(
                        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", writable: true);
                    wl?.SetValue(name, original);
                    App.DevLog("behavior: winlogon restored " + name);
                }
                _winlogon = SnapshotWinlogon();
            }
            else if (detail.Contains(" → "))
            {
                var exe = detail[..detail.IndexOf(" → ")];
                using var ifeo = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options",
                    writable: true);
                if (ifeo is not null)
                {
                    ifeo.DeleteSubKeyTree(exe, throwOnMissingSubKey: false);
                    App.DevLog("behavior: IFEO hijack removed for " + exe);
                }
                _ifeoKeys = SnapshotIfeo();
            }
        }
        catch (Exception ex)
        {
            App.DevLog("behavior: system restore failed — " + ex.Message);
        }
    }

    private static void RefreshSystemBaseline()
    {
        _hostsHash = HashHosts();
        _hostsSnapshot = ReadHostsText();   // the user allowed the change: adopt
        _ifeoKeys = SnapshotIfeo();
        _winlogon = SnapshotWinlogon();
    }

    // ==================== file association hijack ====================

    /// <summary>Extensions worth watching: every one of them is a launch path
    /// a double-click reaches. A hijacked .exe or .bat "open" command runs in
    /// place of whatever the user clicked.</summary>
    private static readonly string[] AssocExts = { ".exe", ".bat", ".cmd", ".js", ".vbs", ".ps1", ".hta", ".scr" };
    private static readonly string[] AssocClasses = { "exefile", "batfile", "cmdfile", "jsfile", "vbsfile" };

    private static readonly Dictionary<string, string> AssocSeen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Current state of every watched association, keyed
    /// "FileExts|.exe" → UserChoice ProgId and "Classes|exefile" → open command.</summary>
    private static Dictionary<string, string> ReadAssoc()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var fe = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts");
            if (fe is not null)
            {
                foreach (var ext in AssocExts)
                {
                    using var k = fe.OpenSubKey(ext + @"\UserChoice");
                    var progid = k?.GetValue("ProgId") as string;
                    if (!string.IsNullOrEmpty(progid)) map["FileExts|" + ext] = progid;
                }
            }
            foreach (var cls in AssocClasses)
            {
                using var k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Classes\" + cls + @"\shell\open\command");
                var cmd = k?.GetValue(null) as string;
                if (!string.IsNullOrEmpty(cmd)) map["Classes|" + cls] = cmd;
            }
        }
        catch (Exception ex) { App.DevLog("behavior: association snapshot failed — " + ex.Message); }
        return map;
    }

    private static void SnapshotAssoc()
    {
        foreach (var kv in ReadAssoc()) AssocSeen[kv.Key] = kv.Value;
    }

    private static void WatchAssoc()
    {
        foreach (var (key, value) in ReadAssoc())
        {
            if (AssocSeen.TryGetValue(key, out var seen) && seen == value) continue;
            var old = AssocSeen.TryGetValue(key, out var o) ? o : "";
            AssocSeen[key] = value;

            var decision = TrustStore.GetDecision("(assoc)");
            if (decision is not null)
            {
                TrustStore.AddLog("(assoc)", "assoc", key + " → " + value, "cached", decision);
                if (decision == "deny") RestoreAssoc(key + " → " + value + " ← " + old);
                continue;
            }
            Raise(new ConsentRequest("assoc", "(assoc)", key + " → " + value + " ← " + old));
        }
    }

    /// <summary>Deny = write the previous value back. For FileExts UserChoice
    /// the hash guard makes blind writes unreliable, so the choice key is
    /// deleted and Windows re-asks the user — which is a clean reset. For the
    /// Classes open-command the previous command is written verbatim.</summary>
    private static void RestoreAssoc(string detail)
    {
        try
        {
            // detail: "FileExts|.exe → <new> ← <old>" or "Classes|exefile → ..."
            var key = detail[..detail.IndexOf(" → ")];
            var arrow = detail.LastIndexOf(" ← ", StringComparison.Ordinal);
            var old = arrow > key.Length ? detail[(arrow + 3)..] : "";

            if (key.StartsWith("FileExts|", StringComparison.Ordinal))
            {
                var ext = key["FileExts|".Length..];
                using var k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\" + ext,
                    writable: true);
                if (k is not null)
                {
                    k.DeleteSubKeyTree("UserChoice", throwOnMissingSubKey: false);
                    App.DevLog("behavior: assoc UserChoice reset for " + ext);
                }
            }
            else if (key.StartsWith("Classes|", StringComparison.Ordinal))
            {
                var cls = key["Classes|".Length..];
                if (old.Length > 0)
                {
                    using var k = Registry.CurrentUser.CreateSubKey(
                        @"Software\Classes\" + cls + @"\shell\open\command");
                    k?.SetValue(null, old);
                    App.DevLog("behavior: assoc open-command restored for " + cls);
                }
            }
            SnapshotAssoc();
        }
        catch (Exception ex)
        {
            App.DevLog("behavior: assoc restore failed — " + ex.Message);
        }
    }

    // ==================== browser hijack ====================

    /// <summary>What a homepage hijack touches: the policy keys the browsers
    /// honour, the legacy IE Start Page (some hijackers still write it), and
    /// each browser's Preferences/prefs.js content. Only *changes* fire —
    /// baselined at start, so an existing hijack is reported as advisory
    /// rather than blocking whatever the machine shipped with.</summary>
    private static readonly (string Key, string Label)[] BrowserPolicyKeys =
    {
        (@"Software\Policies\Google\Chrome\Homepage", "Chrome Policy Homepage"),
        (@"Software\Policies\Microsoft\Edge\Homepage", "Edge Policy Homepage"),
        (@"Software\Microsoft\Internet Explorer\Main", "IE Start Page"),
    };

    private static readonly string[] BrowserPrefFiles =
    {
        @"Google\Chrome\User Data\Default\Preferences",
        @"Microsoft\Edge\User Data\Default\Preferences",
    };

    private static readonly Dictionary<string, string> BrowserSeen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>State snapshot: registry homepages verbatim, Preferences files
    /// as SHA-256 (cheap to compare every ~10 s; the JSON parse happens only
    /// when a hash actually moved).</summary>
    private static Dictionary<string, string> ReadBrowserState()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var (key, label) in BrowserPolicyKeys)
            {
                using var k = Registry.CurrentUser.OpenSubKey(key);
                var v = key.EndsWith("Main", StringComparison.Ordinal)
                    ? k?.GetValue("Start Page") as string
                    : k?.GetValue(null) as string;
                if (!string.IsNullOrEmpty(v)) map[label] = v;
            }

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var rel in BrowserPrefFiles)
            {
                var path = Path.Combine(local, rel);
                if (!File.Exists(path)) continue;
                using var fs = File.OpenRead(path);
                map[rel] = Convert.ToHexString(SHA256.HashData(fs));
            }

            var roam = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var profiles = Path.Combine(roam, "Mozilla", "Firefox", "Profiles");
            if (Directory.Exists(profiles))
            {
                foreach (var p in Directory.EnumerateDirectories(profiles))
                {
                    var prefs = Path.Combine(p, "prefs.js");
                    if (!File.Exists(prefs)) continue;
                    using var fs = File.OpenRead(prefs);
                    map["Firefox\\" + Path.GetFileName(p)] = Convert.ToHexString(SHA256.HashData(fs));
                }
            }
        }
        catch (Exception ex) { App.DevLog("behavior: browser snapshot failed — " + ex.Message); }
        return map;
    }

    /// <summary>Extracts the human-readable homepage fields out of a changed
    /// Preferences file so the dialog shows what actually moved, not a hash.</summary>
    private static string DescribePreferences(string path)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var homepage = root.TryGetProperty("homepage", out var hp)
                    && hp.ValueKind == System.Text.Json.JsonValueKind.String
                ? hp.GetString() ?? "" : "";
            var startup = "";
            if (root.TryGetProperty("session", out var session)
                && session.TryGetProperty("startup_urls", out var urls)
                && urls.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var parts = new List<string>();
                foreach (var u in urls.EnumerateArray())
                    if (u.ValueKind == System.Text.Json.JsonValueKind.String)
                        parts.Add(u.GetString() ?? "");
                startup = string.Join(", ", parts);
            }
            var text = "homepage=" + homepage;
            if (startup.Length > 0) text += "; startup=" + startup;
            return text;
        }
        catch
        {
            return Localization.T("Beh_PrefsUnparsable");
        }
    }

    /// <summary>prefs.js is JS, not JSON — sniff the homepage / startup lines
    /// the same hijackers write. user_set is the marker of an explicit write;
    /// a missing or empty value means the change was Firefox housekeeping.</summary>
    private static string DescribeFirefoxPrefs(string path)
    {
        try
        {
            var homepage = "";
            var startup = "";
            foreach (var line in File.ReadLines(path))
            {
                if (line.Contains("startup.homepage_override_url", StringComparison.Ordinal))
                    homepage = ExtractPrefString(line);
                else if (line.Contains("browser.startup.homepage", StringComparison.Ordinal)
                    && !line.Contains("override", StringComparison.Ordinal))
                    homepage = ExtractPrefString(line);
                else if (line.Contains("browser.startup.pages", StringComparison.Ordinal))
                    startup = ExtractPrefString(line);
            }
            var text = "homepage=" + homepage;
            if (startup.Length > 0) text += "; startup=" + startup;
            return text;
        }
        catch
        {
            return "homepage=";
        }
    }

    private static string ExtractPrefString(string line)
    {
        // user_pref("name", "value");
        var q1 = line.IndexOf('"', line.IndexOf(',') > 0 ? line.IndexOf(',') : 0);
        if (q1 < 0) return "";
        var q2 = line.IndexOf('"', q1 + 1);
        return q2 > q1 ? line[(q1 + 1)..q2] : "";
    }

    /// <summary>True when the Preferences/prefs.js description contains an
    /// external homepage or startup URL — the only shapes a hijack takes.
    /// Empty or internal (edge://, chrome://, about:) values are the browsers'
    /// own writes and count as noise.</summary>
    private static bool HasExternalHomepage(string desc)
    {
        // "homepage=<url>" / "startup=<url[, url]>" segments from
        // DescribePreferences (or the prefs.js sniff below).
        foreach (var part in desc.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = part.Trim();
            if (t.StartsWith("homepage=", StringComparison.Ordinal))
            {
                var v = t["homepage=".Length..].Trim();
                if (v.Length > 0 && !IsInternalUrl(v)) return true;
            }
            else if (t.StartsWith("startup=", StringComparison.Ordinal))
            {
                var v = t["startup=".Length..].Trim();
                if (v.Length > 0 && !IsInternalUrl(v)) return true;
            }
        }
        return false;
    }

    private static bool IsInternalUrl(string url) =>
        url.StartsWith("edge://", StringComparison.Ordinal)
        || url.StartsWith("chrome://", StringComparison.Ordinal)
        || url.StartsWith("about:", StringComparison.Ordinal)
        || url.StartsWith("edge-search-bar://", StringComparison.Ordinal);

    private static void SnapshotBrowser()
    {
        foreach (var kv in ReadBrowserState()) BrowserSeen[kv.Key] = kv.Value;
    }

    private static void WatchBrowser()
    {
        foreach (var (key, value) in ReadBrowserState())
        {
            if (BrowserSeen.TryGetValue(key, out var seen) && seen == value) continue;
            var old = BrowserSeen.TryGetValue(key, out var o) ? o : "";
            BrowserSeen[key] = value;

            // For Preferences files translate the hash delta into what moved.
            // The browsers rewrite these files constantly for their own
            // bookkeeping; only an *external* homepage / startup URL is a
            // hijack signal. A change without one is adopted silently —
            // otherwise every Edge session spams the consent queue.
            if (key.EndsWith("Preferences", StringComparison.Ordinal)
                || key.EndsWith("prefs.js", StringComparison.Ordinal))
            {
                var desc = key.EndsWith("prefs.js", StringComparison.Ordinal)
                    ? DescribeFirefoxPrefs(Path.Combine(Environment.GetFolderPath(
                        Environment.SpecialFolder.ApplicationData), "Mozilla", "Firefox", "Profiles", key["Firefox\\".Length..], "prefs.js"))
                    : DescribePreferences(Path.Combine(Environment.GetFolderPath(
                        Environment.SpecialFolder.LocalApplicationData), key));
                if (!HasExternalHomepage(desc))
                {
                    App.DevLog("behavior: browser pref self-write adopted " + key);
                    continue;
                }
            }

            var detail = key.EndsWith("Preferences", StringComparison.Ordinal)
                ? key + " → " + DescribePreferences(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), key))
                : key + " → " + value;

            var decision = TrustStore.GetDecision("(browser)");
            if (decision is not null)
            {
                TrustStore.AddLog("(browser)", "browser", detail, "cached", decision);
                if (decision == "deny") RestoreBrowser(key + " ← " + old);
                continue;
            }
            Raise(new ConsentRequest("browser", "(browser)", detail));
        }
    }

    /// <summary>Deny = restore the registry homepage from the baseline. A
    /// Preferences file cannot be surgically reverted from a hash, so the
    /// tampered file is preserved as a .bak for the browser to re-sync and the
    /// attempt is logged — registry restore is the effective part.</summary>
    private static void RestoreBrowser(string detail)
    {
        try
        {
            // detail: "<key> ← <old>" — the old value may be empty when the
            // watched value did not exist before, so anchor parsing on the
            // marker's presence, not on a non-negative length.
            var marker = detail.IndexOf(" ← ", StringComparison.Ordinal);
            if (marker < 0) return;
            var key = detail[..marker];
            var old = detail[(marker + 3)..];

            if (key.EndsWith("Preferences", StringComparison.Ordinal))
            {
                var path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), key);
                if (File.Exists(path))
                    File.Copy(path, path + ".SevenEndpoint." +
                        DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak", overwrite: true);
                App.DevLog("behavior: browser preferences tamper denied (bak kept) " + key);
            }
            else if (old.Length > 0)
            {
                var regKey = key switch
                {
                    "Chrome Policy Homepage" => @"Software\Policies\Google\Chrome\Homepage",
                    "Edge Policy Homepage" => @"Software\Policies\Microsoft\Edge\Homepage",
                    _ => @"Software\Microsoft\Internet Explorer\Main",
                };
                using var k = Registry.CurrentUser.OpenSubKey(regKey, writable: true);
                if (k is not null)
                {
                    k.SetValue(regKey.EndsWith("Main", StringComparison.Ordinal) ? "Start Page" : null,
                        old);
                    App.DevLog("behavior: browser homepage restored " + key);
                }
            }
            SnapshotBrowser();
        }
        catch (Exception ex)
        {
            App.DevLog("behavior: browser restore failed — " + ex.Message);
        }
    }

    // ==================== scheduled task hijack ====================

    /// <summary>
    /// Task watching goes through the Task Scheduler COM API, not the
    /// System32\Tasks folder: the directory ACL denies listing to normal
    /// processes outright (verified — even \ls\ gets Permission denied), so a
    /// file walk sees nothing. The Schedule service answers everyone.
    /// </summary>
    private static readonly Dictionary<string, (long State, long Stamp)> TaskSeen = new(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, (long, long)> ReadTasks()
    {
        var map = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return map;
            dynamic svc = Activator.CreateInstance(type)!;
            try
            {
                svc.Connect();
                dynamic root = svc.GetFolder("\\");
                try { WalkFolder(root, map); }
                finally { Marshal.FinalReleaseComObject(root); }
            }
            finally { Marshal.FinalReleaseComObject(svc); }
        }
        catch (Exception ex)
        {
            App.DevLog("behavior: tasks read — " + ex.Message);
        }
        return map;
    }

    private static void WalkFolder(dynamic folder, Dictionary<string, (long, long)> map)
    {
        try
        {
            foreach (dynamic t in folder.GetTasks(0))
            {
                var p = (string)t.Path;
                // Signature: run state + last-run time. New and deleted tasks
                // always differ by name; a content edit usually flips nothing
                // here, which the new-name net already covers for hijacks —
                // a hijack virtually always REGISTERs a new task.
                map[p] = ((long)(int)t.State, ((DateTime)t.LastRunTime).Ticks);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("behavior: tasks walk — " + ex.GetType().Name + ": " + ex.Message);
        }
        try
        {
            foreach (dynamic f in folder.GetFolders(0))
                WalkFolder(f, map);
        }
        catch (Exception ex)
        {
            App.DevLog("behavior: tasks folders — " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static void SnapshotTasks()
    {
        foreach (var kv in ReadTasks()) TaskSeen[kv.Key] = kv.Value;
    }

    private static void WatchTasks()
    {
        foreach (var (path, stamp) in ReadTasks())
        {
            if (TaskSeen.TryGetValue(path, out var seen) && seen == stamp) continue;
            var isNew = !TaskSeen.ContainsKey(path);
            TaskSeen[path] = stamp;
            if (!isNew) continue;   // a re-registered state flip is noise here

            var decision = TrustStore.GetDecision("(tasks)");
            if (decision is not null)
            {
                TrustStore.AddLog("(tasks)", "tasks", string.Format(Localization.T("Perm_NewTask"), path), "cached", decision);
                if (decision == "deny") RestoreTask(path);
                continue;
            }
            Raise(new ConsentRequest("tasks", "(tasks)", string.Format(Localization.T("Perm_NewTask"), path)));
        }
    }

    /// <summary>Deny = delete the task registration through the same COM API.
    /// Deleting from the root folders needs admin; elsewhere the delete
    /// fails and the log says so.</summary>
    private static void RestoreTask(string path)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return;
            dynamic svc = Activator.CreateInstance(type)!;
            try
            {
                svc.Connect();
                var idx = path.LastIndexOf('\\');
                dynamic parent = svc.GetFolder(idx <= 0 ? "\\" : path[..idx]);
                try
                {
                    parent.DeleteTask(path[(idx + 1)..], 0);
                    App.DevLog("behavior: task deleted " + path);
                }
                finally { Marshal.FinalReleaseComObject(parent); }
            }
            finally { Marshal.FinalReleaseComObject(svc); }
        }
        catch (Exception ex)
        {
            App.DevLog("behavior: task delete failed (admin?) — " + ex.Message);
        }
        finally
        {
            TaskSeen.Remove(path);
        }
    }

    // ============================ helpers ============================

    private static bool IsOurs(string path) =>
        path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the ConsentStore once at startup so programs already on
    /// devices before launch do not fire dialogs for their current session.</summary>
    private static Dictionary<string, Dictionary<string, long>> ReadDeviceStamp()
    {
        var root2 = new Dictionary<string, Dictionary<string, long>>();
        foreach (var kind in new[] { "webcam", "microphone" })
        {
            var map = new Dictionary<string, long>();
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(
                    $@"{ConsentRoot}\{kind}\NonPackaged");
                if (root is null) { root2[kind] = map; continue; }
                foreach (var sub in root.GetSubKeyNames())
                {
                    using var key = root.OpenSubKey(sub);
                    var start = key?.GetValue("LastUsedTimeStart") is long s ? s : 0L;
                    if (start > 0) map[sub.Replace('#', '\\')] = start;
                }
            }
            catch (Exception ex) { App.DevLog("behavior: privacy snapshot failed — " + ex.Message); }
            root2[kind] = map;
        }
        return root2;
    }
}
