using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;
using Windows.Graphics;
using WinRT.Interop;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// One device card: 9:14 portrait — a Fluent card over the window's acrylic
/// backdrop, sliding in from the bottom-right of the work area. Theme follows
/// the app's own light-dark decision, never the OS (see Configure).
/// <para>
/// Layout, top to bottom: a small status line (amber when the device just
/// left), the device name in semibold type, the device's glyph chip — a native
/// accent disc, or an imported product shot for the one device the user
/// replaced — the actions ([拒绝 / 同意] for a pairing request, 打开目录 for a
/// drive), and a "configure in Windows Settings" link. Everything except a
/// pairing request leaves on its own after a few seconds.
/// </para>
/// </summary>
public sealed class DevicePopupWindow : Window
{
    /// <summary>9:14 plus the height of the settings line: the card was sized
    /// before that row existed, and squeezing it in would have eaten the artwork
    /// instead. The width is untouched, so the proportions still read as the
    /// portrait sheet this imitates.</summary>
    private const double WidthDip = 252;
    // The glyph chip is half the artwork it replaced (76 vs 152 dip tall, and
    // never 132 when buttons show), so the sheet no longer needs the old
    // 9:14 height to breathe — at 404 dip a 76 dip chip floated in grey space.
    private const double HeightDip = 316;

    private const int MarginPxDip = 18;
    private const int GapDip = 10;
    private const int SlideInMs = 300;
    private const int SlideOutMs = 200;

    /// <summary>A card that carries a button is also a card that asks to be acted
    /// on, so it earns a little more time than the ones that only inform.</summary>
    private static readonly TimeSpan DwellWithButton = TimeSpan.FromSeconds(9);

    /// <summary>Every card now offers the settings link, so this is the default:
    /// a click away from being useful, but still short enough to not sit on top
    /// of the user's work.</summary>
    private static readonly TimeSpan DwellWithLink = TimeSpan.FromSeconds(7);

    /// <summary>A pairing card waits for the user, but not forever: an ignored
    /// topmost window is worse than a missed prompt.</summary>
    private static readonly TimeSpan PairingTimeout = TimeSpan.FromSeconds(30);

    // Every colour now resolves through Palette.Brush against Theme.xaml —
    // the same dictionaries the shell uses — so this popup follows the app's
    // dark / light decision and the app accent like any other surface.

    private DevicePopupType _type = null!;
    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    private readonly double _scale;
    private Border _card = null!;
    private string? _folder;
    private DispatcherQueueTimer? _dwell;

    /// <summary>Raised instead of Closed: a dismissed card is hidden and put
    /// back in the pool, never destroyed. WinUI's Window.Close() stalls the UI
    /// thread for ~570 ms while it tears the XAML island down — that was the
    /// worst stutter whenever a fourth card evicted the oldest.</summary>
    public event EventHandler? Dismissed;

    // All cards share ONE 16 ms clock. Three cards each running their own 10 ms
    // timer meant ~300 synchronous AppWindow.Move calls per second on the UI
    // thread, which is what made the shell stutter while a stack was sliding.
    private static readonly List<DevicePopupWindow> Animating = new();
    private static DispatcherQueueTimer? _frameTimer;
    private static bool _frameRunning;

    private int _fromX, _fromY, _toX, _toY, _duration;
    private bool _animLeaving;
    private Stopwatch? _animWatch;
    private int _lastX = int.MinValue, _lastY = int.MinValue;
    private bool _leaving;


    /// <summary>
    /// Creates the WinUI window once. Content is (re)built by
    /// <see cref="Configure"/> before every appearance: the window object is
    /// pooled, so the ~100 ms cost of constructing a XAML island is paid only
    /// for the first three cards the process ever shows (and warmed at idle
    /// during start-up).
    /// </summary>
    public DevicePopupWindow()
    {
        Title = "SevenEndpoint Device";

        _hwnd = WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(_hwnd));

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        _appWindow.IsShownInSwitchers = false;
        StripFrame(_hwnd);

        // Native material under every card this window will ever show. Pooled
        // windows are created once, so the backdrop is assigned exactly here,
        // before the first Configure().
        try
        {
            if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
            {
                SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();
            }
        }
        catch
        {
            // the card tint falls back to the opaque Theme.xaml surface
        }

        _scale = GetDpiForWindow(_hwnd) / 96.0;
        _appWindow.Resize(new SizeInt32(WidthPx(), HeightPx()));

