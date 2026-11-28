using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Swallows the shortcut combinations that would let someone walk away from or
/// around the lockout screen: Win (and every Win+… combo), Alt+Tab, Alt+Esc,
/// Alt+F4 and Ctrl+Esc / Ctrl+Shift+Esc.
/// <para>
/// A low-level keyboard hook is the strongest tool a user-mode app has, and it
/// is honest to say what it cannot do: Ctrl+Alt+Del is a secure attention
/// sequence handled by winlogon before any hook sees it, so the Task Manager
/// via that path stays reachable. Everything short of that is blocked.
/// </para>
/// <para>
/// The hook is installed while the lockout screen is up and removed the moment
/// it lifts — this must never outlive the lockout.
/// </para>
/// </summary>
public static class KeyboardBlock
{
    private const int WhKeyboardLl = 13;
    private const int WmKeydown = 0x0100;
    private const int WmSyskeydown = 0x0104;
    private const int LlkhfAltdown = 0x20;

    private const int VkTab = 0x09;
    private const int VkEscape = 0x1B;
    private const int VkF4 = 0x70;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;
    private const int VkControl = 0x11;

    private static IntPtr _hook = IntPtr.Zero;

    // Rooted so the delegate cannot be collected while the hook is installed:
    // a collected hook callback is an instant crash, not a missed key.
    private static readonly HookProc Callback = new HookProc(HookCallback);

    public static bool Active => _hook != IntPtr.Zero;

    public static void Start()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = SetWindowsHookEx(WhKeyboardLl, Callback, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            App.DevLog("keyboard hook failed to install: " + Marshal.GetLastWin32Error());
        }
    }

    public static void Stop()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        Hard = false;
        _suspended = 0;
        TypingWindows.Clear();
    }

    private static IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            try
            {
                var info = Marshal.PtrToStructure<KbdDllHookStruct>(lParam);
                if (ShouldSwallow(info, wParam)) return new IntPtr(1);
            }
            catch
            {
                // a malformed record must not take down the hook thread
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>
    /// Hard mode: swallow every key, not just the escape hatches. The disabled
    /// screen is meant to make the machine unusable, and "everything except
    /// Alt+Tab" still leaves a keyboard that does things.
    /// <para>
    /// Two exceptions, both registered through <see cref="AllowWindow"/>: the
    /// authentication window, because a password that cannot be typed is not a
    /// password, and the lock screen itself while its recovery overlay is open,
    /// because a recovery flow that only answers to a mouse is not a flow. Both
    /// are windows of this process holding the foreground, and neither can type
    /// into the session behind them — the Win key and the Alt+Tab family stay
    /// swallowed either way.
    /// </para>
    /// </summary>
    public static bool Hard { get; set; }

    /// <summary>
    /// Suspensions of the hard block, not a flag: the system credential prompt
    /// for Windows Hello belongs to another process, so it can never be added to
    /// <see cref="TypingWindows"/>. The only option is to stand down while it is
    /// up — and to count, so two overlapping prompts do not unblock the machine
    /// after the first one closes.
    /// </summary>
    private static int _suspended;

    public static void Suspend() => _suspended++;

    public static void Resume()
    {
        if (_suspended > 0) _suspended--;
    }

    private static readonly HashSet<IntPtr> TypingWindows = new();

    /// <summary>Lets keys through while <paramref name="hwnd"/> holds the
    /// foreground. Called by the authentication window on open/close.</summary>
    public static void AllowWindow(IntPtr hwnd, bool allow)
    {
        if (allow) TypingWindows.Add(hwnd);
        else TypingWindows.Remove(hwnd);
        App.DevLog($"keyboard: typing {(allow ? "allowed for" : "blocked for")} window {hwnd}");
    }

    private static bool TypingAllowedNow()
    {
        if (TypingWindows.Count == 0) return false;

        try
        {
            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            if (!TypingWindows.Contains(foreground)) return false;

            // Only while the window really belongs to this process: a stale
            // handle reused by another app must not turn into an unlocked
            // keyboard.
            _ = GetWindowThreadProcessId(foreground, out var pid);
            return pid == Environment.ProcessId;
        }
        catch
        {
            return false;
        }
    }

    private static bool ShouldSwallow(KbdDllHookStruct info, IntPtr wParam)
    {
        var vk = info.vkCode;

        // The Win key never reaches the OS, hard block or not, window allowed to
        // type or not: "you may use the keyboard here" must not hand back the
        // shell the lockout just took away.
        if (vk == VkLWin || vk == VkRWin) return true;

        // Hard mode: everything, for every window that is not allowed to type.
        if (Hard && _suspended == 0 && !TypingAllowedNow()) return true;

        bool down = wParam == (IntPtr)WmKeydown || wParam == (IntPtr)WmSyskeydown;
        bool alt = (info.flags & LlkhfAltdown) != 0;

        if (!down) return false;

        if (alt && (vk == VkTab || vk == VkEscape || vk == VkF4)) return true;

        // Ctrl+Esc opens the Start menu; Ctrl+Shift+Esc opens the Task Manager.
        if (vk == VkEscape && IsKeyDown(VkControl)) return true;

        return false;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);


    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    private static bool IsKeyDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdDllHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr extraInfo;
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}
