using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// The bottom-right always-on-top toast shown while the download guard scans
/// a file. Frameless, so it cannot be dragged, moved, resized or closed by
/// hand. It slides in from the right edge, spins the system progress ring while
/// the engine works, swaps the ring for a verdict badge, then slides back out
/// the same way after holding the result on screen for a few seconds.
///
/// One instance serves every scan: the guard raises paired
/// ScanStarted/ScanProgress/ScanEnded events and the shell routes them here.
/// Several scans can overlap, so the toast only reports a verdict once the last
/// one finishes.
/// </summary>
public sealed class CloudScanToast : Window
{
    private const double WidthDip = 424;
    private const double HeightDip = 92;
    private const int MarginPx = 20;
    private const int SlideInMs = 260;
    private const int SlideOutMs = 230;
    private const double IconBox = 40;
    private const double RingBox = 36;

    /// <summary>How long the verdict stays readable before the toast leaves.
    /// The whole point of the result state is that the user notices it, so this
    /// is deliberately slow enough to open.</summary>
    private static readonly TimeSpan ResultDwell = TimeSpan.FromSeconds(8);

    // The two hand-written palettes are gone: every colour now resolves
    // through Palette.Brush against Theme.xaml — the same dictionaries the
    // shell uses — so the toast follows the app's dark/light decision, the
    // chosen accent and the system status colours with nothing to drift.
    // The card tint (ToastCard) keeps ~78% / ~90% alpha over the acrylic
    // backdrop, the way a Win11 notification card sits on its glass layer.

    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    /// <summary>True when the window really has an acrylic backdrop. Decides
    /// whether the card may be translucent or has to paint itself opaque.</summary>
    private readonly bool _acrylic;

    private readonly ProgressRing _ring;
    private readonly Border _safeBadge;
    private readonly Border _threatBadge;
    private readonly TextBlock _title;
    private readonly TextBlock _fileName;
    private readonly ProgressBar _bar;
    private readonly SolidColorBrush _barBrush;
    private readonly Border _card;
    private readonly FontIcon _shield;
    private readonly FontIcon _tick;
    private Storyboard? _iconStory;
    private DispatcherQueueTimer? _barTint;
    private DispatcherQueueTimer? _slide;
    private DispatcherQueueTimer? _dwell;
    private int _active;
    private bool _visible;

    public CloudScanToast()
    {
        Title = "SevenEndpoint Scan";

        _hwnd = WindowNative.GetWindowHandle(this);
        var id = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(id);

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            // No chrome at all: nothing to drag, nothing to close.
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }
        StripFrame(_hwnd);

        // A toast keeps the system's rounded corners; only the painted border
        // goes, same treatment the lock screen gives its edge.
        try
        {
            var noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
            _ = DwmSetWindowAttribute(_hwnd, 34, ref noBorder, sizeof(int)); // DWMWA_BORDER_COLOR
        }
        catch
        {
        }

        _appWindow.Closing += (s, e) => e.Cancel = _active > 0;

        // Frosted glass. The card below is painted at ~70% alpha, so the window
        // needs a real backdrop behind it — without one the island's black shows
        // through and the toast reads as a dark smear instead of blur.
        _acrylic = TryEnableAcrylic();

        var scale = GetScale();
        _appWindow.Resize(new SizeInt32(
            (int)Math.Round(WidthDip * scale),
            (int)Math.Round(HeightDip * scale)));

        // ---- icon slot: ring while scanning, badge when we know ----
        // Glyphs come from the native icon font (SymbolThemeFontFamily), not
        // from bitmaps, so they pick up the colour we hand them.
        _ring = new ProgressRing
        {
            Width = RingBox,
            Height = RingBox,
            IsActive = false,
            Foreground = Palette.Brush("Accent"),
            Background = Palette.Brush("AccentSoft"),
        };

