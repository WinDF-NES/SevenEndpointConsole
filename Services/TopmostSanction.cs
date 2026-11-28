using System;
using System.Runtime.InteropServices;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Takes the "always on top" bit away from every other visible top-level window
/// while the disabled screen is up.
/// <para>
/// Setting <c>IsAlwaysOnTop</c> on our own window is not enough: a player, a
/// video call or a chat client that was already pinned keeps floating above the
/// screen, which is exactly where someone trying to work around it would sit.
/// This walks the top-level window list and demotes them to the normal band.
/// </para>
/// <para>
/// One-way on purpose. Windows does not remember which windows the user pinned
/// themselves, so restoring afterwards would mean pinning windows they had not
/// pinned. Demoting is the safe direction — the worst case is a window that sits
/// in the normal z-order until it is pinned again.
/// </para>
/// </summary>
public static class TopmostSanction
{
    private const int GwlExstyle = -20;
    private const long WsExTopmost = 0x00000008;

    private static readonly IntPtr HwndNotTopmost = new(-2);

    private const uint SwpNosize = 0x0001;
    private const uint SwpNomove = 0x0002;
    private const uint SwpNoactivate = 0x0010;

    /// <summary>Demotes every foreign top-most window. Returns how many were
    /// demoted, which is what the debug log records.</summary>
    public static int ClearOthers()
    {
        var count = 0;
        var self = Environment.ProcessId;

        try
        {
            EnumWindows((hwnd, _) =>
            {
                try
                {
                    if (!IsWindowVisible(hwnd)) return true;
                    if (GetWindowThreadProcessId(hwnd, out var pid) == 0) return true;
                    // Our own windows are the screen itself and the tray menu:
                    // both are meant to be on top, and demoting them would put
                    // the desktop back over the lockout.
                    if (pid == self) return true;

                    var style = GetWindowLongPtr(hwnd, GwlExstyle).ToInt64();
                    if ((style & WsExTopmost) == 0) return true;

                    if (SetWindowPos(hwnd, HwndNotTopmost, 0, 0, 0, 0,
                                     SwpNomove | SwpNosize | SwpNoactivate))
                    {
                        count++;
                    }
                }
                catch
                {
                    // a window that dies mid-enumeration must not stop the sweep
                }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            App.DevLog("topmost sweep failed: " + ex.Message);
        }

        if (count > 0)
        {
            App.DevLog($"demoted {count} always-on-top window(s)");
        }
        return count;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter,
                                            int x, int y, int cx, int cy, uint flags);
}
