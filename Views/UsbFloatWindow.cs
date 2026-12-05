using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// The removable-drive card that slides in from the bottom-right when a USB
/// volume appears. Frameless, native WinUI 3 controls throughout, and a real
/// Mica backdrop (acrylic / solid fallback where Mica is unavailable) so the
/// card sits on the desktop glass rather than on a black XAML island.
/// <para>
/// One instance is created per insertion and kept alive for the lifetime of
/// the process. Dismissing hides it instead of closing it — closing a WinUI
/// window costs hundreds of milliseconds and would stall the next insertion.
/// </para>
/// </summary>
public sealed class UsbFloatWindow : Window
{
    private const double WidthDip = 396;
    private const double HeightDip = 202;
    private const int MarginPx = 20;
    private const int SlideMs = 280;

    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    private readonly DispatcherQueue _queue;
    private readonly UsbScanService _scanner = new();
    private CancellationTokenSource? _cts;

    private readonly FontIcon _driveGlyph;
    private readonly TextBlock _title;
    private readonly TextBlock _letter;
    private readonly TextBlock _label;
    private readonly TextBlock _capacity;
    private readonly ProgressBar _usage;
    private readonly TextBlock _status;
    private readonly ProgressBar _scanBar;
    private readonly Button _scanButton;
    private readonly Button _openButton;
    private readonly Button _closeButton;
    private readonly Border _card;
    private readonly Brush _cardBrush;

    private UsbDrive? _drive;
    private DispatcherQueueTimer? _slide;
    private bool _visible;
    private bool _scanning;

    public UsbFloatWindow()
    {
        Title = "SevenEndpoint · USB";
        _hwnd = WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(_hwnd));
        _queue = DispatcherQueue.GetForCurrentThread()!;

        // The first scan click must not pay for extracting the embedded 31 MB
        // model on the UI thread — that read as the card freezing. Warm the
        // engine up in the background while the card slides in.
        _ = Task.Run(() => { try { _ = LocalEngineService.Available; } catch { } });

        if (_appWindow.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(false, false);
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
        }
        StripFrame(_hwnd);
        FitCorners();

        _cardBrush = ApplyBackdrop();
        var scale = Scale();
        _appWindow.Resize(new SizeInt32((int)Math.Round(WidthDip * scale), (int)Math.Round(HeightDip * scale)));

