using Microsoft.UI.Xaml;
using SevenEndpoint.Console.Services;

namespace SevenEndpoint.Console;

public partial class App : Application
{
    public static Window? MainWindow { get; private set; }

    /// <summary>Crash log lives next to settings.json so the crash
    /// diagnostics window can point the user straight at it.</summary>
    public static string CrashLogPath { get; } = System.IO.Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
        "SevenEndpoint", "crash-log.txt");

    public App()
    {
        InitializeComponent();

        // Windows 11 ships Segoe Fluent Icons; Windows 10 / LTSC / debloated
        // images do not, which turns every PUA FontIcon glyph into an empty
        // box. Register the bundled font before any XAML window is created.
        Services.FontBootstrap.Ensure();

        // Load preferences before anything consults them: the single-instance
        // and diagnostics switches below are developer-mode toggles stored in
        // settings.json, and a crash may land before OnLaunched runs.
        AppSettings.Load();

        // Arm the anti-kill guard from the persisted setting (local Settings
        // switch or fleet console — they share this one field). The event keeps
        // the guard in sync for the rest of the process when either side flips.
        AppSettings.AntiKillChanged += (_) => ApplyAntiKillGuard();

        // The saved language has to be live before the first window exists: the
        // disabled screen can be raised straight from OnLaunched, and its text
        // is read once per second from whatever Localization currently holds.
        Localization.SetLanguage(AppSettings.LanguageId);

        // Modification plugins overlay strings/settings; feature and resource
        // plugins are read from the same store. No rule-cache rebuild yet —
        // the categories are built lazily on first access.
        PluginRuntime.Refresh(invalidateRules: false);

        // "Start with Windows" is on until the user decides otherwise — the Run
        // key is created here, so a fresh install is already in the startup list.
        AppSettings.ApplyAutoRunDefault();

        // Per-process WebView2 user-data folder. Developer mode allows several
        // console instances at once; sharing one folder makes the browser
        // processes marshal COM calls across the wrong instance and hard-crash
        // the app (RPC_E_WRONG_THREAD) the moment a chain report is opened.
        // The variable is read by WebView2 itself when an environment is
        // created; setting it process-locally touches nothing outside.
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER",
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SevenEndpoint", "webview2-" + Environment.ProcessId));

        // Hard-crash forensics: native fail-fasts (0xC000040B) bypass every
        // managed handler above, so the CLR's own dump writer is armed before
        // anything else can go wrong. The dump lands next to the other logs
        // and the diagnostics window's stack stays untouched.
        var dumpDir = System.IO.Path.Combine(
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
            "SevenEndpoint", "dumps");
        System.IO.Directory.CreateDirectory(dumpDir);
        Environment.SetEnvironmentVariable("DOTNET_DbgEnableMiniDump", "1");
        Environment.SetEnvironmentVariable("DOTNET_DbgMiniDumpType", "2");
        Environment.SetEnvironmentVariable("DOTNET_DbgMiniDumpName",
            System.IO.Path.Combine(dumpDir, "failfast-" + Environment.ProcessId + ".dmp"));
        Environment.SetEnvironmentVariable("DOTNET_EnableCrashReport", "1");

        // WebView2 loader: in a compressed single-file bundle the native
        // WebView2Loader.dll is NOT extracted next to the runtime, and the
        // P/Invoke probe only looks in AppContext.BaseDirectory (the unpack
        // folder in single-file mode) — EnsureCoreWebView2Async then dies with
        // COMException 0x8007007E. Load it explicitly from the real EXE folder
        // (it ships as a sidecar file); once mapped, every later DllImport
        // resolves against the loaded module.
        try
        {
            var exeDir = System.IO.Path.GetDirectoryName(System.Environment.ProcessPath);
            if (!string.IsNullOrEmpty(exeDir))
            {
                var loader = System.IO.Path.Combine(exeDir, "WebView2Loader.dll");
                var ok = System.IO.File.Exists(loader);
                DevLog($"webview2 loader: path={loader} exists={ok}");
                if (ok)
                {
                    System.Runtime.InteropServices.NativeLibrary.Load(loader);
                    DevLog("webview2 loader: pre-loaded");
                }
            }
        }
        catch (Exception ex)
        {
            DevLog("webview2 loader pre-load failed: " + ex.Message);
        }

        // A UI-thread exception is a crash: write the log, bring up the
        // crash diagnostics window, then shut down. Swallowing and continuing
        // would leave the console in an unknown state.
        UnhandledException += (s, e) =>
        {
            Crash("UNHANDLED", e.Exception);
            e.Handled = true;
            Environment.Exit(1);
        };

        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            Crash("APPDOMAIN", e.ExceptionObject as Exception);
            Environment.Exit(1);
        };

        TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            Log("TASK", e.Exception);
            e.SetObserved();
        };
    }

    private static void Crash(string kind, Exception? ex)
    {
        Log(kind, ex);
        DevLog($"crash ({kind}): {ex?.GetType().Name}: {ex?.Message}\n{ex?.StackTrace}");
        if (AppSettings.Diagnostics)
        {
            LaunchCrashDiagnostics();
        }
        else
        {
            DevLog("diagnostics disabled by developer mode - not launching the diagnostics window");
        }
    }

    /// <summary>Developer-mode verbose log. Off unless the developer page
    /// enables it; every call is a no-op that costs one boolean check.</summary>
    public static void DevLog(string message)
    {
        if (!AppSettings.DebugMode)
        {
            return;
        }

        try
        {
            var path = System.IO.Path.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                "SevenEndpoint", "debug-log.txt");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            System.IO.File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}\n");
        }
        catch
        {
            // logging must never throw
        }
    }

    /// <summary>
    /// Wraps a fire-and-forget async operation so a fault is written to the
    /// crash log instead of reaching the global handler, which terminates the
    /// process. Use this for every async void UI handler and every
    /// `_ = Task.Run(...)` that the user can trigger: an unhandled exception
    /// there would otherwise close the console mid-click.
    /// </summary>
    public static async void Guard(string tag, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log("GUARD:" + tag, ex);
        }
    }

    /// <summary>Synchronous flavour for fire-and-forget Task.Run bodies.</summary>
    public static void GuardSync(string tag, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log("GUARD:" + tag, ex);
        }
    }

    private static void Log(string kind, Exception? ex)
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CrashLogPath)!);
            System.IO.File.AppendAllText(CrashLogPath,
                $"===== {kind} {DateTime.Now:O} =====\n{ex}\n\n");
        }
        catch
        {
            // never let logging kill the app
        }
    }

    /// <summary>Appends a plain line to the crash log — used to record what the
    /// diagnostics hand-off did, so a silent failure is still explainable.</summary>
    private static void Trace(string message)
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CrashLogPath)!);
            System.IO.File.AppendAllText(CrashLogPath, $"[launch] {DateTime.Now:O} {message}\n");
        }
        catch
        {
            // tracing must never throw
        }
    }

    /// <summary>Starts SevenEndpointCrashDiagnostics.exe from the app folder,
    /// passing the main exe and the crash log so the diagnostics window can
    /// offer "Restart" and show where the details were saved.</summary>
    private static void LaunchCrashDiagnostics()
    {
        try
        {
            // Single-file publish unpacks to %TEMP%; AppContext.BaseDirectory
            // points there, so the sibling exe must be resolved from the real
            // process path instead.
            var exeDir = System.IO.Path.GetDirectoryName(System.Environment.ProcessPath ?? string.Empty)
                         ?? AppContext.BaseDirectory;
            var crashExe = System.IO.Path.Combine(exeDir, "SevenEndpointCrashDiagnostics.exe");
            if (!System.IO.File.Exists(crashExe))
            {
                Trace($"diagnostics exe missing: {crashExe}");
                return;
            }

            var mainExe = System.Environment.ProcessPath ?? string.Empty;
            // The diagnostics window deliberately never reads settings.json
            // (it may be the corrupted thing that caused the crash), so the
            // saved language travels on the command line instead.
            var psi = new System.Diagnostics.ProcessStartInfo(crashExe,
                $"\"{mainExe}\" \"{CrashLogPath}\" --lang {AppSettings.LanguageId}")
            {
                UseShellExecute = false,
                WorkingDirectory = exeDir,
            };
            // never hand the crash-test hook to the diagnostics window, or its
            // "Restart" would relaunch the main app straight into another crash
            psi.EnvironmentVariables.Remove("SEVENENDPOINT_CRASH_TEST");
            var child = System.Diagnostics.Process.Start(psi);
            Trace($"started diagnostics pid={child?.Id.ToString() ?? "null"} from {crashExe}");
        }
        catch (Exception ex)
        {
            // diagnostics is best-effort; never throw from a crash handler
            Trace("start diagnostics failed: " + ex);
        }
    }

    /// <summary>
    /// Spawns a background watchdog (the diagnostics exe with --watch) that
    /// waits for this process to exit. Deaths the in-process handlers cannot
    /// report — the process killed from Task Manager, a native crash, a
    /// hard-terminated run — still get a diagnostics window out of it. A
    /// normal close is signalled through <see cref="WatchEventName"/> so the
    /// watchdog exits silently; anything else with a non-zero exit code opens
    /// the window.
    /// </summary>
    private static void LaunchCrashWatchdog()
    {
        try
        {
            var exeDir = System.IO.Path.GetDirectoryName(System.Environment.ProcessPath ?? string.Empty)
                         ?? AppContext.BaseDirectory;
            var crashExe = System.IO.Path.Combine(exeDir, "SevenEndpointCrashDiagnostics.exe");
            if (!System.IO.File.Exists(crashExe))
            {
                Trace($"watchdog exe missing: {crashExe}");
                return;
            }

            var psi = new System.Diagnostics.ProcessStartInfo(crashExe,
                $"--watch {System.Environment.ProcessId} --lang {AppSettings.LanguageId}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = exeDir,
            };
            psi.EnvironmentVariables.Remove("SEVENENDPOINT_CRASH_TEST");
            var child = System.Diagnostics.Process.Start(psi);
            Trace($"watchdog spawned pid={child?.Id.ToString() ?? "null"} for pid={System.Environment.ProcessId}");
        }
        catch (Exception ex)
        {
            // watchdog is best-effort; never throw from the launch path
            Trace("spawn watchdog failed: " + ex);
        }
    }

    /// <summary>The per-pid event the watchdog waits on; the main app sets it
    /// when the window closes normally so the watchdog knows the exit was
    /// deliberate.</summary>
    public static string WatchEventName(int pid) => $"Local\\SevenEndpoint.Watch.{pid}";

    // ===================== fleet anti-kill self-guard =====================
    // The cloud can arm "anti-kill": instead of falling into the crash-
    // diagnostics recovery environment after a hard kill (Task Manager,
    // taskkill /f, ...) the client must come straight back. A dead process
    // cannot resurrect itself, so a second instance of this very exe runs
    // headless as `--guard <pid>`: it waits for the parent to exit, and when
    // the watchdog event was NOT signalled (a deliberate close always signals
    // it) the parent is relaunched. The restarted process re-arms its own
    // guard, so the cycle continues until the policy is lifted.

    private static System.Diagnostics.Process? _selfGuard;

    /// <summary>Starts the headless self-guard for this process if not already
    /// running. Called when the fleet policy arms antiKill.</summary>
    public static void EnsureSelfGuard()
    {
        try
        {
            if (_selfGuard is { HasExited: false }) return;
            var exe = System.Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var psi = new System.Diagnostics.ProcessStartInfo(exe,
                $"--guard {System.Environment.ProcessId}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            _selfGuard = System.Diagnostics.Process.Start(psi);
            Trace($"self-guard spawned pid={_selfGuard?.Id.ToString() ?? "null"} for pid={System.Environment.ProcessId}");
        }
        catch (Exception ex) { Trace("self-guard spawn failed: " + ex.Message); }
    }

    /// <summary>Stops the self-guard (policy disarmed or fleet disabled), so a
    /// deliberate close is no longer followed by a resurrection.</summary>
    public static void StopSelfGuard()
    {
        try
        {
            if (_selfGuard is { HasExited: false })
            {
                _selfGuard.Kill(true);
                Trace("self-guard stopped");
            }
        }
        catch (Exception ex) { Trace("self-guard stop failed: " + ex.Message); }
        _selfGuard = null;
    }

    /// <summary>Single arming point for the anti-kill guard. AppSettings.AntiKill
    /// is the one true state shared by the local Settings switch and the fleet
    /// console's "Enable anti-kill" policy: whichever flips it lands here, so
    /// the running guard always mirrors the persisted setting. Idempotent —
    /// Save()/startup re-apply the same value without spawning a second watcher.
    /// Safe from the constructor too: before OnLaunched the guard process has
    /// not been identified yet, but EnsureSelfGuard simply no-ops when the
    /// process is already headless (it only ever runs in the interactive one).</summary>
    public static void ApplyAntiKillGuard()
    {
        if (AppSettings.AntiKill) EnsureSelfGuard();
        else StopSelfGuard();
    }

    /// <summary>Handles `--guard <pid>`: watch the given process; when it exits
    /// without the per-pid watchdog event being set (i.e. it was killed) start
    /// a fresh main process. Returns true when the args match and this run is
    /// consumed by the guard.</summary>
    private static bool TryRunSelfGuard(string[] argv)
    {
        if (argv.Length < 2 || argv[0] != "--guard") return false;
        if (!int.TryParse(argv[1], out var pid)) return true;
        try
        {
            var parent = System.Diagnostics.Process.GetProcessById(pid);
            parent.WaitForExit();
            // A deliberate shutdown signals the watchdog event first. If the
            // event is absent or unset the process died hard — bring it back.
            var signalled = false;
            try
            {
                using var evt = System.Threading.EventWaitHandle.OpenExisting(WatchEventName(pid));
                signalled = evt.WaitOne(0);
            }
            catch { /* event never created — treat as a hard death */ }
            if (!signalled)
            {
                var exe = System.Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    Trace($"self-guard: pid {pid} died hard — relaunching");
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
                    {
                        UseShellExecute = true,
                    });
                }
            }
        }
        catch (ArgumentException)
        {
            // Parent already gone before we attached. If it went down within a
            // second of arming anti-kill the safest read is a hard kill.
            var exe = System.Environment.ProcessPath;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe!) { UseShellExecute = true }); }
            catch { }
        }
        catch (Exception ex) { Trace("self-guard: " + ex.Message); }
        Environment.Exit(0);
        return true;
    }

    /// <summary>Signals this run's watchdog that the shutdown is normal. Safe
    /// to call when no watchdog exists — opening the event simply fails.</summary>
    private static void SignalCrashWatchdog()
    {
        try
        {
            using var evt = System.Threading.EventWaitHandle.OpenExisting(
                WatchEventName(System.Environment.ProcessId));
            evt.Set();
        }
        catch
        {
            // no watchdog for this pid (older build, spawn failed) — nothing to signal
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Anti-kill self-guard: this process was started by the fleet engine
        // purely to watch its parent and restart it after a hard kill. It must
        // never touch the single-instance mutex or any UI — run and return.
        if (TryRunSelfGuard(System.Environment.GetCommandLineArgs()))
        {
            return;
        }

        // Arm the persisted anti-kill guard now that this is confirmed the
        // interactive instance (the headless guard returned above). No-op when
        // the setting is off; idempotent when it is already armed.
        ApplyAntiKillGuard();

        // An elevated worker: this process was started only to perform one
        // administrative operation and must not show anything. Checked before
        // everything else so it never touches the single-instance mutex.
        if (Services.Elevation.TryRunHeadless(System.Environment.GetCommandLineArgs()))
        {
            Exit();
            return;
        }

        // Test hook: set SEVENENDPOINT_CRASH_TEST=1 to force a crash on launch
        // and exercise the diagnostics path end to end.
        if (System.Environment.GetEnvironmentVariable("SEVENENDPOINT_CRASH_TEST") == "1")
        {
            throw new InvalidOperationException(
                "Forced crash for diagnostics testing (SEVENENDPOINT_CRASH_TEST=1).");
        }

        // Restart() needs to hand the single-instance mutex back, and that lives
        // on the instance, not on the static class.
        _current = this;

        // A lockout takes over the screen instead of leaving a dialog that can
        // be dismissed and immediately retried.
        Services.AccessControl.Locked += Views.LockScreenHost.Show;

        // A previous run killed mid-lockout leaves the hardening policy keys
        // set and a persisted countdown. Only when a stale lock is on file do
        // we touch the registry at all — a machine with genuine group policies
        // must keep them — then re-arm the screen for whatever time is left
        // (no-op when nothing is armed).
        if (AppSettings.LockUntilUtc is not null)
        {
            Services.LockHardening.Relax();
        }
        Views.LockScreenHost.Show();

        // Safe Mode skips HKCU Run, Startup and Task Scheduler; if the machine
        // was booted into it while a lockout is armed, raise the screen here and
        // keep the mirrored deadline and policy keys alive for the session.
        Services.OfflineGuard.CheckSafeModeAndArm();

        DevLog($"app start pid={System.Diagnostics.Process.GetCurrentProcess().Id} "
               + $"v={typeof(App).Assembly.GetName().Version}");

        // Single instance: a second launch brings the running window to the
        // foreground instead of starting a second process. Developer mode can
        // lift the limit to run several consoles side by side.
        var scanTarget = ScanTargetFromArgs();
        _instanceMutex = null;
        if (AppSettings.SingleInstance)
        {
            _instanceMutex = new System.Threading.Mutex(true, MutexName, out var createdNew);
            if (!createdNew)
            {
                // A context-menu scan is a request, not a second console: hand
                // the path to the resident instance and get out of the way
                // instead of bringing a window to the front.
                if (scanTarget is not null)
                {
                    var forwarded = Services.ScanBridge.TrySend(scanTarget);
                    DevLog("scan request forwarded to the resident instance: " + forwarded);
                    _instanceMutex = null;
                    Exit();
                    return;
                }

                DevLog("second instance blocked by the single-process limit");
                // Nudge the resident instance first: a background launch has no
                // visible window, so there may be no handle to restore.
                WakeResidentInstance();
                BringExistingToFront();
                _instanceMutex = null;
                Exit();
                return;
            }
        }
        else
        {
            DevLog("single-process limit disabled by developer mode");
        }

        // The Run entry may still point at an older copy — the folder was moved,
        // or a newer build was published elsewhere. Re-point it before the window
        // comes up so logon always launches this very executable.
        if (Autorun.EnsureCurrentPath())
        {
            DevLog("startup entry re-pointed at the running executable");
        }

        // A killed or hard-crashed run cannot run its own handlers; this
        // external watchdog is the only thing that can report that death.
        // Spawned before the window so a crash during window construction is
        // still covered.
        LaunchCrashWatchdog();

        MainWindow = new MainWindow();
        StartStorageHousekeeping();
        // WinUI 3 has no OnExit override; the window closing is app shutdown.
        MainWindow.Closed += (s, e) =>
        {
            // tell this run's watchdog the shutdown was deliberate
            SignalCrashWatchdog();

            // let a later launch take the mutex immediately instead of waiting
            // out the abandoned-mutex grace period
            try
            {
                _instanceMutex?.ReleaseMutex();
            }
            catch
            {
                // never owned / already released — nothing to do
            }
            _instanceMutex?.Dispose();
            _instanceMutex = null;
            _wakeEvent?.Dispose();
            _wakeEvent = null;
        };

        _wakeEvent = new System.Threading.EventWaitHandle(
            false, System.Threading.EventResetMode.AutoReset, WakeEventName, out _);

        // A --startup launch comes from the Run key at logon: the console stays
        // in the background with only its tray icon, and never pops a window
        // over the desktop the user is trying to use.
        if (IsStartupLaunch() || scanTarget is not null)
        {
            DevLog(scanTarget is not null
                ? "scan launch: staying in the background"
                : "startup launch: staying in the background");
            StartWakeListener();
        }
        else
        {
            // Launching the console is the same action as opening it from the
            // tray, so it goes through the same policy: when "open the console"
            // sits behind a level, the window waits for the proof instead of
            // appearing first and asking afterwards.
            if (MainWindow is MainWindow shell) shell.RevealWithPolicy();
            else MainWindow.Activate();
        }

        // Receive context-menu requests from later short-lived processes, then
        // run the one we were launched with (if any).
        Services.ExplorerMenu.Apply();
        // The Explorer entry's label is written into the registry, so it does
        // not follow a language switch on its own. Rewriting on Changed keeps
        // the one piece of UI that lives outside the app in step.
        Services.Localization.Changed += (s, e) => Services.ExplorerMenu.Apply();
        Services.ScanBridge.StartListener(path =>
        {
            if (MainWindow is MainWindow resident)
            {
                resident.ScanFromShell(path);
            }
            return System.Threading.Tasks.Task.CompletedTask;
        });

        if (scanTarget is not null && MainWindow is MainWindow self)
        {
            self.ScanFromShell(scanTarget);
        }

        // Test hook: SEVENENDPOINT_WEBGUARD_PROBE=1 starts the 127.0.0.1:80
        // warning responder without writing hosts, so the block page can be
        // fetched with curl while the app runs unelevated.
        if (System.Environment.GetEnvironmentVariable("SEVENENDPOINT_WEBGUARD_PROBE") == "1")
        {
            DevLog("webguard: probe responder requested through the environment");
            Services.WebGuard.StartForProbe();
        }

    }

    /// <summary>The file passed after <c>--scan</c> by the Explorer entry.</summary>
    private static string? ScanTargetFromArgs()
    {
        var args = System.Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--scan", System.StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    /// <summary>True when this launch carries the --startup flag the Run key writes.</summary>
    private static bool IsStartupLaunch()
    {
        foreach (var arg in System.Environment.GetCommandLineArgs())
        {
            if (string.Equals(arg, "--startup", System.StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private const string WakeEventName = "Local\\SevenEndpointConsole.Wake";
    private static System.Threading.EventWaitHandle? _wakeEvent;

    /// <summary>
    /// Listens for the "user launched the console again" signal. Without this a
    /// background instance is unreachable: its window is hidden, so it has no
    /// main window handle for the second instance to restore.
    /// </summary>
    private void StartWakeListener()
    {
        System.Threading.Tasks.Task.Run(() =>
        {
            var wake = _wakeEvent;
            if (wake is null)
            {
                return; // no handle: spinning here would peg a core at 100%
            }

            while (true)
            {
                try
                {
                    wake.WaitOne();
                }
                catch
                {
                    return; // handle disposed: the app is going down
                }

                var window = MainWindow as MainWindow;
                if (window is null)
                {
                    return;
                }
                window.DispatcherQueue.TryEnqueue(() => UiSafe.Run("App:513", window.RevealWithPolicy));
            }
        });
    }

    private static App? _current;

    /// <summary>
    /// Tray "Restart": start a fresh copy, then shut this one down.
    /// <para>
    /// The single-instance mutex has to be handed back *before* the child
    /// launches, otherwise the child sees an existing instance, nudges it (us)
    /// and exits — and nothing restarts.
    /// </para>
    /// </summary>
    public static void Restart()
    {
        try
        {
            var exe = System.Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                return;
            }

            DevLog("restart requested");
            var mutex = _current?._instanceMutex;
            try
            {
                mutex?.ReleaseMutex();
            }
            catch
            {
                // never owned / already released — nothing to do
            }
            mutex?.Dispose();
            if (_current is not null)
            {
                _current._instanceMutex = null;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            DevLog("restart failed: " + ex.Message);
        }

        // take the tray icon down with us, then shut the app off
        if (MainWindow is MainWindow window)
        {
            try
            {
                window.ExitFromTray();
            }
            catch
            {
                // the window is already going away
            }
        }
        _current?.Exit();
    }

    /// <summary>Signals the resident instance to show its window.</summary>
    private static void WakeResidentInstance()
    {
        try
        {
            using var wake = System.Threading.EventWaitHandle.OpenExisting(WakeEventName);
            _ = wake.Set();
            DevLog("wake signal sent to the resident instance");
        }
        catch
        {
            // no resident listener (older build, or developer mode): fall back
            // to restoring a visible window, which BringExistingToFront does
        }
    }

    // ---- storage housekeeping ----
    private const long PluginCacheBudgetBytes = 256L * 1024 * 1024;
    private const long PluginCacheTargetBytes = 192L * 1024 * 1024;
    private const int CrashDumpsKept = 10;

    /// <summary>
    /// Clears what accumulates in the app data folder across runs. The WebView2
    /// profile folder is created per process id, so every launch that gets a
    /// new pid leaves about 5 MB behind for good; settings writes interrupted
    /// by a crash leave their temp file; crash dumps and the plugin resource
    /// cache have no upper bound of their own. Runs on a background thread
    /// once the window exists, and never lets a failure reach startup.
    /// </summary>
    private static void StartStorageHousekeeping()
    {
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var root = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SevenEndpoint");
                if (!System.IO.Directory.Exists(root)) return;
                var now = DateTime.UtcNow;

                // WebView2 profiles of processes that are gone. A profile owned by
                // a live process is skipped: deleting it under a running instance
                // (developer mode runs several) would corrupt that instance.
                var mine = "webview2-" + Environment.ProcessId;
                foreach (var dir in System.IO.Directory.EnumerateDirectories(root, "webview2-*"))
                {
                    var name = System.IO.Path.GetFileName(dir);
                    if (name.Equals(mine, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!int.TryParse(name["webview2-".Length..], out var pid)) continue;
                    if (ProcessAlive(pid)) continue;
                    TryDeleteDirectory(dir);
                }

                // Temp files from settings writes that never reached the rename.
                foreach (var file in System.IO.Directory.EnumerateFiles(root, "settings.json.*.tmp"))
                {
                    if (now - System.IO.File.GetLastWriteTimeUtc(file) < TimeSpan.FromDays(1)) continue;
                    TryDeleteFile(file);
                }

                // Crash dumps: keep the most recent ones for diagnosis, drop the rest
                // once they are also past a month old.
                var dumps = System.IO.Path.Combine(root, "dumps");
                if (System.IO.Directory.Exists(dumps))
                {
                    var files = new System.Collections.Generic.List<string>(
                        System.IO.Directory.EnumerateFiles(dumps, "*.dmp"));
                    if (files.Count > CrashDumpsKept)
                    {
                        files.Sort((a, b) => System.IO.File.GetLastWriteTimeUtc(b)
                            .CompareTo(System.IO.File.GetLastWriteTimeUtc(a)));
                        for (var i = CrashDumpsKept; i < files.Count; i++)
                        {
                            if (now - System.IO.File.GetLastWriteTimeUtc(files[i]) < TimeSpan.FromDays(30)) continue;
                            TryDeleteFile(files[i]);
                        }
                    }
                }

                // Plugin resource cache: least recently used files go first once the
                // cache is over budget, down to the target size.
                var cache = PluginRepository.CacheDir;
                if (System.IO.Directory.Exists(cache))
                {
                    var entries = new System.Collections.Generic.List<(string Path, long Size, DateTime Used)>();
                    long total = 0;
                    foreach (var file in System.IO.Directory.EnumerateFiles(cache, "*", System.IO.SearchOption.AllDirectories))
                    {
                        try
                        {
                            var info = new System.IO.FileInfo(file);
                            entries.Add((file, info.Length, info.LastAccessTimeUtc < info.LastWriteTimeUtc
                                ? info.LastWriteTimeUtc : info.LastAccessTimeUtc));
                            total += info.Length;
                        }
                        catch { }
                    }
                    if (total > PluginCacheBudgetBytes)
                    {
                        entries.Sort((a, b) => a.Used.CompareTo(b.Used));
                        foreach (var entry in entries)
                        {
                            if (total <= PluginCacheTargetBytes) break;
                            if (TryDeleteFile(entry.Path)) total -= entry.Size;
                        }
                    }
                }
            }
            catch
            {
                // housekeeping is best effort; nothing here is worth disturbing the user
            }
        });
    }

    private static bool ProcessAlive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    private static bool TryDeleteFile(string path)
    {
        try { System.IO.File.Delete(path); return true; }
        catch { return false; }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { System.IO.Directory.Delete(path, recursive: true); }
        catch { }
    }

    private const string MutexName = "Local\\SevenEndpointConsole.SingleInstance";
    private System.Threading.Mutex? _instanceMutex;

    /// <summary>Restores and focuses the window of the already-running instance.</summary>
    private static void BringExistingToFront()
    {
        var current = System.Diagnostics.Process.GetCurrentProcess().Id;
        foreach (var proc in System.Diagnostics.Process.GetProcessesByName("SevenEndpointConsole"))
        {
            if (proc.Id == current || proc.MainWindowHandle == nint.Zero)
            {
                continue;
            }

            var hwnd = proc.MainWindowHandle;
            // SW_RESTORE, then foreground: a minimised window only restores otherwise
            _ = ShowWindow(hwnd, 9);
            _ = SetForegroundWindow(hwnd);
            break;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);
}
