using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// The tray context menu. It is a real WinUI menu — a card filled with button
/// rows — inside a borderless window, because a flyout is clipped
/// to its own window and the tray icon lives outside every window. Using the
/// shipped controls means the row height, the icon slot, the hover and pressed
/// states, the separator and the corner radius are WinUI's own, and the colours
/// follow the in-app light/dark setting.
/// </summary>
public sealed partial class TrayMenuWindow : Window
{
    /// <summary>Menu width in DIP; the height follows the measured content.</summary>
    private const double MenuWidth = 200;
    /// <summary>A MenuFlyoutItem's own row height; only used for the first pass.</summary>
    private const double FallbackRowHeight = 40;
    private const double FallbackSeparatorHeight = 9;
    private const double FallbackPadding = 8;
    private const double EdgeGap = 6;
    /// <summary>How far the cursor may sit from a rect before the rect is
    /// considered stale as a menu anchor.</summary>
    private const int AnchorPad = 24;

    /// <summary>The shell's own flyout curve: fast in, long ease out.</summary>
    private static readonly System.Numerics.Vector2 MenuEaseIn = new(0.2f, 0.7f);
    private static readonly System.Numerics.Vector2 MenuEaseOut = new(0.3f, 1f);

    /// <summary>Bumped on every open; a close fade that is still running when
    /// the menu is re-opened must not hide it again mid-entrance.</summary>
    private int _generation;

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _focusTimer;
    private IntPtr _hwnd;
    private bool _menuOpen;

    // geometry kept so the height can be corrected after the real layout
    private double _scale = 1.0;
    private int _widthPx;
    private int _cursorX;
    private int _cursorY;
    private bool _useIcon;
    private double _menuHeightDip;
    /// <summary>Floor on a measured card height, from the row arithmetic.</summary>
    private double _minPlausibleHeight;
    /// <summary>
    /// Whether the icon rect the shell reported may still be trusted as the
    /// anchor. It is captured when the icon is added and goes stale after the
    /// taskbar re-lays itself out — measured on this machine: the rect said
    /// x2060 while the icon was sitting at x1789, 271px apart. The cursor is
    /// where the user actually right-clicked, so it decides.
    /// </summary>
    private bool _anchorOnIcon;

    /// <summary>True once the window has really held the foreground.</summary>
    private bool _hadFocus;
    /// <summary>When the menu was opened; the grace period is measured from it.</summary>
    private DateTime _openedAt;
    /// <summary>Last screen rect, used to tell whether the pointer left the card.</summary>
    private Windows.Graphics.RectInt32 _menuRect;
    /// <summary>Icon rect, so moving back onto the icon does not dismiss the menu.</summary>
    private RECT _iconRect;
    /// <summary>Consecutive ticks with the pointer outside; two avoids a flicker.</summary>
    private int _outsideTicks;

    /// <summary>Raised with the tag of the row the user picked.</summary>
    public Action<string>? ItemClicked;

    public TrayMenuWindow()
    {
        InitializeComponent();

        Root.KeyDown += (s, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                HideMenu();
            }
        };

        // Up/down move between the rows, the way a menu opened from the keyboard
        // behaves. The rows are on their own here, so nothing does it for them.
        Root.KeyDown += (s, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Up && e.Key != Windows.System.VirtualKey.Down)
            {
                return;
            }

            var items = Items.Children.OfType<Button>().ToList();
            if (items.Count == 0)
            {
                return;
            }

