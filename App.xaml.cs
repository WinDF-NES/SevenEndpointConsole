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

        // Load preferences before anything consults them: the single-instance
        // and diagnostics switches below are developer-mode toggles stored in
        // settings.json, and a crash may land before OnLaunched runs.
        AppSettings.Load();

        // The saved language has to be live before the first window exists: the
        // disabled screen can be raised straight from OnLaunched, and its text
        // is read once per second from whatever Localization currently holds.
        Localization.SetLanguage(AppSettings.LanguageId);

        // "Start with Windows" is on until the user decides otherwise — the Run
        // key is created here, so a fresh install is already in the startup list.
        AppSettings.ApplyAutoRunDefault();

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
        DevLog($"crash ({kind}): {ex?.GetType().Name}: {ex?.Message}");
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
            var psi = new System.Diagnostics.ProcessStartInfo(crashExe,
                $"\"{mainExe}\" \"{CrashLogPath}\"")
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

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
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

        MainWindow = new MainWindow();
        // WinUI 3 has no OnExit override; the window closing is app shutdown.
        MainWindow.Closed += (s, e) =>
        {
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

        // Test hook: SEVENENDPOINT_DEVICE_PROBE=<device interface path> pushes
        // one real interface through the same parse → classify → show chain the
        // WM_DEVICECHANGE handler uses. The message payload cannot be forged from
        // another process, so this is how the chain gets checked against real
        // hardware data without unplugging anything. _SHOW=1 raises the card.
        var probePath = System.Environment.GetEnvironmentVariable("SEVENENDPOINT_DEVICE_PROBE");
        if (!string.IsNullOrEmpty(probePath))
        {
            var show = System.Environment.GetEnvironmentVariable("SEVENENDPOINT_DEVICE_PROBE_SHOW") == "1";
            var state = System.Environment.GetEnvironmentVariable("SEVENENDPOINT_DEVICE_PROBE_STATE");
            var folder = System.Environment.GetEnvironmentVariable("SEVENENDPOINT_DEVICE_PROBE_FOLDER");
            var kind = System.Environment.GetEnvironmentVariable("SEVENENDPOINT_DEVICE_PROBE_KIND");
            DevLog("device: probe requested through the environment");
            Services.DeviceWatcher.Probe(probePath!, show, state, folder, kind);
        }

        // Test hook: SEVENENDPOINT_WEBGUARD_PROBE=1 starts the 127.0.0.1:80
        // warning responder without writing hosts, so the block page can be
        // fetched with curl while the app runs unelevated.
        if (System.Environment.GetEnvironmentVariable("SEVENENDPOINT_WEBGUARD_PROBE") == "1")
        {
            DevLog("webguard: probe responder requested through the environment");
            Services.WebGuard.StartForProbe();
        }

        // Test hook: SEVENENDPOINT_VOLUME_PROBE=1 runs the drive-letter diff the
        // storage cards are built on. A subst drive mapped *after* launch is a
        // real new letter with a real DriveType, so the mount diff, the chosen
        // kind and the 打开目录 target can all be checked without a stick in the
        // port. Three seconds gives the test script time to map it.
        if (System.Environment.GetEnvironmentVariable("SEVENENDPOINT_VOLUME_PROBE") == "1")
        {
            DevLog("volume: probe requested through the environment");
            var hide = System.Environment.GetEnvironmentVariable("SEVENENDPOINT_VOLUME_PROBE_HIDE");
            if (!string.IsNullOrEmpty(hide)) Services.VolumeWatch.Forget(hide!);
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(3000);
                Services.VolumeWatch.NoteArrival("Volume probe");
            });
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
            while (true)
            {
                try
                {
                    _wakeEvent?.WaitOne();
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
                window.DispatcherQueue.TryEnqueue(window.RevealWithPolicy);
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
