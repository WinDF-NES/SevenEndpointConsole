using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using SevenEndpoint.Console.Services;
using Windows.Graphics;
using WinRT.Interop;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// The full-screen "disabled" screen shown while a lockout is armed: the
/// desktop's own wallpaper, the time at the top, one sentence in the middle, and
/// the recovery action in the corner.
/// <para>
/// It is not an OS lock — the console is a normal desktop app and cannot stop
/// Ctrl+Alt+Del or Task Manager. What it does is make the app itself unusable
/// for the lockout window instead of leaving a dialog someone can click through
/// and keep guessing passwords behind.
/// </para>
/// </summary>
public sealed partial class LockScreenWindow : Window
{
    private readonly AppWindow _appWindow;
    private readonly IntPtr _hwnd;
    private DispatcherTimer? _clock;
    private bool _dismissing;

    public LockScreenWindow()
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        var id = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(id);

        // Named for the task switcher and for UI automation; it never appears in
        // a caption because there is no caption.
        Title = "SevenEndpoint Lock";

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            // No chrome at all: a title bar with a close box would defeat the
            // point of the screen.
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        // The white edge was DWM decoration, not the window itself: Win11 rounds
        // top-level windows and draws a light border that survives a black
        // background on any desktop that is not pure black. Turn both off.
        SquareOff(_hwnd);

        // SetBorderAndTitleBar(false, false) still leaves WS_CAPTION |
        // WS_THICKFRAME bits behind: the client area comes out ~3 px smaller
        // than the window on every side and DWM paints that ring light. Strip
        // the styles by hand so the client area IS the window.
        StripFrame(_hwnd);

        // Alt+F4 and the taskbar's close command both land here.
        _appWindow.Closing += (s, e) =>
        {
            if (!_dismissing) e.Cancel = true;
        };

        PaintWallpaper();
        PaintRecoverBackdrop();
        StartClock();

        Root.Opacity = 0;
        Root.Loaded += (s, e) => FadeRoot(to: 1, ms: 240, onDone: null);

        UnlockButton.Click += (s, e) => UnlockRequested?.Invoke();

        RecoverButton.Click += (s, e) => OpenRecover();
        RecoverDismiss.Click += (s, e) => CloseRecover();
        RecoverRetry.Click += (s, e) => ShowRecoverPick(animated: true);
        // A failure page that only offers "try again" traps anyone holding the
        // wrong stick: they can pick again, fail again, forever. Back leaves the
        // overlay and hands the screen back to the lockout.
        RecoverBack.Click += (s, e) => CloseRecover();
        RecoverGo.Click += (s, e) => FinishRecover();

        // Preview, not KeyDown: the password box used to see the key first and
        // swallow Esc before the overlay could act on it.
        Root.PreviewKeyDown += OnRecoverKey;