        if (_appWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: true })
        {
            _appWindow.Move(new PointInt32(
                WorkArea().X + WorkArea().Width + 8,
                TargetTop(0)));
        }

        // Content, corners and the dwell clock are set per appearance.
    }

    /// <summary>Rebuilds the card for a new device event and arms its clock.
    /// Called on a pooled window; costs ~1 ms now that the icon is cached.</summary>
    public void Configure(DevicePopupType type, string deviceName,
                          DevicePopupState state, string? folder)
    {
        var perf = Stopwatch.StartNew();
        _type = type;
        _folder = folder;
        _leaving = false;
        _dwell?.Stop();

        _card = BuildCard(type, deviceName, state);

        // Palette.Brush already paints every colour from the app's own
        // decision, but the native controls inside the card —
        // AccentButtonStyle, the HyperlinkButton, the plain Button — resolve
        // their templates from RequestedTheme. Left unset, this window
        // follows the OS: a dark app on a light OS painted white buttons on
        // the dark card, which read as broken. Stamp the app's choice, the
        // way ShellTheme.ApplyTo and TrayMenuWindow already do.
        _card.RequestedTheme = ShellTheme.Resolve(AppSettings.Theme);

        Content = _card;
        FitCorners();

        _dwell = type.Pairing && state == DevicePopupState.Pairing
            ? Arm(PairingTimeout, quiet: true)
            : folder is not null
                ? Arm(DwellWithButton, quiet: false)
                : Arm(DwellWithLink, quiet: false);

        App.DevLog($"popup perf: configure {perf.ElapsedMilliseconds} ms");
    }

    /// <summary>Leave a fresh pooled window hidden until it is configured.</summary>
    public void HideForPool()
    {
        _leaving = false;
        try { ShowWindow(_hwnd, 0); } catch { }
    }

    // ===================== layout =====================

    /// <summary>The small line at the top. Inserted cards keep the type's own
    /// verb; everything else switches to the one word that says what happened.</summary>
    private static (string Text, string BrushKey) StatusOf(
        DevicePopupType type, DevicePopupState state) => state switch
    {
        DevicePopupState.Removed => ("Popup_StatusRemoved", "Warn"),
        DevicePopupState.Disconnected => ("Popup_StatusDisconnected", "Warn"),
        DevicePopupState.Paired => ("Popup_StatusPaired", "Ok"),
        DevicePopupState.Pairing => ("Popup_StatusPairing", "Muted"),
        _ => (type.StatusKey, "Muted"),
    };

    private Border BuildCard(DevicePopupType type, string deviceName, DevicePopupState state)
    {
        var (statusKey, statusBrushKey) = StatusOf(type, state);

        // ---- line 1: small status, amber when the device just left ----
        var status = new TextBlock
        {
            Text = Localization.T(statusKey),
            FontSize = 12,
            Foreground = Palette.Brush(statusBrushKey),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };

        // ---- line 2: the device name ----
        var name = new TextBlock
        {
            Text = deviceName,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.Brush("Text"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 5, 0, 0),
        };

        // ---- the artwork ----
        // Default: one native glyph per device family, drawn by Segoe Fluent
        // Icons in the accent colour inside a soft accent circle — the same
        // treatment Windows 11 Settings gives a connected device. The old
        // product-shot PNG pinned to a pale chip is gone: on a dark card that
        // 132 dip chip read as a white sticker glued over the toast, the single
        // ugliest thing the card could wear. A user replacement PNG (developer
        // page import) still wins and keeps the pale chip, because its own
        // colours are unknown and it was matted for a light plate.
        var pairing = type.Pairing && state == DevicePopupState.Pairing;

        FrameworkElement artwork;
        if (NotifyIcons.HasCustom(type.Key))
        {
            var icon = new Image
            {
                Source = NotifyIcons.Load(type.Key),
                Stretch = Stretch.Uniform,
                Width = 112,
                Height = 112,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            artwork = new Border
            {
                Width = 112,
                Height = 112,
                CornerRadius = new CornerRadius(12),
                Background = Palette.Brush("IconChip"),
                Child = icon,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 12, 0, 12),
            };
        }
        else
        {
            artwork = new Border
            {
                Width = 76,
                Height = 76,
                CornerRadius = new CornerRadius(38),
                Background = Palette.Brush("AccentSoft"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon
                {
                    Glyph = GlyphFor(type.Kind),
                    FontFamily = new FontFamily("Segoe Fluent Icons"),
                    FontSize = 34,
                    Foreground = Palette.Brush("Accent"),
                },
                Margin = new Thickness(0, 14, 0, 14),
            };
        }

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.Children.Add(status);
        Grid.SetRow(name, 1);
        body.Children.Add(name);
        Grid.SetRow(artwork, 2);
        body.Children.Add(artwork);

        if (pairing)
        {
            var buttons = BuildPairingButtons();
            Grid.SetRow(buttons, 3);
            body.Children.Add(buttons);
        }
        else if (_folder is { } folder)
        {
            var open = BuildOpenFolderButton(folder);
            Grid.SetRow(open, 3);
            body.Children.Add(open);
        }

        // Last row, on every card: the way to the place where this device is
        // actually configured. The card can say what happened, only Windows can
        // change it.
        var link = BuildSettingsLink();
        Grid.SetRow(link, 4);
        body.Children.Add(link);

        return new Border
        {
            // The window carries a DesktopAcrylicBackdrop; the card is the
            // translucent Fluent tint over it (an opaque fallback for hosts
            // where the compositor refuses the material).
            Background = Palette.Brush("ToastCard"),
            BorderBrush = Palette.Brush("Border"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(22, 22, 22, 18),
            Child = body,
        };
    }

    /// <summary>
    /// The one action a storage card offers: Explorer on the drive root. Grey,
    /// not the accent — the reference sheet puts a pale grey pill here and keeps
    /// colour for the link below it, which is also the only way the two
    /// different actions stay distinguishable at a glance.
    /// </summary>
    private Button BuildOpenFolderButton(string folder)
    {
        var button = new Button
        {
            Content = Localization.T("Popup_OpenFolder"),
            Height = 32,
            MinHeight = 32,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            Margin = new Thickness(0, 14, 0, 0),
        };
        button.Click += (s, e) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"")
                {
                    UseShellExecute = true,
                });
                App.DevLog($"popup: {_type.Key} opened {folder}");
            }
            catch (Exception ex)
            {
                App.DevLog("popup: open folder failed — " + ex.Message);
            }

            Dismiss();
        };
        return button;
    }

    /// <summary>
    /// "Configure in Windows Settings", in link blue at the foot of the card.
    /// A device card can report what happened; only Windows can change how the
    /// device behaves, so the last line is the door to that page. The URI is
    /// the closest page the shell exposes for this family — Windows has no
    /// per-device settings deep link — with the settings home as a fallback.
    /// </summary>
    private HyperlinkButton BuildSettingsLink()
    {
        var link = new HyperlinkButton
        {
            Content = Localization.T("Popup_OpenSettings"),
            Padding = new Thickness(0, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
        };

        link.Click += (s, e) =>
        {
            OpenSettings();
            Dismiss();
        };
        return link;
    }

    /// <summary>Opens the Settings page for this family of device, falling back
    /// to the Settings home when the shell does not know the page (older
    /// builds, or a family with no page of its own).</summary>
    private void OpenSettings()
    {
        foreach (var uri in SettingsTargets())
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                App.DevLog($"popup: {_type.Key} opened {uri}");
                return;
            }
            catch (Exception ex)
            {
                App.DevLog($"popup: {uri} failed — {ex.Message}");
            }
        }
    }

    private IEnumerable<string> SettingsTargets()
    {
        var page = _type.Kind switch
        {
            DevicePopupKind.Wifi => "ms-settings:network-wifi",
            DevicePopupKind.Monitor => "ms-settings:display",
            DevicePopupKind.Keyboard => "ms-settings:typing",
            DevicePopupKind.Mouse => "ms-settings:mousetouchpad",
            DevicePopupKind.Headphones or DevicePopupKind.Speaker => "ms-settings:sound",
            DevicePopupKind.Microphone => "ms-settings:privacy-microphone",
            DevicePopupKind.BtPairing or DevicePopupKind.BluetoothOther => "ms-settings:bluetooth",
            _ => "ms-settings:devices",
        };

        yield return page;
        if (page != "ms-settings:devices") yield return "ms-settings:devices";
        yield return "ms-settings:";
    }

    private Grid BuildPairingButtons()
    {
        var decline = new Button
        {
            Content = Localization.T("Popup_Decline"),
            Height = 32,
            MinHeight = 32,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        decline.Click += (s, e) =>
        {
            App.DevLog($"popup: {_type.Key} declined");
            Dismiss();
        };

        // Stock platform pairing: a plain secondary and an accent-filled
        // primary — the same pair a ContentDialog puts at its foot.
        var accept = new Button
        {
            Content = Localization.T("Popup_Accept"),
            Height = 32,
            MinHeight = 32,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        accept.Click += (s, e) =>
        {
            App.DevLog($"popup: {_type.Key} accepted");
            Dismiss();
        };

        var grid = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 16, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(decline);
        Grid.SetColumn(accept, 1);
        grid.Children.Add(accept);
        return grid;
    }

    // ===================== placement =====================

    /// <summary>First appearance: park past the right edge, show, then slide to
    /// the slot. Anything else and the card is simply there, which reads as a
    /// glitch instead of a notification.</summary>
    public void Enter(int slot)
    {
        var perf = Stopwatch.StartNew();
        _appWindow.Move(new PointInt32(WorkArea().X + WorkArea().Width + 8, TargetTop(slot)));
        ShowWindow(_hwnd, 5); // SW_SHOW: pooled windows were hidden on dismissal
        Activate();
        App.DevLog($"popup perf: activate {perf.ElapsedMilliseconds} ms");
        _dwell?.Start();
        AnimateTo(TargetLeft(), TargetTop(slot), SlideInMs, leaving: false);
        App.DevLog($"popup perf: enter anim {perf.ElapsedMilliseconds} ms");
    }

    /// <summary>Move to another stack slot (a newer card pushed this one up).</summary>
    public void PlaceAt(int slot, bool animate)
    {
        if (_leaving) return;
        var target = TargetTop(slot);
        if (!animate)
        {
            _appWindow.Move(new PointInt32(TargetLeft(), target));
            return;
        }

        AnimateTo(TargetLeft(), target, 220, leaving: false);
    }

    private void AnimateTo(int targetX, int targetY, int durationMs, bool leaving)
    {
        _fromX = _appWindow.Position.X;
        _fromY = _appWindow.Position.Y;
        _toX = targetX;
        _toY = targetY;
        _duration = durationMs;
        _animLeaving = leaving;
        _animWatch = Stopwatch.StartNew();
        _lastX = int.MinValue;
        _lastY = int.MinValue;

        if (!Animating.Contains(this)) Animating.Add(this);
        EnsureFrameTimer();
    }

    /// <summary>One timer for the whole stack, started only while something is
    /// actually moving. 16 ms ≈ 60 fps; 10 ms was 100 fps of pure P/Invoke.</summary>
    private static void EnsureFrameTimer()
    {
        if (_frameTimer is null)
        {
            _frameTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _frameTimer.Interval = TimeSpan.FromMilliseconds(16);
            _frameTimer.IsRepeating = true;
            _frameTimer.Tick += (t, e) =>
            {
                // Snapshot: Frame() can close a card, and the Closed handler
                // relayouts the stack (which starts new animations) mid-tick.
                foreach (var w in Animating.ToArray()) Frame(w);

                if (Animating.Count == 0)
                {
                    t.Stop();
                    _frameRunning = false;
                }
            };
        }

        if (_frameRunning) return;
        _frameRunning = true;
        _frameTimer.Start();
    }

    private static void Frame(DevicePopupWindow w)
    {
        var watch = w._animWatch;
        if (watch is null)
        {
            Animating.Remove(w);
            return;
        }

        var p = Math.Clamp(watch.Elapsed.TotalMilliseconds / w._duration, 0.0, 1.0);
        var eased = w._animLeaving ? p * p * p : 1 - Math.Pow(1 - p, 3);
        var x = (int)Math.Round(w._fromX + ((long)w._toX - w._fromX) * eased);
        var y = (int)Math.Round(w._fromY + ((long)w._toY - w._fromY) * eased);

        // Sub-pixel easing repeats the same integer position for several frames;
        // skip those Move calls entirely.
        if (x != w._lastX || y != w._lastY)
        {
            w._appWindow.Move(new PointInt32(x, y));
            w._lastX = x;
            w._lastY = y;
        }

        if (p < 1.0) return;

        Animating.Remove(w);
        w._animWatch = null;
        if (w._animLeaving) w.Park();
    }

    /// <summary>Slides out and closes. <paramref name="quiet"/> skips the
    /// animation when the host is evicting the oldest card.</summary>
    public void Dismiss(bool quiet = false)
    {
        if (_leaving) return;
        _leaving = true;
        Animating.Remove(this);
        _animWatch = null;
        _dwell?.Stop();

        if (quiet)
        {
            Park();
            return;
        }

        AnimateTo(WorkArea().X + WorkArea().Width + 8, _appWindow.Position.Y, SlideOutMs, leaving: true);
    }

    /// <summary>Hide the card and hand the window back to the host's pool.
    /// No Close(), no XAML-island teardown, no 570 ms UI stall.</summary>
    private void Park()
    {
        _dwell?.Stop();
        try { ShowWindow(_hwnd, 0); } catch { }   // SW_HIDE
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    private int WidthPx() => (int)Math.Round(WidthDip * _scale);

    private int HeightPx() => (int)Math.Round(HeightDip * _scale);

    private static RectInt32 _workArea;
    private static DateTime _workAreaAt = DateTime.MinValue;

    private RectInt32 WorkArea()
    {
        // Placement asks for this several times per card (Enter, PlaceAt,
        // Dismiss, TargetLeft, TargetTop). A 2 s cache keeps the COM lookup off
        // the animation path without going stale when a monitor is moved.
        var now = DateTime.UtcNow;
        if (now - _workAreaAt < TimeSpan.FromSeconds(2)) return _workArea;

        _workArea = DisplayArea.GetFromWindowId(
            _appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        _workAreaAt = now;
        return _workArea;
    }

    private int TargetLeft()
    {
        var area = WorkArea();
        return area.X + area.Width - WidthPx() - (int)Math.Round(MarginPxDip * _scale);
    }

    private int TargetTop(int slot)
    {
        var area = WorkArea();
        var step = HeightPx() + (int)Math.Round(GapDip * _scale);
        return area.Y + area.Height - HeightPx() - (int)Math.Round(MarginPxDip * _scale) - slot * step;
    }

    /// <summary>The auto-dismiss clock. Started when the card is actually on
    /// screen, so the five seconds are five visible seconds.</summary>
    private DispatcherQueueTimer Arm(TimeSpan after, bool quiet)
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = after;
        timer.IsRepeating = false;
        timer.Tick += (s, e) =>
        {
            timer.Stop();
            if (_leaving) return;
            Dismiss(quiet: quiet);
        };
        return timer;
    }

    // ===================== asset + colour =====================

    /// <summary>Segoe Fluent Icons glyph per device family. Codepoints verified
    /// against the rendered contact sheet shots/_s51_device_glyphs.png the same
    /// way Icons.cs verified its set. The font has no dedicated headphone
    /// glyph, so audio gear shares the volume glyph — how the tray already
    /// shows it — and the two drive families share the tall USB stick.</summary>
    private static string GlyphFor(DevicePopupKind kind) => kind switch
    {
        DevicePopupKind.BtPairing or DevicePopupKind.BluetoothOther => "\uE702", // bluetooth
        DevicePopupKind.Wifi => "\uE701",                                        // wifi
        DevicePopupKind.Monitor => "\uE7F8",                                     // monitor
        DevicePopupKind.Keyboard => "\uE765",                                    // keyboard
        DevicePopupKind.Mouse => "\uE962",                                       // mouse
        DevicePopupKind.Gamepad => "\uE7FC",                                     // gamepad
        DevicePopupKind.Headphones or DevicePopupKind.Speaker => "\uE767",       // volume
        DevicePopupKind.Microphone => "\uE720",                                  // microphone
        DevicePopupKind.PortableDrive or DevicePopupKind.UsbOther => "\uE88E",   // usb stick
        _ => "\uEDA2",                                                           // usb drive
    };

    // ===================== frame =====================

    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Same corner treatment as the scan toast: let DWM round the
    /// window, which also hides the island's black corners, and drop the card's
    /// own radius when it took. Windows 10 falls back to the card radius.</summary>
    private void FitCorners()
    {
        try
        {
            var round = 2; // DWMWCP_ROUND
            var hr = DwmSetWindowAttribute(_hwnd, 33, ref round, sizeof(int));
            _card.CornerRadius = hr == 0 ? new CornerRadius(0) : new CornerRadius(8);
        }
        catch
        {
            // cosmetic
        }
    }

    private static void StripFrame(IntPtr hwnd)
    {
        try
        {
            const int GWL_STYLE = -16;
            const int WS_CAPTION = 0x00C00000;
            const int WS_THICKFRAME = 0x00040000;
            const int SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004;
            const int SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;

            var style = GetWindowLong(hwnd, GWL_STYLE);
            SetWindowLong(hwnd, GWL_STYLE, style & ~(WS_CAPTION | WS_THICKFRAME));
            _ = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        catch
        {
            // cosmetic
        }
    }
}