        // Same silhouette in both states — a shield — so the verdict reads as
        // one icon changing rather than two unrelated pictures swapping. Both
        // code points exist in Segoe Fluent Icons and in Segoe MDL2 Assets, so
        // the glyph survives an older Windows that only ships the latter.
        //
        // The clean state gets a tick written inside the shield. The icon font
        // has no "shield with check" code point, so the tick is a stroked Path
        // laid over the glyph — which is also what makes the handwriting
        // animation possible: a Path has a dash offset to animate, a glyph
        // does not.
        _shield = new FontIcon
        {
            Glyph = "\uEA18",
            FontSize = 22,
            Foreground = Palette.Brush("Ok"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // The clean verdict puts the native Accept glyph inside the shield —
        // the same pair Windows Security shows. A filled Fluent glyph, no
        // hand-drawn stroke; the ShowIcon transition handles the settle-in.
        _tick = new FontIcon
        {
            Glyph = "\uE73E",
            FontSize = 12,
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            Foreground = Palette.Brush("Ok"),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        var tickLayer = new Canvas { Width = IconBox, Height = IconBox };
        Canvas.SetLeft(_tick, 14);
        Canvas.SetTop(_tick, 13);
        tickLayer.Children.Add(_tick);

        var safeLayer = new Grid();
        safeLayer.Children.Add(_shield);
        safeLayer.Children.Add(tickLayer);

        _safeBadge = Badge(safeLayer, Tint("Ok", 0x14));
        _threatBadge = Badge("\uE730", Palette.Brush("Bad"), Tint("Bad", 0x14), 22);

        var iconSlot = new Grid
        {
            Width = IconBox,
            Height = IconBox,
            VerticalAlignment = VerticalAlignment.Center,
        };
        iconSlot.Children.Add(_ring);
        iconSlot.Children.Add(_safeBadge);
        iconSlot.Children.Add(_threatBadge);

        // ---- text block ----
        _title = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.Brush("Text"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        _fileName = new TextBlock
        {
            FontSize = 12,
            Foreground = Palette.Brush("Muted"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 5, 0, 0),
        };
        // One brush instance we keep mutating: the progress bar has to animate
        // from the theme colour to red/green when the verdict lands, and a
        // brush swap cannot be tweened.
        _barBrush = new SolidColorBrush(ColorOf("Accent"));
        _bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Foreground = _barBrush,
            Background = Palette.Brush("ToastTrack"),
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(_title);
        text.Children.Add(_fileName);
        text.Children.Add(_bar);

        var body = new Grid { ColumnSpacing = 14 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(iconSlot);
        Grid.SetColumn(text, 1);
        body.Children.Add(text);

        _card = new Border
        {
            Background = CardBrush(),
            BorderBrush = Palette.Brush("Border"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 14, 18, 14),
            Child = body,
        };
        // Native template consumers inside the card (ProgressRing track,
        // any future buttons) follow RequestedTheme, not Palette.Brush —
        // stamp the app's choice like DevicePopupWindow.Configure does.
        _card.RequestedTheme = ShellTheme.Resolve(AppSettings.Theme);
        Content = _card;

        FitCorners();

        EnterScanningState(string.Empty);
    }

    // ===================== state =====================

    /// <summary>One more scan is running. Shows the toast and names the file.</summary>
    public void ShowScan(string fileName)
    {
        _active++;
        CancelDwell();

        // A second download while the first is still being scanned must not
        // re-run the entrance: the window is already where it belongs.
        _slide?.Stop();
        _slide = null;

        EnterScanningState(fileName);
        if (_visible) return;

        _visible = true;
        Present();
        SlideTo(TargetLeft(), SlideInMs, leaving: false);
    }

    public void UpdateProgress(string fileName, double fraction)
    {
        if (_active <= 0) return; // a verdict is on screen; keep it readable
        if (!string.IsNullOrEmpty(fileName)) _fileName.Text = fileName;
        _bar.Value = Math.Clamp(fraction, 0.0, 1.0);
    }

    /// <summary>One scan finished. When the last one does, the ring turns into
    /// a verdict badge and the toast holds it for <see cref="ResultDwell"/>
    /// before sliding away.</summary>
    /// <param name="verdict">"clean", "malware", "error", "unknown", or the two
    /// refusals "region" / "off".</param>
    public void EndScan(string verdict)
    {
        _active = Math.Max(0, _active - 1);
        if (_active > 0) return;

        EnterResultState(verdict);
        StartDwell();
    }

    private void EnterScanningState(string fileName)
    {
        // Re-read the theme and the accent on every run: the shell keeps one
        // toast for the whole session, so a settings change would otherwise
        // leave it painted in the colours it was born with.
        ApplyLook();

        _tick.Visibility = Visibility.Collapsed;
        ShowIcon(_ring);
        _ring.IsActive = true;

        _title.Text = Brand() + Localization.T("Cloud_NotiScanning");
        _fileName.Text = fileName;
        _bar.Value = 0.04;
        _bar.Visibility = Visibility.Visible;

        // While the engine works the bar wears the theme colour; the verdict
        // recolours it, which is what makes red mean "we found something".
        SetBarColor(ColorOf("Accent"));
    }

    private void EnterResultState(string verdict)
    {
        _ring.IsActive = false;
        _bar.Value = 1;
        // The verdict is the icon plus the title; a full-width coloured bar
        // pinned under the text is noise no native notification carries.
        _bar.Visibility = Visibility.Collapsed;

        switch (verdict)
        {
            case "clean":
                ShowIcon(_safeBadge);
                // The tick lives inside the safe badge; the badge's own
                // show/hide covers the shield, but the glyph starts collapsed
                // and only the verdict can reveal it.
                _tick.Visibility = Visibility.Visible;
                TintBar(ColorOf("Ok"));
                _title.Text = Brand() + Localization.T("Toast_Safe");
                break;

            case "malware":
                // Reset first: the unknown branch repaints this same badge grey,
                // and a later real threat must not inherit that.
                _tick.Visibility = Visibility.Collapsed;
                (_threatBadge.Child as FontIcon)!.Foreground = Palette.Brush("Bad");
                _threatBadge.Background = Tint("Bad", 0x22);
                ShowIcon(_threatBadge);
                TintBar(ColorOf("Bad"));
                _title.Text = Brand() + Localization.T("Toast_Threat");
                break;

            // A scan that never started. The region rules or the engine switch
            // stopped it before the file was even locked, so there is no verdict
            // to report — only a reason. Same drained shield as "unknown" so it
            // cannot be mistaken for an accusation, with the reason in the title.
            case "region":
            case "off":
                _tick.Visibility = Visibility.Collapsed;
                ShowIcon(_threatBadge);
                _threatBadge.Background = Tint("Muted", 0x18);
                (_threatBadge.Child as FontIcon)!.Foreground = Palette.Brush("Muted");
                TintBar(ColorOf("Muted"));
                _title.Text = Brand() + Localization.T(
                    verdict == "region" ? "Cloud_RegionBlock" : "Cloud_EngineOff");
                break;

            default:
                // Engine unreachable / hash-only miss: say so, do not accuse.
                // Same shield, drained of colour: the user sees "scanned, no
                // verdict" instead of a red alert for something we never judged.
                _tick.Visibility = Visibility.Collapsed;
                ShowIcon(_threatBadge);
                _threatBadge.Background = Tint("Muted", 0x18);
                (_threatBadge.Child as FontIcon)!.Foreground = Palette.Brush("Muted");
                TintBar(ColorOf("Muted"));
                _title.Text = Brand() + Localization.T("Toast_Unknown");
                break;
        }
    }

    /// <summary>Repaints the whole card from the current theme and accent.</summary>
    private void ApplyLook()
    {
        _card.Background = CardBrush();
        _card.BorderBrush = Palette.Brush("Border");
        _title.Foreground = Palette.Brush("Text");
        _fileName.Foreground = Palette.Brush("Muted");
        _bar.Background = Palette.Brush("ToastTrack");

        _ring.Foreground = Palette.Brush("Accent");
        _ring.Background = Palette.Brush("AccentSoft");

        _shield.Foreground = Palette.Brush("Ok");
        _tick.Foreground = Palette.Brush("Ok");
        _safeBadge.Background = Tint("Ok", 0x14);
    }

    private static string Brand() => "SevenEndpoint · ";

    // ===================== backdrop =====================

    /// <summary>
    /// Puts real acrylic behind the toast. Returns false where the compositor
    /// will not provide it (Windows 10, transparency switched off), because the
    /// card's alpha would then expose the island's black instead of a blur.
    /// </summary>
    private bool TryEnableAcrylic()
    {
        try
        {
            if (!Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
            {
                App.DevLog("toast: acrylic not supported, painting an opaque card");
                return false;
            }

            SystemBackdrop = new DesktopAcrylicBackdrop();
            App.DevLog("toast: acrylic backdrop on");
            return true;
        }
        catch (Exception ex)
        {
            App.DevLog("toast: acrylic failed — " + ex.Message);
            return false;
        }
    }

    /// <summary>The card fill: the translucent Fluent tint over acrylic, the
    /// opaque panel surface otherwise. Re-read on every repaint, so a theme
    /// swap keeps the same rule.</summary>
    private Brush CardBrush() =>
        _acrylic ? Palette.Brush("ToastCard") : Palette.Brush("PanelSolid");

    // ===================== icon transition =====================

    /// <summary>
    /// Swaps the icon slot over: whatever was showing fades out, the new one
    /// fades and scales in. Without this the glyph pops in at full size and the
    /// verdict reads as a glitch rather than a result.
    /// </summary>
    private void ShowIcon(UIElement target)
    {
        _iconStory?.Stop();
        _iconStory = null;

        foreach (var child in new UIElement[] { _ring, _safeBadge, _threatBadge })
        {
            if (ReferenceEquals(child, target)) continue;
            if (child.Visibility != Visibility.Visible) continue;

            // Fade the old icon out in place, then take it out of the layout.
            var fadeOut = new DoubleAnimation
            {
                From = child.Opacity == 0 ? 1 : child.Opacity,
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(120)),
                EnableDependentAnimation = true,
            };
            Storyboard.SetTarget(fadeOut, child);
            Storyboard.SetTargetProperty(fadeOut, "Opacity");

            var bye = new Storyboard();
            bye.Children.Add(fadeOut);
            var victim = child;
            bye.Completed += (s, e) =>
            {
                victim.Visibility = Visibility.Collapsed;
                victim.Opacity = 1;
            };
            bye.Begin();
        }

        target.Visibility = Visibility.Visible;
        target.Opacity = 0;

        var transform = new CompositeTransform
        {
            ScaleX = 0.82,
            ScaleY = 0.82,
            CenterX = IconBox / 2,
            CenterY = IconBox / 2,
        };
        target.RenderTransform = transform;

        var story = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(240));

        var fadeIn = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = duration,
            EasingFunction = ease,
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(fadeIn, target);
        Storyboard.SetTargetProperty(fadeIn, "Opacity");
        story.Children.Add(fadeIn);

        foreach (var axis in new[] { "ScaleX", "ScaleY" })
        {
            var pop = new DoubleAnimation
            {
                From = 0.82,
                To = 1,
                Duration = duration,
                EasingFunction = ease,
                EnableDependentAnimation = true,
            };
            Storyboard.SetTarget(pop, target);
            Storyboard.SetTargetProperty(
                pop, "(UIElement.RenderTransform).(CompositeTransform." + axis + ")");
            story.Children.Add(pop);
        }

        _iconStory = story;
        story.Begin();
    }

    // ===================== bar colour =====================

    private void SetBarColor(Windows.UI.Color color)
    {
        _barTint?.Stop();
        _barTint = null;
        _barBrush.Color = color;
    }

    /// <summary>Eases the bar from the theme colour to the verdict colour, so
    /// the change of meaning is something the eye can follow rather than a
    /// one-frame swap.</summary>
    private void TintBar(Windows.UI.Color target, int durationMs = 320)
    {
        _barTint?.Stop();
        _barTint = null;

        var from = _barBrush.Color;
        if (from.Equals(target)) return;

        var watch = Stopwatch.StartNew();
        var timer = DispatcherQueue.CreateTimer();
        _barTint = timer;
        timer.Interval = TimeSpan.FromMilliseconds(16);
        timer.Tick += (t, e) =>
        {
            var p = Math.Clamp(watch.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);
            var k = 1 - Math.Pow(1 - p, 3);
            _barBrush.Color = Windows.UI.Color.FromArgb(
                Lerp(from.A, target.A, k),
                Lerp(from.R, target.R, k),
                Lerp(from.G, target.G, k),
                Lerp(from.B, target.B, k));

            if (p < 1.0) return;
            t.Stop();
            _barTint = null;
        };
        timer.Start();
    }

    private static byte Lerp(byte from, byte to, double k) =>
        (byte)Math.Round(from + ((to - from) * k));

    // ===================== timing =====================

    private void StartDwell()
    {
        CancelDwell();
        var timer = DispatcherQueue.CreateTimer();
        _dwell = timer;
        timer.Interval = ResultDwell;
        timer.IsRepeating = false;
        timer.Tick += (t, e) =>
        {
            t.Stop();
            _dwell = null;
            if (_active > 0) return; // a new scan took over meanwhile
            SlideTo(OffRight(), SlideOutMs, leaving: true);
        };
        timer.Start();
    }

    private void CancelDwell()
    {
        if (_dwell is null) return;
        _dwell.Stop();
        _dwell = null;
    }

    private void Present()
    {
        // Park it off the right edge *before* showing, so frame one is already
        // in the place the slide starts from.
        _appWindow.Move(new PointInt32(OffRight(), TargetTop()));
        Activate();

        // Re-asserted once the window is actually on screen: a backdrop assigned
        // in the constructor — before the window was ever activated — does not
        // attach, and the card then paints over the island's black instead of a
        // blur. Cheap to set, and idempotent when it already took.
        if (_acrylic)
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }
    }

    /// <summary>
    /// Slides the window itself, because the toast has no inner surface to
    /// animate: the card fills the whole client area, so a translation inside
    /// the window would just clip. Enters with an ease-out from the right edge
    /// and leaves the same way, so the whole life of the toast reads as one
    /// gesture: in and back out to the right.
    /// </summary>
    private void SlideTo(int targetX, int durationMs, bool leaving)
    {
        _slide?.Stop();
        _slide = null;

        var fromX = CurrentLeft();
        var sw = Stopwatch.StartNew();
        var timer = DispatcherQueue.CreateTimer();
        _slide = timer;
        timer.Interval = TimeSpan.FromMilliseconds(10);
        timer.Tick += (t, e) =>
        {
            var p = Math.Clamp(sw.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);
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
        try
        {
            return _appWindow.Position.X;
        }
        catch
        {
            return TargetLeft();
        }
    }

    // ===================== geometry =====================

    private int WidthPx() => (int)Math.Round(WidthDip * GetScale());

    private int HeightPx() => (int)Math.Round(HeightDip * GetScale());

    private RectInt32 WorkArea() =>
        DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;

    private int TargetLeft()
    {
        var area = WorkArea();
        return area.X + area.Width - WidthPx() - MarginPx;
    }

    /// <summary>Fully past the right edge, so the card is invisible there.</summary>
    private int OffRight()
    {
        var area = WorkArea();
        return area.X + area.Width + 8;
    }

    private int TargetTop()
    {
        var area = WorkArea();
        return area.Y + area.Height - HeightPx() - MarginPx;
    }

    private double GetScale()
    {
        try
        {
            return Content.XamlRoot.RasterizationScale;
        }
        catch
        {
            return 1.0; // XamlRoot not ready before first activation
        }
    }

    // ===================== colour =====================

    private static Border Badge(string glyph, Brush foreground,
                                Brush background, double fontSize)
    {
        return Badge(new FontIcon
        {
            Glyph = glyph,
            FontSize = fontSize,
            Foreground = foreground,
        }, background);
    }

    /// <summary>Badge whose content is a composite — the shield plus its tick.</summary>
    private static Border Badge(UIElement child, Brush background)
    {
        return new Border
        {
            Width = IconBox,
            Height = IconBox,
            CornerRadius = new CornerRadius(8),
            Background = background,
            // No outline: a hairline ring around a shield is what made the old
            // badge look like a Metro-era status dot.
            BorderThickness = new Thickness(0),
            Visibility = Visibility.Collapsed,
            Child = child,
        };
    }

    /// <summary>The ARGB of a Theme.xaml brush, for the animated bar tint —
    /// a brush swap cannot be tweened, the colour can.</summary>
    private static Windows.UI.Color ColorOf(string key)
    {
        var c = Microsoft.UI.Colors.Transparent;
        if (Palette.Brush(key) is SolidColorBrush s)
        {
            c = s.Color;
        }
        return c;
    }

    private static SolidColorBrush Solid(Windows.UI.Color c) => new(c);

    /// <summary>A low-alpha plate of a Theme.xaml colour: the verdict badge
    /// backgrounds read as one unit with their glyph, like the stat-card chips.</summary>
    private static SolidColorBrush Tint(string key, byte alpha)
    {
        var c = ColorOf(key);
        return new SolidColorBrush(Windows.UI.Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    // ---- frame stripping, same recipe as the lock screen ----

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>
    /// The card is rounded, but the window it lives in is a plain rectangle and
    /// the XAML island paints its own black background outside the card — so
    /// every corner showed a hard black square behind the soft card. Extending
    /// the DWM frame does not help (the island is opaque regardless); what does
    /// is asking DWM to round the window itself, which means the card has to go
    /// full-bleed and hand its radius over. On Windows 10 the attribute is not
    /// supported, so the card keeps its own radius there.
    /// </summary>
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
            // cosmetic; a square-arsed toast still scans files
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
            // cosmetic; the toast still works with chrome bits left behind
        }
    }
}
