using Microsoft.UI.Xaml;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace SevenEndpoint.Crash;

public partial class App : Application
{
    private MainWindow? _window;

    /// <summary>
    /// Only one diagnostics window at a time. The main app's crash handler
    /// launches this exe immediately after an exception, while the watchdog
    /// (started at app launch with --watch) also fires once the process dies —
    /// whichever window opens first holds the mutex, and the second candidate
    /// simply exits instead of stacking two identical windows on screen.
    /// </summary>
    private static Mutex? _uiMutex;

    /// <summary>Event the main app signals when it is closing normally.
    /// Named per watched pid so stale events from earlier runs can never
    /// silence a fresh watchdog.</summary>
    public static string WatchEventName(int pid) => $"Local\\SevenEndpoint.Watch.{pid}";

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Watchdog mode: argv = [0] this exe, [1] "--watch", [2] pid.
        // The main app spawns us at launch; we sit here with no window and
        // wait for the main process to exit. A clean shutdown (exit code 0,
        // or the main app set our event on close) ends us silently; anything
        // else — a killed process, a native crash, an unhandled exception on
        // a background thread — opens the diagnostics window, catching the
        // deaths the in-process crash handler cannot report.
        var argv = Environment.GetCommandLineArgs();
        // --lang <id> rides behind either launch shape (direct or --watch):
        // the diagnostics window never reads settings.json, so the main app
        // hands over the user's saved language on the command line instead.
        for (var i = 1; i < argv.Length - 1; i++)
        {
            if (string.Equals(argv[i], "--lang", StringComparison.OrdinalIgnoreCase))
            {
                CrashLoc.SetLanguage(argv[i + 1]);
                break;
            }
        }
        if (argv.Length > 2 &&
            string.Equals(argv[1], "--watch", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(argv[2], out var pid))
        {
            RunWatchMode(pid);
            return;
        }

        if (!TryAcquireUiMutex())
        {
            Exit();
            return;
        }

        _window = new MainWindow();
        _window.Activate();
    }

    /// <summary>Blocks until the watched process exits, then either exits
    /// quietly or opens the diagnostics window. Blocking OnLaunched is fine:
    /// the watchdog has no window, nothing renders, and the XAML message loop
    /// only starts once this returns.</summary>
    private void RunWatchMode(int pid)
    {
        Log($"watch: started for pid={pid}");
        Process? proc;
        try
        {
            proc = Process.GetProcessById(pid);
        }
        catch (Exception ex)
        {
            Log($"watch: pid {pid} gone before wait: {ex.Message}");
            Exit();
            return;
        }

        try
        {
            proc.WaitForExit();
        }
        catch (Exception ex)
        {
            Log("watch: wait failed: " + ex.Message);
            proc.Dispose();
            Exit();
            return;
        }
        proc.Dispose();

        // A normal shutdown sets our event before the process leaves; a
        // killed or crashed one does not. The exit code is the second signal:
        // the main app exits 0 on a clean close and 1 from its crash handler.
        // Process.GetProcessById hands out an *attached* instance whose
        // ExitCode property throws "not started by this object", so the code
        // comes from GetExitCodeProcess on a fresh query-limited handle.
        var clean = false;
        if (TryGetExitCode(pid, out var code))
        {
            clean = code == 0;
            Log($"watch: pid {pid} exit code {code} -> clean={clean}");
        }
        else
        {
            Log("watch: exit code unavailable (handle denied)");
        }

        if (!clean)
        {
            try
            {
                using var evt = EventWaitHandle.OpenExisting(WatchEventName(pid));
                if (evt.WaitOne(0)) clean = true;
                Log($"watch: clean event check -> clean={clean}");
            }
            catch (Exception ex)
            {
                Log($"watch: no clean event ({ex.GetType().Name})");
            }
        }

        if (clean)
        {
            Log("watch: clean exit — shutting down silently");
            Exit();
            return;
        }

        if (!TryAcquireUiMutex())
        {
            Log("watch: another diagnostics window holds the UI mutex — exiting");
            Exit();
            return;
        }

        Log("watch: abnormal death — showing the diagnostics window");

        // The fallback ctor args are correct here: the diagnostics exe sits in
        // the same folder as the main app, and the crash log lives at the
        // documented %LOCALAPPDATA% path.
        _window = new MainWindow();
        _window.Activate();
    }

    /// <summary>The exit code of a process we did not start. Attached
    /// <see cref="Process"/> instances refuse to report theirs, so this opens
    /// a query-limited handle — available to any process, including an
    /// unelevated one, for processes of the same user.</summary>
    private static bool TryGetExitCode(int pid, out uint code)
    {
        code = 0;
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == nint.Zero) return false;
        try
        {
            return GetExitCodeProcess(h, out code);
        }
        finally
        {
            _ = CloseHandle(h);
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inherit, int pid);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(nint h, out uint code);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint h);

    /// <summary>One-file judgement log so a wrong clean/abnormal verdict is
    /// diagnosable from disk instead of guesswork.</summary>
    private static void Log(string message)
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SevenEndpoint", "watchdog-log.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}\n");
        }
        catch
        {
            // logging must never throw
        }
    }

    private static bool TryAcquireUiMutex()
    {
        try
        {
            _uiMutex = new Mutex(true, "Local\\SevenEndpoint.CrashDiagUI", out var createdNew);
            return createdNew;
        }
        catch
        {
            return true; // mutex machinery failed — showing the window beats failing silently
        }
    }
}