            var index = items.FindIndex(i => i.FocusState != FocusState.Unfocused);
            index = e.Key == Windows.System.VirtualKey.Down
                ? (index + 1) % items.Count
                : (index - 1 + items.Count) % items.Count;
            items[index].Focus(FocusState.Keyboard);
            e.Handled = true;
        };


        // No chrome at all: this window is a floating card, not a window.
        ExtendsContentIntoTitleBar = true;
        SystemBackdrop = null;
        var presenter = AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter;
        if (presenter is not null)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        // Windows 11 keeps a ~1–3px frame around every window even with the border
        // switched off in the presenter: a fixed mid-grey (measured at ~200 luma)
        // that outlines the dark card in white. The window is not resizable, so
        // the sizing-frame styles can go. Dropping them also makes the window size
        // mean the client size, which is what the content measurement assumes —
        // with the frame on, the card was being clipped by it.
        var style = GetWindowLongPtr(_hwnd, GWL_STYLE);
        SetWindowLongPtr(_hwnd, GWL_STYLE, style & ~(WS_BORDER | WS_DLGFRAME | WS_THICKFRAME));
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                     SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

        // Round corners are a separate window attribute; ask for them explicitly.
        var corner = DWMWCP_ROUND;
        DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        // Losing the foreground is the only reliable "clicked away" signal a
        // WinUI window gives us: there is no deactivate event to hook.
        _focusTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _focusTimer.Interval = TimeSpan.FromMilliseconds(120);
        _focusTimer.Tick += (s, e) => WatchDismiss();
    }

    /// <summary>
    /// Decides when the menu goes away. The foreground is the first choice, but
    /// the shell — not us — owns it while the icon is being clicked, and Windows
    /// refuses to hand it to a window that was not the last input target; the
    /// menu used to close itself 200 ms after opening because of that. So: once
    /// the menu really has held the foreground, losing it dismisses; otherwise
    /// the pointer is the signal, which keeps the menu up while the cursor is on
    /// the card or on the icon.
    /// </summary>
    private void WatchDismiss()
    {
        var foreground = GetForegroundWindow();
        if (foreground == _hwnd)
        {
            _hadFocus = true;
            _outsideTicks = 0;
            return;
        }

        if (_hadFocus)
        {
            HideMenu();
            return;
        }

        // Give the window a moment to actually get the foreground before falling
        // back to the pointer.
        if ((DateTime.UtcNow - _openedAt) < TimeSpan.FromMilliseconds(400))
        {
            return;
        }

        if (!GetCursorPos(out var pt))
        {
            return;
        }

        if (Near(pt.X, pt.Y))
        {
            _outsideTicks = 0;
            return;
        }

        if (++_outsideTicks >= 2)
        {
            HideMenu();
        }
    }

    /// <summary>Is the point on (or just outside) the card or the tray icon?</summary>
    private bool Near(int x, int y)
    {
        const int pad = 16;
        if (x >= _menuRect.X - pad && x <= _menuRect.X + _menuRect.Width + pad &&
            y >= _menuRect.Y - pad && y <= _menuRect.Y + _menuRect.Height + pad)
        {
            return true;
        }

        return _iconRect.Right > _iconRect.Left &&
               x >= _iconRect.Left - pad && x <= _iconRect.Right + pad &&
               y >= _iconRect.Top - pad && y <= _iconRect.Bottom + pad;
    }

    /// <summary>
    /// Asks for the foreground the way a tray menu has to: a bare Activate()
    /// loses to the shell. Borrowing the foreground thread's input queue is the
    /// classic way through the foreground lock.
    /// </summary>
    private void ForceForeground()
    {
        if (GetForegroundWindow() == _hwnd)
        {
            return;
        }

        var foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var mine = GetCurrentThreadId();
        var attached = false;
        if (foregroundThread != 0 && foregroundThread != mine)
        {
            attached = AttachThreadInput(mine, foregroundThread, true);
        }

        SetForegroundWindow(_hwnd);

        if (attached)
        {
            AttachThreadInput(mine, foregroundThread, false);
        }
    }

    /// <summary>Builds the rows. Called once per menu open so the labels always
    /// match the current language.</summary>
    private void BuildRows(IReadOnlyList<(string Tag, string Label)> rows)
    {
        Items.Children.Clear();
        foreach (var row in rows)
        {
            var item = new Button
            {
                Style = (Style)Root.Resources["TrayRowStyle"],
                Tag = row.Tag,
                Content = RowContent(row.Tag, row.Label),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };

            // The row's name lives in a TextBlock inside the content, which the
            // automation tree does not always read back — state it outright so
            // UIA and screen readers get the label.
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, row.Label);

            item.Click += (s, e) =>
            {
                HideMenu();
                ItemClicked?.Invoke(row.Tag);
            };

            Items.Children.Add(item);

            // A separator between "where the console takes you" and "what happens
            // to the console", the way the shell's own menus are laid out.
            if (row.Tag == "about")
            {
                Items.Children.Add(new MenuFlyoutSeparator());
            }
        }
    }

    /// <summary>One row's icon and label, handed to the row template.</summary>
    private sealed record RowData(string Glyph, string Label);

    /// <summary>Instantiates the row template for one menu entry.</summary>
    private UIElement RowContent(string tag, string label)
    {
        var content = (FrameworkElement)((DataTemplate)Root.Resources["TrayRowTemplate"]).LoadContent();
        content.DataContext = new RowData(GlyphOf(tag), label);
        return content;
    }

    /// <summary>Segoe Fluent / MDL2 glyphs: home, message, settings, info,
    /// refresh, close.</summary>
    private static string GlyphOf(string tag) => tag switch
    {
        "main" => "\uE80F",
        "notis" => "\uE8BD",
        "settings" => "\uE713",
        "about" => "\uE946",
        "restart" => "\uE72C",
        _ => "\uE711",
    };

    /// <summary>
    /// Opens the menu next to the tray icon. <paramref name="iconRect"/> is the
    /// rect the shell reports for the icon; when it is empty (icon folded into
    /// the overflow flyout) the cursor position is used instead.
    /// </summary>
    public void ShowMenu(IReadOnlyList<(string Tag, string Label)> rows,
                         int iconLeft, int iconTop, int iconRight, int iconBottom,
                         int cursorX, int cursorY)
    {
        BuildRows(rows);

        // The shell pins the light/dark choice on the main window's root, which
        // this window cannot see, so mirror it — otherwise the menu follows the
        // OS while the console follows the in-app setting.
        Root.RequestedTheme = AppSettings.Theme switch
        {
            ThemeMode.Light => ElementTheme.Light,
            ThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        // Paint the window opaque first: the card is a translucent layer and this
        // window carries no backdrop, so without it the card blends with the
        // unpainted window behind it and goes grey even in light mode.
        var dark = AppSettings.Theme == ThemeMode.Dark ||
                   (AppSettings.Theme == ThemeMode.Follow &&
                    Microsoft.UI.Xaml.Application.Current.RequestedTheme == ApplicationTheme.Dark);
        var fill = OpaqueMenuFill(dark);
        Root.Background = fill;

        // Belt and braces: also ask DWM to paint its frame in the card's colour.
        // On builds that support it the edge is gone without touching the window
        // styles; on ones that do not, the call is simply ignored.
        var frame = fill.Color;
        var colour = frame.R | (frame.G << 8) | (frame.B << 16);   // COLORREF
        DwmSetWindowAttribute(_hwnd, DWMWA_BORDER_COLOR, ref colour, sizeof(int));

        _scale = DpiScale();
        _widthPx = (int)Math.Round(MenuWidth * _scale);
        _cursorX = cursorX;
        _cursorY = cursorY;
        _useIcon = iconRight > iconLeft && iconBottom > iconTop;
        _iconRect = new RECT { Left = iconLeft, Top = iconTop, Right = iconRight, Bottom = iconBottom };

        // The rect only anchors the menu while the cursor actually sits on it.
        // A stale rect (icon moved by a taskbar re-layout) makes the menu open
        // over empty taskbar instead of over the icon, which reads as a bug in
        // the menu rather than in the rect.
        _anchorOnIcon = _useIcon &&
            cursorX >= _iconRect.Left - AnchorPad && cursorX <= _iconRect.Right + AnchorPad &&
            cursorY >= _iconRect.Top - AnchorPad && cursorY <= _iconRect.Bottom + AnchorPad;

        Items.Width = MenuWidth;

        // Height has to be measured, not read: ActualHeight only reports what the
        // current window clips the card to, so believing it makes the window
        // shrink a little more on every pass until the menu is one row tall.
        Card.Measure(new Windows.Foundation.Size(MenuWidth, 10000));
        var measured = Card.DesiredSize.Height;
        // Before the row templates exist the measure is nearly empty — using it
        // would open a one-row sliver and then jump. Fall back to the arithmetic.
        var plausible = measured >= rows.Count * FallbackRowHeight * 0.6;
        _minPlausibleHeight = rows.Count * FallbackRowHeight * 0.6;
        _menuHeightDip = plausible
            ? measured
            : rows.Count * FallbackRowHeight + FallbackSeparatorHeight + FallbackPadding;
        ApplyHeight(_menuHeightDip);

        _openedAt = DateTime.UtcNow;
        _hadFocus = false;
        _outsideTicks = 0;
        _menuOpen = true;
        _generation++;

        // Show first: HideMenu() leaves the window hidden, and Activate() alone
        // is not guaranteed to bring it back.
        ShowWindow(_hwnd, 5);   // SW_SHOW

        // Above everything, not just activated: Activate() loses to a maximised
        // console, and the menu then sits behind it — its clicks are swallowed and
        // only the console underneath reacts. A tray menu is on top by definition.
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                     SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

        ForceForeground();
        Activate();

        // Keyboard focus on the first row so Esc and the arrow keys land here;
        // without it the window gets the keys only if it won the foreground.
        if (Items.Children.OfType<Button>().FirstOrDefault() is Button first)
        {
            first.Focus(FocusState.Programmatic);
        }

        _focusTimer.Start();

        // One correction after the rows have really been laid out — the first
        // Measure runs before their templates exist. Deliberately not on
        // LayoutUpdated: measuring there starts a layout cycle.
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FitToContent);

        // Flyout entrance: fade in while sliding up out of the tray and popping
        // to full size, the way the shell's own menus arrive. The window is
        // already on screen, so the first frame is simply transparent.
        PlayOpen();
    }

    /// <summary>The entrance: fade, slide up and scale from near-full.</summary>
    private void PlayOpen()
    {
        Comp.FadeSlide(Card, 0, 1, 14, 0, 220, MenuEaseIn, MenuEaseOut);
        Comp.ScaleIn(Card, 0.96f, 1f, 220, MenuEaseIn, MenuEaseOut);
    }

    /// <summary>The exit: fade out, then hide for real when the fade has ended.
    /// The generation check stops a lingering close from hiding a menu that has
    /// already been re-opened.</summary>
    private void PlayClose()
    {
        var hwnd = _hwnd;
        var gen = _generation;
        Comp.Fade(Card, 1, 0, 110, () =>
        {
            if (gen == _generation)
            {
                ShowWindow(hwnd, 0);   // SW_HIDE
            }
        });
    }

    /// <summary>
    /// Sizes the window to the card's natural height, measured with no height
    /// limit so the answer is what the card wants rather than what the current
    /// window clips it to.
    /// </summary>
    private void FitToContent()
    {
        if (!_menuOpen)
        {
            return;
        }

        Card.Measure(new Windows.Foundation.Size(MenuWidth, 10000));
        var natural = Card.DesiredSize.Height;
        // Same floor as the first pass: an early measure would be the one-row
        // sliver, and trusting it would shrink the menu.
        if (natural <= 0 || natural < _minPlausibleHeight)
        {
            return;
        }

        _menuHeightDip = natural;
        // Applies the position too, not only the height: a window that has just
        // been shown does not always honour the MoveAndResize it was given while
        // hidden, so the one post-layout pass is what actually lands the menu.
        ApplyHeight(_menuHeightDip);
    }

    /// <summary>Sizes and positions the window for a given content height.</summary>
    private void ApplyHeight(double heightDip)
    {
        var heightPx = (int)Math.Ceiling(heightDip * _scale);

        int anchorX, anchorY;
        if (_useIcon && _anchorOnIcon)
        {
            // centred above the icon, which is what the shell's own menus do
            anchorX = (int)(_iconRect.Left + (_iconRect.Right - _iconRect.Left) / 2.0);
            anchorY = _iconRect.Top;
        }
        else
        {
            // The shell's rect is stale (or empty): the cursor is where the user
            // actually right-clicked, which is on the icon by definition.
            anchorX = _cursorX;
            anchorY = _cursorY;
        }

        int x = anchorX - _widthPx / 2;
        int y = anchorY - heightPx - (int)(EdgeGap * _scale);

        // keep the menu fully on screen — on the monitor the anchor is on, not
        // on whatever monitor this window last touched
        var work = MonitorWorkArea(anchorX, anchorY);
        var gap = (int)(EdgeGap * _scale);
        x = Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - _widthPx - gap));
        y = Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - heightPx - gap));

        _menuRect = new Windows.Graphics.RectInt32(x, y, _widthPx, heightPx);
        AppWindow.MoveAndResize(_menuRect);
    }

    public void HideMenu()
    {
        if (!_menuOpen) return;   // a second call mid-fade would hide it twice
        _focusTimer.Stop();
        _hadFocus = false;
        _outsideTicks = 0;
        _menuOpen = false;
        PlayClose();
    }

    /// <summary>
    /// The menu fill, forced opaque. The colour is read off the presenter itself —
    /// it carries the theme's own ThemeResource and inherits the theme set on the
    /// root above — so the value stays whatever WinUI ships for a flyout rather
    /// than a hex typed in here. The fallback covers the one case where the
    /// resource has not been re-evaluated for the theme yet, detected by the fill
    /// landing on the wrong side of the light/dark line.
    /// </summary>
    private SolidColorBrush OpaqueMenuFill(bool dark)
    {
        if (Card.Background is SolidColorBrush brush && brush.Color.A > 0)
        {
            var colour = brush.Color;
            var luma = 0.299 * colour.R + 0.587 * colour.G + 0.114 * colour.B;
            if (dark ? luma < 128 : luma > 128)
            {
                return new SolidColorBrush(Windows.UI.Color.FromArgb(255, colour.R, colour.G, colour.B));
            }
        }

        return new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(255, 0x1C, 0x1C, 0x1C)
            : Windows.UI.Color.FromArgb(255, 0xF3, 0xF3, 0xF3));
    }

    private double DpiScale()
    {
        try
        {
            return GetDpiForWindow(_hwnd) / 96.0;
        }
        catch
        {
            return 1.0;
        }
    }

    /// <summary>The work area of the monitor the anchor is on. Picking it off
    /// this window is wrong: the menu window is never moved until now, so its
    /// own coordinates say nothing about where the tray — or the user — is.</summary>
    private RECT MonitorWorkArea(int x, int y)
    {
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        var monitor = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        return GetMonitorInfo(monitor, ref info) ? info.rcWork : new RECT { Right = 1920, Bottom = 1080 };
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    private const int GWL_STYLE = -16;
    private const nint WS_BORDER = 0x00800000;
    private const nint WS_DLGFRAME = 0x00400000;
    private const nint WS_THICKFRAME = 0x00040000;

    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private const uint DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    /// <summary>Windows 11: the colour of the frame DWM draws around the window.</summary>
    private const uint DWMWA_BORDER_COLOR = 34;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern nint GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern nint SetWindowLongPtr(IntPtr hWnd, int nIndex, nint dwNewLong);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
                                            int x, int y, int cx, int cy, uint flags);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hWnd, uint attribute,
                                                    ref int value, int size);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);
}
