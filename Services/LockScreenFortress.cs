using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// User-mode perimeter around the full-screen lockout. Everything here is
/// reversed by <see cref="Stop"/> on recovery, so the recovery drive remains the
/// single, reliable way out:
///
/// - hides the task bar and every secondary task bar (no Start, no Show Desktop,
///   no power flyout, no notification centre);
/// - clips the cursor to the primary lock display;
/// - swallows all low-level mouse input except for this process's authentication
///   and recovery windows while they hold the foreground;
/// - marks the lock window as excluded from capture/recordings
///   (WDA_EXCLUDEFROMCAPTURE);
/// - registers ShutdownBlockReasonCreate so Windows refuses a silent sign-out or
///   shutdown while the lock is armed;
/// - keeps the system and display awake so sleeping cannot suspend the guard;
/// - empties the clipboard each tick so data cannot be carried out of the lock.
///
/// No user-mode program can beat SeDebugPrivilege, WinRE, safe mode or a kernel
/// driver; this layer closes every standard desktop escape without one.
/// </summary>
public static class LockScreenFortress
{
    private const int WhMouseLl = 14;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const uint WdaNone = 0x00000000;
    private const int SwHide = 0;
    private const int SwShow = 5;
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    private static readonly HashSet<IntPtr> AllowedWindows = new();
    private static readonly List<IntPtr> HiddenTaskbars = new();
    private static readonly List<IntPtr> ProtectedWindows = new();
    private static readonly MouseProc Callback = new(MouseCallback);

    private static IntPtr _hook;
    private static bool _running;

    public static bool Active => _running;

    public static void Start(IReadOnlyList<IntPtr> lockWindows, RectInt32 primaryBounds)
    {
        if (_running) return;
        _running = true;

        try
        {
            // 1. Anti-capture on every lock window; keep the list for teardown.
            ProtectedWindows.Clear();
            foreach (var hwnd in lockWindows)
            {
                if (hwnd == IntPtr.Zero) continue;
                _ = SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture);
                ProtectedWindows.Add(hwnd);
            }

            // 2. Block silent sign-out / shutdown with a visible reason.
            if (lockWindows.Count > 0)
            {
                _ = ShutdownBlockReasonCreate(lockWindows[0],
                    "SevenEndpoint 设备已锁定，请使用恢复盘解锁");
            }

            // 3. Keep the guard awake through the whole lockout.
            _ = SetThreadExecutionState(EsContinuous | EsSystemRequired | EsDisplayRequired);

            // 4. Hide the task bar on every display.
            HiddenTaskbars.Clear();
            EnumWindows((hwnd, data) =>
            {
                var cls = new System.Text.StringBuilder(64);
                _ = GetClassName(hwnd, cls, cls.Capacity);
                var name = cls.ToString();
                if (name == "Shell_TrayWnd" || name == "Shell_SecondaryTrayWnd")
                {
                    _ = ShowWindow(hwnd, SwHide);
                    HiddenTaskbars.Add(hwnd);
                }
                return true;
            }, IntPtr.Zero);

            // 5. Clip the cursor to the primary lock screen.
            if (primaryBounds.Width > 0 && primaryBounds.Height > 0)
            {
                var rect = new Rect
                {
                    Left = primaryBounds.X,
                    Top = primaryBounds.Y,
                    Right = primaryBounds.X + primaryBounds.Width,
                    Bottom = primaryBounds.Y + primaryBounds.Height,
                };
                _ = ClipCursor(ref rect);
            }

            // 6. Swallow all mouse input while the lock is up.
            _hook = SetWindowsHookEx(WhMouseLl, Callback, GetModuleHandle(null), 0);
            App.DevLog($"lock fortress up: hook={_hook != IntPtr.Zero} "
                       + $"taskbars={HiddenTaskbars.Count} capture-protected={ProtectedWindows.Count}");
            LockStateVault.Audit("fortress engaged");
        }
        catch (Exception ex)
        {
            App.DevLog("lock fortress start failed: " + ex.Message);
        }
    }

    /// <summary>Let this process's own auth/recovery window use the mouse and
    /// clipboard while it holds the foreground. Win/Alt+Tab remain blocked by
    /// <see cref="KeyboardBlock"/> either way.</summary>
    public static void AllowWindow(IntPtr hwnd, bool allow)
    {
        if (hwnd == IntPtr.Zero) return;
        if (allow) AllowedWindows.Add(hwnd);
        else AllowedWindows.Remove(hwnd);
    }

    private static bool InputAllowedNow()
    {
        if (AllowedWindows.Count == 0) return false;
        try
        {
            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero || !AllowedWindows.Contains(foreground)) return false;
            _ = GetWindowThreadProcessId(foreground, out var pid);
            return pid == Environment.ProcessId;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Called once per second by the lock host: wipe the clipboard
    /// unless an authorised input window is in the foreground.</summary>
    public static void Tick()
    {
        if (!_running || InputAllowedNow()) return;
        try
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                _ = EmptyClipboard();
                _ = CloseClipboard();
            }
        }
        catch
        {
            // Another app holding the clipboard for a moment is harmless.
        }
    }

    private static IntPtr MouseCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && !InputAllowedNow()) return new IntPtr(1);
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    public static void Stop()
    {
        if (!_running) return;
        _running = false;

        if (_hook != IntPtr.Zero)
        {
            _ = UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        AllowedWindows.Clear();

        try { _ = ClipCursor(IntPtr.Zero); } catch { }
        foreach (var hwnd in HiddenTaskbars)
        {
            try { _ = ShowWindow(hwnd, SwShow); } catch { }
        }
        HiddenTaskbars.Clear();
        foreach (var hwnd in ProtectedWindows)
        {
            try { _ = SetWindowDisplayAffinity(hwnd, WdaNone); } catch { }
        }
        if (ProtectedWindows.Count > 0)
        {
            try { _ = ShutdownBlockReasonDestroy(ProtectedWindows[0]); } catch { }
        }
        ProtectedWindows.Clear();
        _ = SetThreadExecutionState(EsContinuous);
        App.DevLog("lock fortress down");
    }

    // ===================== Win32 =====================

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, MouseProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int cmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ClipCursor(ref Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ClipCursor(IntPtr rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr hwnd, string reason);

    [DllImport("user32.dll")]
    private static extern bool ShutdownBlockReasonDestroy(IntPtr hwnd);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    [DllImport("user32.dll")]
    private static extern bool OpenClipboard(IntPtr hwndOwner);

    [DllImport("user32.dll")]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();
}
