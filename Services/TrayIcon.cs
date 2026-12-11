using System;
using System.Runtime.InteropServices;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Native system-tray icon for the console.
///
/// WinUI 3 ships no NotifyIcon and the notification area is plain Win32, so this
/// is Shell_NotifyIcon plus a hidden message-only window: P/Invoke only, no NuGet
/// dependency, no package identity needed. The console stays alive with the
/// window hidden — the 1.5 s poll keeps running so the tray tip always carries
/// live state.
///
/// Messages land on the UI thread (WinUI's dispatcher runs a normal Win32 message
/// loop), so every callback marshals straight back into managed code.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    // ---- tray callback events (lParam of the callback message) ----
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint NIN_SELECT = 0x0400;
    private const uint NIN_KEYSELECT = 0x0401;

    // Shell_NotifyIcon commands
    private const int NIM_ADD = 0x00000000;
    private const int NIM_MODIFY = 0x00000001;
    private const int NIM_DELETE = 0x00000002;
    private const int NIM_SETVERSION = 0x00000004;

    // NOTIFYICONDATA flags
    private const int NIF_MESSAGE = 0x00000001;
    private const int NIF_ICON = 0x00000002;
    private const int NIF_TIP = 0x00000004;
    private const int NIF_INFO = 0x00000010;
    private const int NIF_SHOWTIP = 0x00000080;

    // balloon look
    private const int NIIF_NONE = 0x00000000;
    private const int NIIF_INFO = 0x00000001;
    private const int NIIF_WARNING = 0x00000002;
    private const int NIIF_NOSOUND = 0x00000010;

    private const uint CallbackMessage = 0x0400 + 512;   // WM_USER + 512
    private static readonly IntPtr HwndMessage = new(-3); // message-only window

    private IntPtr _hwnd;
    private IntPtr _icon;
    private IntPtr _smallIcon;
    private bool _added;
    private bool _online;
    /// <summary>Tick count of the last handled click, for the burst debounce.</summary>
    private long _lastAction;
    private string _status = "";
    private readonly string _className = "SevenEndpointTray" + Guid.NewGuid().ToString("N")[..8];

    // The delegate must outlive every callback: the GC has no way to know that
    // user32 is holding a bare function pointer to it.
    private readonly WndProc _wndProc;

    /// <summary>Left click / double click on the icon.</summary>
    public Action? OpenRequested;

    /// <summary>
    /// Right click (or the context-menu key): show the menu. Carries the rect the
    /// shell reports for the icon — empty when it is folded into the overflow
    /// flyout — plus the cursor position as the fallback anchor.
    /// </summary>
    public Action<RECT, int, int>? MenuRequested;

    /// <summary>Tray menu: really quit (not just hide).</summary>
    public Action? ExitRequested;

    public TrayIcon()
    {
        _wndProc = WndProcImpl;
    }

    /// <summary>Creates the hidden window and adds the icon to the tray.</summary>
    public bool Create()
    {
        try
        {
            var hInstance = GetModuleHandle(null);

            var wcex = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = hInstance,
                lpszClassName = _className,
            };
            RegisterClassEx(ref wcex);

            // A hidden *top-level* window, not a message-only one: the Windows 11
            // shell delivers balloon callbacks to either, but never forwards
            // clicks to a HWND_MESSAGE window, so the icon would be dead to the
            // mouse. Windows Forms' NotifyIcon uses the same shape.
            _hwnd = CreateWindowEx(0, _className, "", 0, 0, 0, 0, 0,
                                   IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                return false;
            }

            LoadIcons();
            var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
            _added = Shell_NotifyIcon(NIM_ADD, ref data);

            // Version 4 is what Windows 11 actually speaks: the event arrives in
            // the LOWORD of wParam and the click point in lParam. Under the legacy
            // default, a single left click sends nothing at all.
            var ver = new NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1,
                uTimeout = 4,
            };
            var versioned = Shell_NotifyIcon(NIM_SETVERSION, ref ver);

            // Ask the shell where the icon actually landed: a non-empty rect
            // proves it sits in the visible notification area rather than the
            // overflow flyout, and gives the tests a click target.
            var rect = GetIconRect();
            App.DevLog($"tray: cbSize={data.cbSize} hwnd={_hwnd} icon={_icon}/{_smallIcon} "
                       + $"added={_added} v4={versioned} rect={rect.Left},{rect.Top} "
                       + $"{rect.Right - rect.Left}x{rect.Bottom - rect.Top}");
            return _added;
        }
        catch
        {
            // the tray is a shell nicety — never let it take the console down
            return false;
        }
    }

    /// <summary>Protection state drives both the tip text and the menu's
    /// start/stop items; call on every poll.</summary>
    public void SetProtectionState(bool online, string statusDetail)
    {
        _online = online;
        _status = statusDetail ?? "";
        UpdateIcon();
    }

    /// <summary>One-shot balloon. Used for new threat notifications and for the
    /// "started in the background" hint.</summary>
    public void ShowBalloon(string title, string text, bool warning = false)
    {
        if (!_added)
        {
            return;
        }

        try
        {
            var data = Data(NIF_INFO | NIF_SHOWTIP);
            data.szInfoTitle = Trim(title, 63);
            data.szInfo = Trim(text, 255);
            data.dwInfoFlags = warning ? NIIF_WARNING : NIIF_INFO;
            data.uTimeout = 6000;
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }
        catch
        {
            // best-effort
        }
    }

    private void UpdateIcon()
    {
        if (!_added)
        {
            return;
        }

        try
        {
            var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }
        catch
        {
            // best-effort
        }
    }

    /// <summary>True once the icon is registered with the shell.</summary>
    public bool IsCreated => _added;

    /// <summary>
    /// Screen rectangle of the icon, straight from the shell. Empty means the
    /// icon is folded into the overflow flyout (or not registered at all).
    /// </summary>
    public RECT GetIconRect()
    {
        try
        {
            var id = new NOTIFYICONIDENTIFIER
            {
                cbSize = Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
                hWnd = _hwnd,
                uID = 1,
            };
            return Shell_NotifyIconGetRect(ref id, out var rect) == 0 ? rect : default;
        }
        catch
        {
            return default;
        }
    }

    private NOTIFYICONDATA Data(int flags)
    {
        var tip = Localization.T(_online ? "Tray_TipOnline" : "Tray_TipOffline");
        if (!string.IsNullOrEmpty(_status))
        {
            tip = Trim(tip + " · " + _status, 127);
        }

        return new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = flags,
            uCallbackMessage = (int)CallbackMessage,
            hIcon = _smallIcon != IntPtr.Zero ? _smallIcon : _icon,
            szTip = Trim(tip, 127),
        };
    }

    /// <summary>
    /// Icon comes out of the running executable itself: a single-file publish has
    /// no Assets folder on disk, so the .ico next to the app cannot be assumed.
    /// The tray carries its own dedicated artwork embedded as "Tray.TrayIcon.ico"
    /// (green shield terminal, distinct from the window icon); it wins when
    /// present. Falls back to the generic application icon, and then to the
    /// shield if the exe somehow carries none.
    /// </summary>
    private void LoadIcons()
    {
        // Preferred: the dedicated tray artwork bundled with the assembly.
        try
        {
            var asm = typeof(TrayIcon).Assembly;
            using var s = asm.GetManifestResourceStream("Tray.TrayIcon.ico");
            if (s is { Length: > 0 })
            {
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                var bytes = ms.ToArray();

                // GDI+ cannot always consume multi-frame ICOs straight from a
                // stream, but LoadImage(LR_LOADFROMFILE) reads them natively.
                // Write once to a scratch file, take both sizes, then clean up.
                var tmp = Path.Combine(Path.GetTempPath(),
                    "sevenendpoint-tray-" + Guid.NewGuid().ToString("N") + ".ico");
                try
                {
                    File.WriteAllBytes(tmp, bytes);
                    _icon = LoadImage(IntPtr.Zero, tmp, IMAGE_ICON, 32, 32, LR_LOADFROMFILE);
                    _smallIcon = LoadImage(IntPtr.Zero, tmp, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
                }
                finally
                {
                    try { File.Delete(tmp); } catch { /* scratch file only */ }
                }
            }
        }
        catch
        {
            // fall through to the exe icon
        }

        try
        {
            if (_icon == IntPtr.Zero || _smallIcon == IntPtr.Zero)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    var large = new IntPtr[1];
                    var small = new IntPtr[1];
                    if (ExtractIconEx(exe!, 0, large, small, 1) > 0)
                    {
                        // ExtractIconEx always returns BOTH handles. Whichever
                        // one we do not adopt (the embedded artwork already
                        // supplied that size) is ours to destroy, or it leaks.
                        if (_icon == IntPtr.Zero) _icon = large[0];
                        else if (large[0] != IntPtr.Zero) DestroyIcon(large[0]);
                        if (_smallIcon == IntPtr.Zero) _smallIcon = small[0];
                        else if (small[0] != IntPtr.Zero) DestroyIcon(small[0]);
                    }
                }
            }
        }
        catch
        {
            // fall through to the stock icon
        }

        if (_icon == IntPtr.Zero && _smallIcon == IntPtr.Zero)
        {
            _icon = LoadIcon(IntPtr.Zero, new IntPtr(32512)); // IDI_APPLICATION
        }
    }

    private IntPtr WndProcImpl(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == CallbackMessage)
        {
            // The packing of this callback is not stable across shell versions:
            // version 4 puts the event in LOWORD(wParam) and the icon anchor in
            // lParam, the legacy contract puts the event in lParam, and Windows 11
            // was observed sending MAKELONG(event, id) in lParam with the cursor
            // in wParam. Rather than pick one, scan every 16-bit lane.
            var w = wParam.ToInt64();
            var l = lParam.ToInt64();
            var lanes = new[]
            {
                (uint)(w & 0xFFFF), (uint)((w >> 16) & 0xFFFF),
                (uint)(l & 0xFFFF), (uint)((l >> 16) & 0xFFFF),
                (uint)l,
            };

            var open = false;
            var menu = false;
            foreach (var lane in lanes)
            {
                if (lane is NIN_SELECT or NIN_KEYSELECT or WM_LBUTTONUP or WM_LBUTTONDBLCLK)
                {
                    open = true;
                }
                else if (lane is WM_CONTEXTMENU or WM_RBUTTONUP)
                {
                    menu = true;
                }
            }

            App.DevLog($"tray click: wParam=0x{w:X} lParam=0x{l:X} open={open} menu={menu}");

            // One physical click can deliver down/up/select in a burst; debounce
            // so the window is not restored twice and the menu not opened twice.
            var now = Environment.TickCount64;
            if (now - _lastAction < 350)
            {
                return IntPtr.Zero;
            }

            if (open)
            {
                _lastAction = now;
                OpenRequested?.Invoke();
            }
            else if (menu)
            {
                _lastAction = now;
                ShowMenu();
            }
            return IntPtr.Zero;
        }

        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    /// <summary>
    /// Hands the icon rect and the cursor position to the shell, which draws the
    /// menu itself in WinUI. The classic Win32 popup used to live here, but it
    /// could not follow the app theme and its placement kept landing away from
    /// the icon on scaled displays.
    /// </summary>
    private void ShowMenu()
    {
        try
        {
            var rect = GetIconRect();
            GetCursorPos(out var pt);
            App.DevLog($"tray menu opened at {pt.X},{pt.Y} icon={rect.Left},{rect.Top}," +
                       $"{rect.Right},{rect.Bottom} online={_online}");
            MenuRequested?.Invoke(rect, pt.X, pt.Y);
        }
        catch (Exception ex)
        {
            // a menu failure must never leave the tray dead
            App.DevLog("tray menu failed: " + ex.Message);
        }
    }

    public void Dispose()
    {
        if (_added)
        {
            try
            {
                var data = new NOTIFYICONDATA
                {
                    cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
                    hWnd = _hwnd,
                    uID = 1,
                };
                Shell_NotifyIcon(NIM_DELETE, ref data);
            }
            catch
            {
                // nothing left to do
            }
            _added = false;
        }

        if (_icon != IntPtr.Zero) { DestroyIcon(_icon); _icon = IntPtr.Zero; }
        if (_smallIcon != IntPtr.Zero) { DestroyIcon(_smallIcon); _smallIcon = IntPtr.Zero; }
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        try { UnregisterClass(_className, GetModuleHandle(null)); } catch { }
    }

    private static string Trim(string value, int max)
        => string.IsNullOrEmpty(value) ? "" : value.Length <= max ? value : value[..max];

    // ============================ native ============================

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uTimeout;   // union: uVersion for NIM_SETVERSION
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public Guid guidItem;
    }

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier,
                                                      out RECT iconLocation);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClass(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName,
        string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int dwMessage, ref NOTIFYICONDATA lpdata);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string szFileName, int nIconIndex,
        IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr hInstance, string lpszName,
        uint uType, int cxDesired, int cyDesired, uint fuLoad);
}