        // ------------------------------------------------------------ header
        _driveGlyph = new FontIcon
        {
            Glyph = "\uE88E", // usb
            FontSize = 22,
            Foreground = Palette.DynamicBrush("Accent"),
        };
        var iconPlate = new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(10),
            Background = Tint("Accent", 34),
            Child = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _driveGlyph },
            },
        };

        _title = new TextBlock
        {
            Text = Localization.T("Usb_Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Palette.DynamicBrush("Text"),
        };
        _letter = new TextBlock
        {
            Text = "",
            FontSize = 12,
            Foreground = Palette.DynamicBrush("Accent"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        };
        _label = new TextBlock
        {
            Text = "",
            FontSize = 12,
            Foreground = Palette.DynamicBrush("Muted"),
            TextTrimming = Microsoft.UI.Xaml.TextTrimming.CharacterEllipsis,
        };
        var identity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        identity.Children.Add(_letter);
        identity.Children.Add(_label);

        var headText = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        headText.Children.Add(_title);
        headText.Children.Add(identity);

        _closeButton = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 14 }, // X
            Width = 30, Height = 30,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_closeButton, Localization.T("Usb_Close"));
        _closeButton.Click += (s, e) => SlideOut();

        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(iconPlate);
        Grid.SetColumn(headText, 1);
        headText.Margin = new Thickness(12, 0, 8, 0);
        header.Children.Add(headText);
        Grid.SetColumn(_closeButton, 2);
        header.Children.Add(_closeButton);

        // ----------------------------------------------------------- capacity
        _capacity = new TextBlock
        {
            FontSize = 12,
            Foreground = Palette.DynamicBrush("Muted"),
            Margin = new Thickness(0, 0, 0, 5),
        };
        _usage = new ProgressBar
        {
            Height = 4,
            Foreground = Palette.DynamicBrush("Accent"),
            Background = Tint("Muted", 30),
            Margin = new Thickness(0, 0, 0, 10),
        };

        // ------------------------------------------------------------- status
        _status = new TextBlock
        {
            Text = "",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Palette.DynamicBrush("Text"),
            MinHeight = 36,
            Margin = new Thickness(0, 0, 0, 4),
        };
        _scanBar = new ProgressBar
        {
            Height = 4,
            IsIndeterminate = false,
            Visibility = Visibility.Collapsed,
            Foreground = Palette.DynamicBrush("Accent"),
            Background = Tint("Muted", 30),
        };

        // ------------------------------------------------------------ actions
        _scanButton = new Button
        {
            Content = Localization.T("Usb_Scan"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            MinWidth = 116,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_scanButton, "usb-scan");
        _scanButton.Click += OnScanClick;

        _openButton = new Button
        {
            Content = Localization.T("Usb_Open"),
            MinWidth = 92,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_openButton, "usb-open");
        _openButton.Click += OnOpenClick;

        var actions = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        _scanButton.Margin = new Thickness(0, 0, 6, 0);
        _openButton.Margin = new Thickness(6, 0, 0, 0);
        actions.Children.Add(_scanButton);
        actions.Children.Add(_openButton);
        Grid.SetColumn(_openButton, 1);

        var body = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        body.Children.Add(header);
        body.Children.Add(_capacity);
        body.Children.Add(_usage);
        body.Children.Add(_status);
        body.Children.Add(_scanBar);
        body.Children.Add(actions);

        _card = new Border
        {
            Background = _cardBrush,
            BorderThickness = new Thickness(0),
            Child = body,
        };
        // The card's ThemeResource brushes must follow the saved shell theme,
        // not the OS: with the mode pinned to Light on a dark OS the stock
        // controls (buttons, slider) would render dark and become unreadable
        // on the light card fill. Same rule ConsentWindow and the toast use.
        _card.RequestedTheme = ShellTheme.Resolve(AppSettings.Theme);
        // The card is pooled and can stay on screen while the shell switches
        // mode. Re-resolve the veil when its requested theme actually changes,
        // otherwise a light card keeps a dark tint after the flip.
        _card.ActualThemeChanged += (_, _) =>
        {
            var brush = ApplyBackdrop();
            _card.Background = brush;
        };
        Content = _card;

        _appWindow.Closing += (s, e) =>
        {
            // Keep the pooled window alive: a device card is reconfigured, not
            // reconstructed, on the next insertion.
            if (_visible) e.Cancel = true;
        };
    }

    /// <summary>Material follows the saved backdrop choice + the OS
    /// transparency switch via ShellMaterial. Returns the brush the card must
    /// paint: a light veil when a material is live (so text stays readable
    /// while the wallpaper still shows through), opaque when solid.</summary>
    private Brush ApplyBackdrop()
    {
        if (ShellMaterial.TryApply(this))
        {
            App.DevLog("usb float: material backdrop on");
            // The material tints the *window* from the wallpaper; an opaque
            // card would paint right over it. Use a light veil so the material
            // is actually visible while text stays readable.
            var veil = ShellTheme.IsDark()
                ? Windows.UI.Color.FromArgb(72, 32, 32, 32)
                : Windows.UI.Color.FromArgb(132, 255, 255, 255);
            return new SolidColorBrush(veil);
        }
        App.DevLog("usb float: solid fallback");
        return Palette.DynamicBrush("PanelSolid");
    }

    /// <summary>Shows the card for a newly inserted volume and starts an idle
    /// hint. Re-configures in place when the same window is reused.</summary>
    public void Configure(UsbDrive drive)
    {
        _drive = drive;
        _letter.Text = drive.Letter;
        _label.Text = drive.Label;
        var used = Math.Max(0, drive.Total - drive.Free);
        _capacity.Text = string.Format(Localization.T("Usb_Capacity"),
            FormatBytes(used), FormatBytes(drive.Total), Math.Round(Pct(used, drive.Total), 1));
        _usage.Value = Pct(used, drive.Total);
        _status.Text = Localization.T("Usb_Ready");
        _scanBar.Visibility = Visibility.Collapsed;
        _scanBar.Value = 0;
        _scanning = false;
        _scanButton.IsEnabled = true;
        _scanButton.Content = Localization.T("Usb_Scan");
        _title.Text = Localization.T("Usb_Title");
        _openButton.Content = Localization.T("Usb_Open");
    }

    /// <summary>Slides in from the right edge. Parked off-screen first so frame
    /// one is already where the animation starts.</summary>
    public void ShowCard()
    {
        _appWindow.Move(new PointInt32(OffRight(), TargetTop()));
        Activate();
        // A backdrop assigned before the first activation does not attach;
        // re-assert it now that the window is really on screen.
        ApplyBackdrop();
        _visible = true;
        SlideTo(TargetLeft(), false);
    }

    public void SlideOut()
    {
        if (!_visible) return;
        CancelScan();
        SlideTo(OffRight(), true);
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        if (_drive is null) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_drive.Root}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            App.DevLog("usb float: open failed — " + ex.Message);
        }
        SlideOut();
    }

    private void OnScanClick(object sender, RoutedEventArgs e) => BeginScan();

    /// <summary>Entry for both the button and the "scan on insert" option.</summary>
    public void BeginScan()
    {
        if (_drive is null || _scanning) return;
        _ = RunScan();
    }

    private async Task RunScan()
    {

        if (AppSettings.Decision == AppSettings.MalwarePolicy.Ask)
        {
            // This card is non-modal by design; a decision dialog would leave
            // a scan waiting behind a prompt the user cannot see. Quarantine
            // is the safe default for an unattended removable drive.
            App.DevLog("usb scan: Ask policy degraded to quarantine on a device card");
        }

        _scanning = true;
        _cts = new CancellationTokenSource();
        _scanButton.Content = Localization.T("Usb_Stop");
        _scanButton.Style = (Style)Application.Current.Resources["DefaultButtonStyle"];
        _status.Text = Localization.T("Usb_Scanning");
        _scanBar.Visibility = Visibility.Visible;
        _scanBar.IsIndeterminate = true;

        var target = _drive;
        if (target is null) return;
        var progress = new Progress<UsbScanProgress>(p =>
        {
            ScanStatusHub.UsbProgress(p);
            _scanBar.IsIndeterminate = false;
            _scanBar.Value = p.Total <= 0 ? 0 : 100.0 * p.Scanned / p.Total;
            _status.Text = string.Format(Localization.T("Usb_Progress"),
                p.Scanned, p.Total, p.Threats);
        });

        UsbScanResult result;
        try
        {
            result = await _scanner.ScanAsync(target, progress, _cts.Token);
        }
        catch (Exception ex)
        {
            App.DevLog("usb scan: failed — " + ex.Message);
            result = new UsbScanResult(0, 0, 0, 1, false, "error");
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _scanning = false;
            _scanButton.IsEnabled = true;
            _scanButton.Content = Localization.T("Usb_Scan");
            _scanButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        }

        ScanStatusHub.UsbEnd(result.Threats,
            result.Canceled ? "canceled"
            : !string.IsNullOrEmpty(result.Blocked) ? "blocked" : "clean");
        if (result.Canceled)
        {
            _status.Text = Localization.T("Usb_Stopped");
            _scanBar.Visibility = Visibility.Collapsed;
            return;
        }
        if (result.Blocked.Length > 0)
        {
            _status.Text = result.Blocked == "region"
                ? Localization.T("Usb_RegionBlocked")
                : Localization.T("Usb_EngineOff");
            _scanBar.Visibility = Visibility.Collapsed;
            return;
        }

        _scanBar.Value = 100;
        if (result.Threats > 0)
        {
            _status.Foreground = Palette.DynamicBrush("Warn");
            _status.Text = string.Format(Localization.T("Usb_Threats"),
                result.Threats, result.Handled, result.Scanned);
        }
        else if (result.Scanned == 0)
        {
            _status.Foreground = Palette.DynamicBrush("Muted");
            _status.Text = Localization.T("Usb_Empty");
        }
        else
        {
            _status.Foreground = Palette.DynamicBrush("Ok");
            _status.Text = string.Format(Localization.T("Usb_Clean"), result.Scanned);
        }
    }

    private void CancelScan()
    {
        try { _cts?.Cancel(); } catch { }
    }

    /// <summary>Used when the user turns the whole feature off in Settings.</summary>
    public void Dismiss()
    {
        CancelScan();
        if (_visible) SlideOut();
    }

    public void NotifyRemoved()
    {
        CancelScan();
        if (!_visible) return;
        _status.Foreground = Palette.DynamicBrush("Muted");
        _status.Text = Localization.T("Usb_Removed");
        _scanButton.IsEnabled = false;
        _openButton.IsEnabled = false;
        SlideOut();
    }

    // ============================ animation ============================

    private void SlideTo(int targetX, bool leaving)
    {
        _slide?.Stop();
        var fromX = CurrentLeft();
        var sw = Stopwatch.StartNew();
        var timer = _queue.CreateTimer();
        _slide = timer;
        timer.Interval = TimeSpan.FromMilliseconds(10);
        timer.Tick += (t, e) =>
        {
            var p = Math.Clamp(sw.Elapsed.TotalMilliseconds / SlideMs, 0.0, 1.0);
            var eased = leaving ? p * p * p : 1 - Math.Pow(1 - p, 3);
            var x = (int)Math.Round(fromX + ((long)targetX - fromX) * eased);
            _appWindow.Move(new PointInt32(x, TargetTop()));
            if (p < 1.0) return;
            t.Stop();
            _slide = null;
            if (!leaving) return;
            _visible = false;
            _appWindow.Hide();
        };
        timer.Start();
    }

    private int CurrentLeft()
    {
        try { return _appWindow.Position.X; }
        catch { return TargetLeft(); }
    }

    // ============================ geometry ============================

    private int ScalePx(double dip) => (int)Math.Round(dip * Scale());

    private RectInt32 WorkArea() =>
        DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;

    private int TargetLeft()
    {
        var a = WorkArea();
        return a.X + a.Width - ScalePx(WidthDip) - MarginPx;
    }

    private int TargetTop()
    {
        var a = WorkArea();
        return a.Y + a.Height - ScalePx(HeightDip) - MarginPx;
    }

    private int OffRight()
    {
        var a = WorkArea();
        return a.X + a.Width + 8;
    }

    private double Scale()
    {
        try { return Content?.XamlRoot?.RasterizationScale ?? 1.0; }
        catch { return 1.0; }
    }

    // ============================= helpers ============================

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.0} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):0} MB";
        return $"{bytes / 1024.0:0} KB";
    }

    private static double Pct(long used, long total) =>
        total <= 0 ? 0 : Math.Clamp(100.0 * used / total, 0, 100);

    private static Brush Tint(string key, byte alpha)
    {
        var c = Microsoft.UI.Colors.Transparent;
        if (Palette.DynamicBrush(key) is SolidColorBrush s) c = s.Color;
        return new SolidColorBrush(Windows.UI.Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    // ---- frame stripping ----
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void FitCorners()
    {
        try
        {
            var round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(_hwnd, 33, ref round, sizeof(int));
        }
        catch { }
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
        catch { }
    }
}