        Closed += (s, e) =>
        {
            _clock?.Stop();
            _clock = null;
        };
    }

    /// <summary>Raised by the low-emphasis "unlock as administrator" action on a
    /// scheduled window. The host owns the verification so the screen itself
    /// never touches the access-control state.</summary>
    public event Action? UnlockRequested;

    /// <summary>Raised when the round arrow on the success page is pressed (or
    /// the watchdog closes the page): the host tears the whole screen down.</summary>
    public event Action? RecoverFinished;

    /// <summary>The success page closes itself after a while — but the timer
    /// must not outlive the dismissal: a forward-click leaves the screen, and
    /// the next lock screen of the same session must not be torn down by the
    /// previous one's leftovers.</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _recoverWatchdog;

    private void StopRecoverWatchdog()
    {
        _recoverWatchdog?.Stop();
        _recoverWatchdog = null;
    }

    /// <summary>Leaves for good: the lockout is lifted, the overlay has shown its
    /// verdict, and the screen is the host's to tear down. The keyboard gate is
    /// closed here rather than in the host, because a success page that closes
    /// itself on the watchdog would otherwise leave the gate open behind it.</summary>
    private void FinishRecover()
    {
        StopRecoverWatchdog();
        StopDriveWatch();
        try { KeyboardBlock.AllowWindow(_hwnd, false); } catch { }
        try { LockScreenFortress.AllowWindow(_hwnd, false); } catch { }
        RecoverFinished?.Invoke();
    }

    /// <summary>Watches the ports while the picker is up. Plugging the stick in
    /// after the page opened used to change nothing on screen — the list was
    /// built once and never again, so the honest reading was "it did not
    /// notice". The signature is the drive letters and labels; anything else
    /// (free space, a key appearing on a stick that was already in) is caught
    /// by the keyed/unkeyed verdict, which is part of the row text.</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _driveWatch;
    private string _driveSignature = "";
    private List<Button> _driveRows = new();

    /// <summary>Which page of the overlay is up, tracked rather than read back:
    /// three collapsed StackPanels cannot tell "success" from "failure".</summary>
    private bool _recoverSucceeded;

    private static string Signature(IReadOnlyList<AccessControl.UsbDrive> drives)
    {
        var parts = new List<string>(drives.Count);
        foreach (var drive in drives)
        {
            parts.Add(drive.Root.TrimEnd('\\', '/') + "|" + drive.Label);
        }
        return string.Join(";", parts);
    }

    private void StartDriveWatch()
    {
        if (_driveWatch is not null) return;
        var queue = Root.DispatcherQueue;
        if (queue is null) return;
        _driveWatch = queue.CreateTimer();
        _driveWatch.Interval = TimeSpan.FromSeconds(1);
        _driveWatch.Tick += (s, e) =>
        {
            if (RecoverPickPage.Visibility != Visibility.Visible)
            {
                StopDriveWatch();
                return;
            }
            string now;
            try { now = Signature(AccessControl.RemovableDrives()); }
            catch { return; }
            // Rebuilding throws the rows away, so it only happens when the set
            // of drives actually changed — a rebuild every second would fight
            // the cursor and the keyboard for the same focus.
            if (now == _driveSignature) return;
            ShowRecoverPick(animated: false);
        };
        _driveWatch.Start();
    }

    private void StopDriveWatch()
    {
        _driveWatch?.Stop();
        _driveWatch = null;
    }

    /// <summary>Keyboard on the overlay: Esc always means "back out", and the
    /// arrows walk the drive list. Enter is left alone — it activates whatever
    /// button has focus, which is exactly right once a page lands on one.</summary>
    private void OnRecoverKey(object sender, KeyRoutedEventArgs e)
    {
        if (RecoverOverlay.Visibility != Visibility.Visible) return;

        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            // The busy page is a promise being kept; it is five seconds, and
            // letting it be cancelled would leave the drive half-read.
            if (RecoverBusyPage.Visibility == Visibility.Visible) { e.Handled = true; return; }
            e.Handled = true;
            if (_recoverSucceeded) FinishRecover();
            else CloseRecover();
            return;
        }

        if (RecoverPickPage.Visibility != Visibility.Visible) return;
        if (e.Key != Windows.System.VirtualKey.Up && e.Key != Windows.System.VirtualKey.Down
            && e.Key != Windows.System.VirtualKey.Left && e.Key != Windows.System.VirtualKey.Right)
        {
            return;
        }

        var order = new List<Control>(_driveRows);
        order.Add(RecoverDismiss);
        var current = FocusManager.GetFocusedElement(Root.XamlRoot) as Control;
        var at = current is null ? -1 : order.IndexOf(current);
        var step = e.Key == Windows.System.VirtualKey.Down || e.Key == Windows.System.VirtualKey.Right ? 1 : -1;
        var next = at < 0 ? 0 : (at + step + order.Count) % order.Count;
        e.Handled = true;
        if (order.Count > 0) order[next].Focus(FocusState.Programmatic);
    }

    /// <summary>True while the recovery overlay covers the screen. The host must
    /// not auto-dismiss the lockout underneath it: the success page is shown
    /// *after* the lockout is already lifted, and a refresh tick would close it
    /// before the user ever saw "Windows is ready".</summary>
    public bool RecoverOverlayOpen => RecoverOverlay.Visibility == Visibility.Visible;

    // ===================== wallpaper + clock =====================

    /// <summary>
    /// Puts the user's own wallpaper behind the screen. The image is read from
    /// the path Windows reports rather than from the lock-screen API, which
    /// needs a package identity this build does not have.
    /// </summary>
    private void PaintWallpaper()
    {
        var path = DesktopWallpaper();
        if (!string.IsNullOrEmpty(path))
        {
            try
            {
                WallpaperImage.Source = new BitmapImage(new Uri(path!));
                return;
            }
            catch (Exception ex)
            {
                App.DevLog("lock screen: wallpaper unreadable: " + ex.Message);
            }
        }

        // No wallpaper to borrow: the screen still has to look deliberate.
        Root.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0),
            EndPoint = new Windows.Foundation.Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0x1C, 0x1C, 0x1E), Offset = 0 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0x08, 0x08, 0x0A), Offset = 1 },
            },
        };
    }

    private static string? DesktopWallpaper()
    {
        try
        {
            var buffer = new StringBuilder(1024);
            if (SystemParametersInfo(SpiGetDeskWallpaper, buffer.Capacity, buffer, 0)
                && buffer.Length > 0)
            {
                return buffer.ToString();
            }
        }
        catch (Exception ex)
        {
            App.DevLog("lock screen: SPI_GETDESKWALLPAPER failed: " + ex.Message);
        }
        return null;
    }

    /// <summary>The clock is the point of a lock screen: it has to be the time
    /// of this second, not of the moment the screen appeared.</summary>
    private void StartClock()
    {
        UpdateClock();
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (s, e) => UpdateClock();
        _clock.Start();
    }

    /// <summary>
    /// The app's own language, not the system's: someone reading a Japanese
    /// console should not get an English clock above it. Falls back to the
    /// current culture when the saved id is not one .NET knows.
    /// </summary>
    private static System.Globalization.CultureInfo ClockCulture()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(AppSettings.LanguageId))
            {
                return System.Globalization.CultureInfo.GetCultureInfo(AppSettings.LanguageId);
            }
        }
        catch
        {
            // unknown id: the system culture is still a readable clock
        }
        return System.Globalization.CultureInfo.CurrentCulture;
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        try
        {
            var culture = ClockCulture();
            // A colon between the digits, whatever separator the culture uses:
            // every lock screen from Cupertino to Redmond writes 9:41, and "17.12"
            // reads like a version number.
            var time = now.ToString("t", culture);
            var separator = culture.DateTimeFormat.TimeSeparator;
            if (!string.IsNullOrEmpty(separator)) time = time.Replace(separator, ":");
            ClockText.Text = time;
            DateText.Text = now.ToString("dddd", culture) + ", " + now.ToString("M", culture);
        }
        catch
        {
            ClockText.Text = now.ToString("HH:mm");
            DateText.Text = now.ToString("yyyy-MM-dd");
        }
    }

    // ===================== recovery overlay =====================

    /// <summary>
    /// The blurred backdrop: a decode-tiny copy of the same wallpaper. Stretching
    /// a 24 px decode back over the screen is a depth-of-field blur for free —
    /// no composition effect, no Win2D, and it still reads unmistakably as the
    /// user's own desktop.
    /// </summary>
    private void PaintRecoverBackdrop()
    {
        var path = DesktopWallpaper();
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            // DecodePixelWidth must be set before the source: the tiny decode
            // stretched back over the screen is the blur.
            RecoverBlur.Source = new BitmapImage
            {
                DecodePixelWidth = 24,
                UriSource = new Uri(path!),
            };
        }
        catch (Exception ex)
        {
            App.DevLog("lock screen: recovery backdrop unreadable: " + ex.Message);
        }
    }

    /// <summary>The lock screen's own type sits underneath the overlay. Even
    /// behind a 94% veil a 72 px clock and a 34 px headline ghost through the
    /// page on top, and a doubled "你的 Windows PC 已停用" behind a paragraph of
    /// explanation reads as a rendering glitch rather than a backdrop. Hide the
    /// type; keep the wallpaper.</summary>
    private void SetLockTextVisible(bool visible)
    {
        var opacity = visible ? 1d : 0d;
        LockClock.Opacity = opacity;
        LockMessage.Opacity = opacity;
        RecoverButton.Opacity = opacity;
        FooterText.Opacity = opacity;
        // Transparency alone leaves them in the tab order: Tab would walk into
        // a button nobody can see and Enter would press it.
        UnlockButton.IsTabStop = visible;
        RecoverButton.IsTabStop = visible;
    }

    /// <summary>Opens the overlay on the picker page, with the slide-and-fade
    /// entrance the rest of the flow answers to.</summary>
    public void OpenRecover()
    {
        StopRecoverWatchdog();
        RecoverPickTitle.Text = AuthStrings.T("RecoveryPickTitle");
        RecoverPickHint.Text = AuthStrings.T("RecoveryPickHint");
        RecoverDismiss.Content = AuthStrings.T("RecoveryBack");
        RecoverBusyTitle.Text = AuthStrings.T("RecoveryUnlockingTitle");
        RecoverBusyBody.Text = AuthStrings.T("RecoveryUnlockingBody");
        RecoverRetry.Content = AuthStrings.T("RecoveryRetryPick");
        RecoverBack.Content = AuthStrings.T("RecoveryBack");
        AutomationProperties.SetName(RecoverRetry, AuthStrings.T("RecoveryRetryPick"));
        AutomationProperties.SetName(RecoverBack, AuthStrings.T("RecoveryBack"));

        // Every colour on this screen comes from the accent the user picked.
        // It used to be painted from a green written into this file, so a
        // console set to purple recovered itself in somebody else's green.
        RecoverBadge.Background = AccentBrush(0x24);
        RecoverBadge.BorderBrush = AccentBrush(0x59);
        RecoverBadge.BorderThickness = new Thickness(1);
        RecoverBadgeIcon.Foreground = AccentBrush(0xFF, light: 0.35);
        RecoverRing.Foreground = AccentBrush(0xFF);

        SetLockTextVisible(false);
        RecoverOverlay.Visibility = Visibility.Visible;
        // The low-level hook swallows every key while the lockout is up. This
        // window registers as a typing window for as long as the overlay is
        // open, so Esc and the arrows work: Win and the Alt+Tab family stay
        // swallowed even then, and the screen has no text field to type into.
        try { KeyboardBlock.AllowWindow(_hwnd, true); } catch { }
        try { LockScreenFortress.AllowWindow(_hwnd, true); } catch { }
        ShowRecoverPick(animated: true);

        // The whole overlay rises into place: backdrop fades, content slides up.
        FadeRecover(RecoverOverlay, to: 1, ms: 260);
        ShiftRecover(from: 34, to: 0, ms: 300);
    }

    /// <summary>The accent the user actually chose, read from settings rather
    /// than from a resource: this window is a separate window and resolves
    /// theme dictionaries against the system theme, not the app's.</summary>
    private static Windows.UI.Color Accent()
    {
        try { return AccentPalette.Parse(AppSettings.Accent); }
        catch { return Windows.UI.Color.FromArgb(255, 0x1C, 0xAF, 0x52); }
    }

    /// <summary>The accent lightened toward white. On a near-black backdrop the
    /// raw accent is too dark to read as text — the same reason Fluent has a
    /// separate "accent text" brush for dark surfaces.</summary>
    private static Windows.UI.Color AccentLight(double amount)
    {
        var c = Accent();
        byte Mix(byte v) => (byte)Math.Min(255, v + (255 - v) * amount);
        return Windows.UI.Color.FromArgb(255, Mix(c.R), Mix(c.G), Mix(c.B));
    }

    private static SolidColorBrush AccentBrush(byte alpha, double light = 0)
    {
        var c = light > 0 ? AccentLight(light) : Accent();
        return new SolidColorBrush(Windows.UI.Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    private static SolidColorBrush White(byte alpha) =>
        new(Windows.UI.Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF));

    /// <summary>Closes the overlay without touching the lockout: back to the
    /// plain disabled screen, with the reverse transition.</summary>
    private void CloseRecover()
    {
        StopRecoverWatchdog();
        StopDriveWatch();
        // The gate closes with the overlay: a lock screen that answers to the
        // keyboard while its recovery page is gone is a screen that is not
        // disabled any more.
        try { KeyboardBlock.AllowWindow(_hwnd, false); } catch { }
        try { LockScreenFortress.AllowWindow(_hwnd, false); } catch { }
        ShiftRecover(from: 0, to: 26, ms: 220);
        FadeRecover(RecoverOverlay, to: 0, ms: 220, onDone: () =>
        {
            RecoverOverlay.Visibility = Visibility.Collapsed;
            RecoverOverlay.Opacity = 1;
            // Restored only once the overlay is fully gone: fading the type back
            // in underneath a still-visible page would flash it through.
            SetLockTextVisible(true);
            // Focus goes back where the trip started, so the keyboard is not
            // dropped on the root element after leaving the overlay.
            RecoverButton.Focus(FocusState.Programmatic);
        });
    }

    private void ShowRecoverPick(bool animated)
    {
        RecoverDriveList.Children.Clear();
        var rows = new List<Button>();
        Button? firstKeyed = null;
        var drives = AccessControl.RemovableDrives();
        _driveSignature = Signature(drives);
        if (drives.Count == 0)
        {
            RecoverPickState.Text = AuthStrings.T("RecoveryNoDrive");
            RecoverPickState.Visibility = Visibility.Visible;
        }
        else
        {
            RecoverPickState.Visibility = Visibility.Collapsed;

            // Scan every stick before drawing any of them: the one that opens
            // this machine goes first. With three drives in a hub the answer
            // used to be whichever row the filesystem happened to list first,
            // and the user had to press each one to find out.
            var scanned = new List<(AccessControl.UsbDrive Drive, AccessControl.RecoveryKeyKind Kind)>(drives.Count);
            foreach (var drive in drives)
            {
                // Ask the stick before the user picks it. Every removable drive
                // is listed — a key can only be found by scanning it — but a
                // drive with no key on it is not a recovery drive, and saying so
                // up front is the difference between "wrong stick, try the other
                // one" and "restore is broken". A key made on another PC is its
                // own answer: it is a real key, just not this machine's.
                var found = AccessControl.RecoveryKeyKind.None;
                try { found = AccessControl.RecoveryKeyOn(drive.Root); }
                catch { }
                scanned.Add((drive, found));
            }

            // Stable partition, not a sort: among equals the system order stays.
            var ordered = new List<(AccessControl.UsbDrive Drive, AccessControl.RecoveryKeyKind Kind)>(scanned.Count);
            foreach (var item in scanned)
            {
                if (item.Kind == AccessControl.RecoveryKeyKind.Current) ordered.Add(item);
            }
            foreach (var item in scanned)
            {
                if (item.Kind != AccessControl.RecoveryKeyKind.Current) ordered.Add(item);
            }

            foreach (var (drive, kind) in ordered)
            {
                var label = string.IsNullOrWhiteSpace(drive.Label)
                    ? AuthStrings.T("RecoveryRemovable")
                    : drive.Label;
                var letter = drive.Root.TrimEnd('\\', '/');
                // "C:" on the headline, the whole path underneath — a bare path
                // inline used to swallow the width and wrap the verdict away.
                var letterShort = letter.Length >= 2 && letter[1] == ':'
                    ? letter.Substring(0, 2)
                    : letter;

                var hasKey = kind == AccessControl.RecoveryKeyKind.Current;

                // A row, not a centred caption. Left-aligned: a badge with the
                // drive letter, the name with its verdict, the path and the free
                // space underneath, and a chevron on the right. The old version
                // was two centred lines inside a border, which read as a
                // button-shaped label rather than as something to choose from a
                // list of several.
                var badge = new Border
                {
                    Width = 36,
                    Height = 36,
                    CornerRadius = new CornerRadius(10),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = hasKey ? AccentBrush(0x21) : White(0x1A),
                    // Only the keyed row gets a stroke, and it is the accent:
                    // a hairline whose only job is decoration turns into a
                    // ragged edge at 125% scaling, because a half-transparent
                    // white line lands between device pixels.
                    BorderThickness = hasKey ? new Thickness(1) : new Thickness(0),
                    BorderBrush = hasKey ? AccentBrush(0x66) : null,
                    Child = new TextBlock
                    {
                        Text = letterShort,
                        FontSize = 12.5,
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = hasKey ? AccentBrush(0xFF, light: 0.3) : White(0xB3),
                    },
                };

                // Three ways a stick can carry our key, and they are not the
                // same answer: made here, made for another PC, or made by a
                // build whose format could be forged by anyone. "No key" is
                // only the fourth case, and it is the one that sends the owner
                // looking for the wrong stick.
                var verdict = AuthStrings.T(kind switch
                {
                    AccessControl.RecoveryKeyKind.Current => "RecoveryHasKey",
                    AccessControl.RecoveryKeyKind.Foreign => "RecoveryForeignKey",
                    AccessControl.RecoveryKeyKind.Legacy => "RecoveryLegacyKey",
                    _ => "RecoveryNoKey",
                });
                var name = new TextBlock { FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
                name.Inlines.Add(new Run { Text = label, Foreground = White(0xE6) });
                name.Inlines.Add(new Run { Text = "   ·   ", Foreground = White(0x4D) });
                name.Inlines.Add(new Run
                {
                    Text = verdict,
                    // Accent for a key that opens this PC, amber for one that
                    // is ours but elsewhere, grey for a format that is gone:
                    // colour is the difference between "wrong stick" and
                    // "that stick will never work again".
                    Foreground = hasKey
                        ? AccentBrush(0xFF, light: 0.3)
                        : kind == AccessControl.RecoveryKeyKind.Legacy
                            ? White(0x8C)
                            : new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF0, 0xB0, 0x60)),
                });

                var sub = new TextBlock
                {
                    Text = drive.CapacityLine,
                    FontSize = 11.5,
                    Foreground = White(0x73),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 0),
                };

                var text = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(name);
                text.Children.Add(sub);

                var chevron = new FontIcon
                {
                    Glyph = "\uE76C",
                    FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = hasKey ? AccentBrush(0xB3, light: 0.2) : White(0x40),
                };

                var content = new Grid { ColumnSpacing = 12 };
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(badge, 0);
                Grid.SetColumn(text, 1);
                Grid.SetColumn(chevron, 2);
                content.Children.Add(badge);
                content.Children.Add(text);
                content.Children.Add(chevron);

                // Platform WinUI 3 button: the page-level ButtonBackground*
                // resource overrides tint it for the dark veil, and the badge
                // inside Content already tells a keyed stick from a plain one,
                // so the button itself needs no hand-painted fill or radius.
                var row = new Button
                {
                    Content = content,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(12, 10, 12, 10),
                };
                // Name stays flat text so UIA (and the tests) still see one row,
                // and carries the full path: the visible headline only has the
                // drive letter, and two sticks can share a label.
                AutomationProperties.SetName(row, $"{label}  ({letter})   ·   {verdict}");
                var root = drive.Root;
                var picked = kind;
                row.Click += (s, e) => PickRecoverDrive(root, picked);
                RecoverDriveList.Children.Add(row);
                rows.Add(row);
                if (hasKey && firstKeyed is null) firstKeyed = row;
            }
        }

        ShowRecoverPage(RecoverPickPage, animated);
        _driveRows = rows;

        // Keyboard users land on the drive that can actually open the machine;
        // with no key anywhere, on the way out. A page opens with no focus at
        // all otherwise, and Tab starts at the hidden lock screen behind it.
        var landing = firstKeyed ?? (rows.Count > 0 ? rows[0] : (Control)RecoverDismiss);
        landing.Focus(FocusState.Programmatic);
        // Asked twice on purpose: the focus set from inside the click that
        // opened this page loses to the layout pass that follows it, because
        // the button that was clicked has just stopped being a tab stop. The
        // second ask runs after that pass and wins.
        Root.DispatcherQueue?.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => UiSafe.Run("LockScreenWindow:671", () =>
            {
                if (RecoverPickPage.Visibility == Visibility.Visible)
                {
                    landing.Focus(FocusState.Programmatic);
                }
            }));
        StartDriveWatch();
    }

    /// <summary>The five-second pause. The check itself is a couple of file
    /// reads and finishes instantly; showing the verdict at once would make the
    /// page flicker past unreadably, so the "unlocking" step holds for its full
    /// five seconds no matter how fast the drive answered.</summary>
    private async void PickRecoverDrive(string root, AccessControl.RecoveryKeyKind kind)
    {
        // async void reached straight from a button: an exception here would be
        // routed to the global handler and end the process mid-recovery.
        try
        {
            await PickRecoverDriveAsync(root, kind);
        }
        catch (Exception ex)
        {
            App.DevLog("recovery pick failed: " + ex);
            ShowRecoverFailure(kind);
        }
    }

    private async Task PickRecoverDriveAsync(string root, AccessControl.RecoveryKeyKind kind)
    {
        // The picker already scanned this drive and said what is (or is not) on
        // it. Running the five-second "unlocking" theatre anyway would dress a
        // known-wrong answer up as work, then land on the same failure.
        if (kind != AccessControl.RecoveryKeyKind.Current)
        {
            ShowRecoverFailure(kind);
            return;
        }

        ShowRecoverPage(RecoverBusyPage, animated: true);

        var found = false;
        try
        {
            found = await Task.Run(() => AccessControl.HasRecoveryMarker(root));
        }
        catch
        {
            // an unreadable stick is not a recovery key
        }

        // The busy step is the promise: five whole seconds, even on the fastest
        // drive, so the pause always reads as deliberate work.
        await Task.Delay(RecoverBusyMillis);

        if (found) ShowRecoverSuccess();
        else ShowRecoverFailure();
    }

    private void ShowRecoverSuccess()
    {
        try
        {
            AccessControl.ForceRelease();
            QuietHours.Snooze();
        }
        catch (Exception ex)
        {
            App.DevLog("recovery release failed: " + ex.Message);
        }
        App.DevLog("released by recovery key");

        // The lockout is lifted, but the screen stays: the verdict page is the
        // payoff, and a refresh tick would tear it down the second the
        // countdown hit zero if the host did not hold off (RecoverOverlayOpen).
        // The drawn tick replaces the font glyph: bigger, and it writes itself.
        RecoverResultIcon.Visibility = Visibility.Collapsed;
        RecoverCheck.Visibility = Visibility.Visible;
        PlayCheckWrite();
        RecoverResultTitle.Text = AuthStrings.T("RecoverySuccessTitle");
        // Screen readers get the verdict, not "graphic"; tests get a stable hook
        // that tells the tick apart from the error badge.
        AutomationProperties.SetName(RecoverCheck, AuthStrings.T("RecoverySuccessTitle"));
        RecoverResultBody.Visibility = Visibility.Collapsed;
        RecoverGo.Visibility = Visibility.Visible;
        RecoverRetry.Visibility = Visibility.Collapsed;
        RecoverBack.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(RecoverGo, AuthStrings.T("RecoverySuccessTitle"));
        _recoverSucceeded = true;
        ShowRecoverPage(RecoverResultPage, animated: true);
        // The arrow is the only way forward; Enter should press it, not hunt
        // for it.
        RecoverGo.Focus(FocusState.Programmatic);

        // A success page nobody dismisses must not pin the machine forever.
        StopRecoverWatchdog();
        _recoverWatchdog = Root.DispatcherQueue.CreateTimer();
        _recoverWatchdog.Interval = TimeSpan.FromSeconds(RecoverSuccessAutoCloseSeconds);
        _recoverWatchdog.IsRepeating = false;
        _recoverWatchdog.Tick += (s, e) => FinishRecover();
        _recoverWatchdog.Start();
    }

    /// <summary>The tick writes itself in: the stroke is dashed one whole path
    /// long, so running the dash offset to zero reveals it from the short leg
    /// down to the long one. Built in code, not as a Storyboard resource — a
    /// <c>(Shape.StrokeDashOffset)</c> target property fails to resolve there,
    /// and the exception lands halfway through the success page, leaving the
    /// forward button never shown.
    /// <para>
    /// The offset is reset to zero first: if the animation is refused at
    /// runtime the tick still shows complete rather than as a dot.
    /// </para></summary>
    private void PlayCheckWrite()
    {
        RecoverCheck.StrokeDashOffset = 0;
        try
        {
            var anim = new DoubleAnimation
            {
                From = CheckDashUnits,
                To = 0,
                BeginTime = TimeSpan.FromMilliseconds(150),
                Duration = new Duration(TimeSpan.FromMilliseconds(550)),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(anim, RecoverCheck);
            Storyboard.SetTargetProperty(anim, "StrokeDashOffset");
            var board = new Storyboard();
            board.Children.Add(anim);
            board.Begin();
        }
        catch (Exception ex)
        {
            App.DevLog("tick write animation unavailable: " + ex.Message);
        }
    }

    private void ShowRecoverFailure(AccessControl.RecoveryKeyKind kind = AccessControl.RecoveryKeyKind.None)
    {
        // An error badge, not the tick. Sharing the success glyph made a failed
        // recovery look like a finished one with a strange colour.
        RecoverCheck.Visibility = Visibility.Collapsed;
        RecoverResultIcon.Glyph = "\uE783";  // Error badge
        RecoverResultIcon.Foreground =
            new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x50, 0x3A));
        RecoverResultIcon.Visibility = Visibility.Visible;
        RecoverResultTitle.Text = AuthStrings.T("RecoveryFailTitle");
        AutomationProperties.SetName(RecoverResultIcon, AuthStrings.T("RecoveryFailTitle"));
        // One title ("this did not work"), three reasons. The reason is the
        // whole value of the page: "wrong stick" and "that key is from a
        // format that could be forged" call for completely different next
        // steps, and one of them cannot be fixed by looking harder.
        RecoverResultBody.Text = AuthStrings.T(kind switch
        {
            AccessControl.RecoveryKeyKind.Foreign => "RecoveryFailForeign",
            AccessControl.RecoveryKeyKind.Legacy => "RecoveryFailLegacy",
            _ => "RecoveryFailBody",
        });
        RecoverResultBody.Visibility = Visibility.Visible;
        RecoverGo.Visibility = Visibility.Collapsed;
        RecoverRetry.Visibility = Visibility.Visible;
        RecoverBack.Visibility = Visibility.Visible;
        AutomationProperties.SetName(RecoverRetry, AuthStrings.T("RecoveryRetryPick"));
        AutomationProperties.SetName(RecoverBack, AuthStrings.T("RecoveryBack"));
        _recoverSucceeded = false;
        ShowRecoverPage(RecoverResultPage, animated: true);
        // "Try another drive" is the action that can still succeed; it gets the
        // focus, and therefore the Enter key.
        RecoverRetry.Focus(FocusState.Programmatic);
    }

    private void ShowRecoverPage(FrameworkElement page, bool animated)
    {
        RecoverPickPage.Visibility = page == RecoverPickPage ? Visibility.Visible : Visibility.Collapsed;
        RecoverBusyPage.Visibility = page == RecoverBusyPage ? Visibility.Visible : Visibility.Collapsed;
        RecoverResultPage.Visibility = page == RecoverResultPage ? Visibility.Visible : Visibility.Collapsed;
        // Polling the ports on a page that does not list them is a file scan a
        // second for nothing.
        if (page != RecoverPickPage) StopDriveWatch();
        if (animated)
        {
            page.Opacity = 0;
            FadeRecover(page, to: 1, ms: 240);
        }
    }

    private static void FadeRecover(UIElement target, double to, int ms, Action? onDone = null)
    {
        try
        {
            var animation = new DoubleAnimation
            {
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, "Opacity");
            var board = new Storyboard();
            board.Children.Add(animation);
            if (onDone is not null) board.Completed += (s, e) => onDone();
            board.Begin();
        }
        catch
        {
            target.Opacity = to;
            onDone?.Invoke();
        }
    }

    private void ShiftRecover(int from, int to, int ms)
    {
        try
        {
            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(animation, RecoverShift);
            Storyboard.SetTargetProperty(animation, "Y");
            var board = new Storyboard();
            board.Children.Add(animation);
            board.Begin();
        }
        catch
        {
            RecoverShift.Y = to;
        }
    }

    /// <summary>How long the "unlocking" step holds, in milliseconds — the page
    /// must be readable, so the pause is honoured even when the check is
    /// instant.</summary>
    private const int RecoverBusyMillis = 5000;

    /// <summary>Length of the tick path in dash units: 76.4 px of path at a
    /// 7 px stroke thickness. Kept in step with the Data and StrokeThickness in
    /// LockScreenWindow.xaml.</summary>
    private const double CheckDashUnits = 10.9;

    /// <summary>The success page closes itself after this many seconds: a
    /// verdict nobody dismisses must not pin the screen forever.</summary>
    private const int RecoverSuccessAutoCloseSeconds = 12;

    // ===================== text =====================

    /// <summary>Refreshes the lines of text. Called once per second by the host,
    /// so the countdown is a live value and not a snapshot.
    /// <paramref name="progress"/> is the remaining fraction, 0..1;
    /// <paramref name="canUnlock"/> shows the administrator way out, which only
    /// a scheduled window offers.</summary>
    public void SetText(string title, string body, string retry, string footer,
                        double progress, bool canUnlock)
    {
        TitleText.Text = title;
        BodyText.Text = body;
        RetryText.Text = retry;
        FooterText.Text = footer;
        Progress.Value = progress is >= 0 and <= 1 ? progress : 1;

        // No countdown line means no bar either: the permanent disable has no
        // deadline to show, and a hairline stuck at full reads as a leftover,
        // not as information. Re-decided every tick so a screen that moves
        // between a scheduled window and a countdown stays honest.
        var hasCountdown = !string.IsNullOrEmpty(retry);
        RetryText.Visibility = hasCountdown ? Visibility.Visible : Visibility.Collapsed;
        Progress.Visibility = hasCountdown ? Visibility.Visible : Visibility.Collapsed;

        // An empty body means the headline says everything (permanent disable):
        // the TextBlock has to go with it, or its 20 px line height still holds
        // a gap open under the title.
        BodyText.Visibility = string.IsNullOrEmpty(body) ? Visibility.Collapsed : Visibility.Visible;

        // Re-set every tick, not once: the first paint can happen before the
        // saved language has been applied, and a label frozen at that moment
        // would stay in the fallback language for the whole lockout.
        var recover = AuthStrings.T("LockRecover");
        if (!string.Equals(RecoverButton.Content as string, recover, StringComparison.Ordinal))
        {
            RecoverButton.Content = recover;
            AutomationProperties.SetName(RecoverButton, recover);
        }

        if (canUnlock)
        {
            var label = AuthStrings.T("LockAdminUnlock");
            if (!string.Equals(UnlockButton.Content as string, label, StringComparison.Ordinal))
            {
                UnlockButton.Content = label;
                AutomationProperties.SetName(UnlockButton, label);
            }
            UnlockButton.Visibility = Visibility.Visible;
        }
        else
        {
            UnlockButton.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Puts the desktop out of the picture for a permanent disable:
    /// the wallpaper drops to a whisper and a second, near-opaque veil goes on
    /// top of the gradient one. A five-minute lockout keeps the user's own
    /// desktop visible on purpose — this is the state that has to look different
    /// from it.</summary>
    public void SetDimmed(bool dimmed)
    {
        if (_dimmed == dimmed) return;
        _dimmed = dimmed;
        try
        {
            WallpaperImage.Opacity = dimmed ? 0.10 : 1;
            PermanentVeil.Visibility = dimmed ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            App.DevLog("lock screen dim failed: " + ex.Message);
        }
    }

    private bool _dimmed;

    public void Dismiss()
    {
        _dismissing = true;
        _clock?.Stop();
        _clock = null;
        // Fade out, then close — but never let a failed animation leave the
        // screen up: a fallback timer closes for real shortly after.
        try
        {
            var fallback = Root.DispatcherQueue.CreateTimer();
            fallback.Interval = TimeSpan.FromMilliseconds(450);
            fallback.IsRepeating = false;
            fallback.Tick += (s, e) => TryClose();
            fallback.Start();
            FadeRoot(to: 0, ms: 160, onDone: TryClose);
        }
        catch
        {
            TryClose();
        }
    }

    private void TryClose()
    {
        try
        {
            Close();
        }
        catch
        {
            // already gone
        }
    }

    // ===================== animation + frame =====================

    private void FadeRoot(double to, int ms, Action? onDone)
    {
        try
        {
            var animation = new DoubleAnimation
            {
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                EasingFunction = new QuadraticEase
                {
                    EasingMode = EasingMode.EaseOut,
                },
            };
            Storyboard.SetTarget(animation, Root);
            Storyboard.SetTargetProperty(animation, "Opacity");
            var board = new Storyboard();
            board.Children.Add(animation);
            if (onDone is not null) board.Completed += (s, e) => onDone();
            board.Begin();
        }
        catch
        {
            // An animation that cannot start must not leave the screen
            // invisible or unclosable: snap to the end state.
            Root.Opacity = to;
            onDone?.Invoke();
        }
    }

    private static void SquareOff(IntPtr hwnd)
    {
        try
        {
            var square = 1; // DWMWCP_DONOTROUND
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref square, sizeof(int));

            var noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref noBorder, sizeof(int));
        }
        catch (Exception ex)
        {
            App.DevLog("lock window: could not square off: " + ex.Message);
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
        catch (Exception ex)
        {
            App.DevLog("lock window: could not strip frame: " + ex.Message);
        }
    }

    /// <summary>Covers exactly one display; the host creates one per monitor.</summary>
    public void PlaceOn(RectInt32 bounds)
    {
        try
        {
            _appWindow.MoveAndResize(bounds);
        }
        catch (Exception ex)
        {
            App.DevLog("lock screen placement failed: " + ex.Message);
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfo(int action, int param, StringBuilder buffer, int winIni);

    private const int SpiGetDeskWallpaper = 0x0073;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
}
