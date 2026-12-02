using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// Verification in its own top-level window instead of a ContentDialog.
/// <para>
/// Two reasons. A dialog is owned by the page that opened it, so it can be
/// buried by the page it is guarding, and — worse — the disabled screen cannot
/// show one at all without competing with the window that covers everything.
/// A separate always-on-top window has neither problem: it is reachable from the
/// console and from the lockout screen with the same code.
/// </para>
/// <para>
/// The password box is deliberately hostile to the clipboard. Dots in a
/// PasswordBox are a promise that the secret stays in the box, and copy/paste is
/// the one path that breaks it in both directions.
/// </para>
/// </summary>
public sealed partial class AuthWindow : Window
{
    private static readonly List<AuthWindow> Live = new();

    /// <summary>
    /// True while a verification window is up. The disabled screen reads this:
    /// it pulls the foreground to itself every second to stay on top, and doing
    /// that while someone is typing would take the focus out of the password
    /// box once a second.
    /// </summary>
    public static bool IsOpen => Live.Count > 0;

    private readonly AuthLevel _level;
    private readonly List<AuthMethod> _methods;
    private readonly TaskCompletionSource<AuthOutcome> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private AppWindow? _appWindow;
    private DispatcherTimer? _poll;
    private PasswordBox? _password;
    private TextBlock? _usbStatus;
    private Controls.PickerMenu? _usbPicker;

    /// <summary>Drive currently selected in the USB picker, or null when none.</summary>
    private string? _usbRoot;

    // ---- reset page ----
    private bool _resetMode;

    /// <summary>True when this window was opened only for a reset (the settings
    /// row), false when the user arrived here from the verification page.</summary>
    private bool _resetStandalone;
    private Controls.PickerMenu? _resetPicker;
    private TextBlock? _resetStatus;
    private string? _resetRoot;
    private readonly List<string> _resetRoots = new();

    /// <summary>Same trick as the USB body: skip rebuilding the list when the
    /// set of drives has not changed, or a rebuild closes the open menu.</summary>
    private string _resetList = "\0unset";

    /// <summary>The "password reset" line stays up for a beat so the window does
    /// not vanish mid-read. Stopped on close — a live timer after the window is
    /// gone is a callback into dead XAML.</summary>
    private DispatcherTimer? _resetDone;

    /// <summary>Roots behind the picker's item list, in the same order.</summary>
    private readonly List<string> _usbRoots = new();

    /// <summary>Identity of the drive set already on screen. The one-second poll
    /// uses it to skip rebuilding a list that has not changed — a rebuild closes
    /// the dropped-down menu under the user's cursor. Starts at a sentinel, not
    /// at "": no drives at all has the empty signature, and a field that starts
    /// empty would then never get its "no USB drive found" placeholder.</summary>
    private string _usbList = "\0unset";
    private AuthMethod _chosen;
    private AuthOutcome _outcome = AuthOutcome.Cancelled;
    private bool _busy;
    private bool _closing;
    private bool _shown;

    private AuthWindow(AuthLevel level, List<AuthMethod> methods, bool resetOnly = false)
    {
        InitializeComponent();

        _level = level;
        _methods = methods;
        _chosen = methods.Count > 0 ? methods[0] : AuthMethod.Password;
        _resetStandalone = resetOnly;

        Title = "SevenEndpoint";

        // The whole window hangs off one root: stamping the theme here makes
        // every ThemeResource brush in both pages — verify and reset — follow
        // the saved shell theme instead of the OS. Without it, an OS dark and
        // shell light gave a dark acrylic fill under light text.
        Root.RequestedTheme = ShellTheme.Resolve(AppSettings.Theme);

        // Material follows the saved backdrop choice like every other window.
        // The XAML root paints the in-app acrylic brush; with a live system
        // backdrop underneath that double layer reads muddy, so drop the brush
        // and let the material carry the surface. Solid mode keeps the brush.
        if (ShellMaterial.TryApply(this))
        {
            Root.Background = null;
        }
        TitleText.Text = AuthStrings.T("AuthVerifyTitle");
        SubText.Text = AuthStrings.T("AuthWindowHint");
        CancelButton.Content = Localization.T("Action_Cancel");
        OkButton.Content = Localization.T("Action_OK");

        // The way out of a question nobody can answer any more. It is on the
        // verification page rather than behind a menu because the one moment it
        // is needed is the one moment the console cannot be opened.
        ForgotButton.Content = AuthStrings.T("ForgotPassword");
        ForgotButton.Click += (s, e) => ShowResetPage();

        ResetCancelButton.Content = Localization.T("Action_Cancel");
        ResetGoButton.Content = AuthStrings.T("ResetDo");
        ResetCancelButton.Click += (s, e) => OnResetCancel();
        ResetGoButton.Click += (s, e) => SubmitReset();

        CancelButton.Click += (s, e) => Finish(AuthOutcome.Cancelled);
        OkButton.Click += async (s, e) => await SubmitAsync();

        // Tunnelling handler: it sees the key before the PasswordBox does, which
        // is the only way to stop Ctrl+V from ever reaching it.
        Root.PreviewKeyDown += OnPreviewKeyDown;

        // Invisible until the entrance animation runs. The window is sized
        // while hidden, so the first frame the user sees is the finished card
        // fading up — not a flat pop at full opacity.
        Root.Opacity = 0;
        Root.RenderTransform = new TranslateTransform { Y = 12 };

        // Chrome first, then content: Paint() ends in FitSize(), and sizing the
        // window while it is still hidden is the whole point — the card is born
        // at its final size instead of appearing at the default size and
        // snapping down a frame later. (The old order ran Paint before
        // SetUpWindow, so its FitSize found _appWindow null and did nothing.)
        SetUpWindow();

        if (resetOnly)
        {
            // Straight to the second page: this window was opened by the
            // settings row, which has no question to ask — only a password to
            // replace.
            ShowResetPage();
        }
        else
        {
            BuildMethods();
            Paint();
        }

        Closed += (s, e) =>
        {
            _poll?.Stop();
            _poll = null;
            _resetDone?.Stop();
            _resetDone = null;
            _result.TrySetResult(_outcome);
        };

        Root.Loaded += (s, e) =>
        {
            _shown = true;
            FitSize();
            if (_chosen == AuthMethod.Password) _password?.Focus(FocusState.Programmatic);
            // Entrance: fade up from just below, the same tone the lock screen
            // uses. The card is already at its final size — only the pixels
            // move, so nothing re-measures mid-animation.
            FadeEl(Root, to: 1, ms: 240);
            ShiftRoot(from: 12, to: 0, ms: 300);
        };
    }

    private void SetUpWindow()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            _appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(hwnd));

            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                // No caption: this is a screen, not a document. The app has no
                // title-bar theme that would fit a 420 px card anyway.
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
                // The point of the separate window: it must not be pushed behind
                // the console — or behind the disabled screen — while it asks.
                presenter.IsAlwaysOnTop = true;
            }

            // Frame attributes go AFTER the presenter: re-applying a presenter
            // rebuilds the non-client area and quietly resets them, which is how
            // the system's white frame came back around the card.
            //
            // Three shots at the same target, because no single one is enough on
            // every Windows 11 build: DWM_NCRENDERING off stops the system from
            // drawing the frame at all, the frame extension pulls the client area
            // over the last pixel of it, and the border colour removes whatever
            // is left (DWMWA_COLOR_NONE = the system draws no line).
            var round = DwmRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));

            var noNc = DwmNcRenderingDisabled;
            _ = DwmSetWindowAttribute(hwnd, DwmwaNcRenderingPolicy, ref noNc, sizeof(int));

            try
            {
                var margins = new Margins { Left = -1, Top = -1, Right = -1, Bottom = -1 };
                _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);
            }
            catch { }

            var noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref noBorder, sizeof(int));

            // The same fill a ContentDialog sits on: acrylic, so the card reads
            // as a surface above the page rather than as another window.
            try { App.DevLog("auth backdrop probe: begin"); SystemBackdrop = new DesktopAcrylicBackdrop(); App.DevLog("auth backdrop probe: ok"); }
            catch (Exception bx) { App.DevLog("auth backdrop probe failed: " + bx.Message); }
        }
        catch (Exception ex)
        {
            App.DevLog("auth window chrome failed: " + ex.Message);
        }
    }

    private const int DwmwaNcRenderingPolicy = 2;
    private const int DwmNcRenderingDisabled = 1;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmRound = 2; // DWMWCP_ROUND

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    /// <summary>Opens the window and waits for the answer. Zero configured
    /// methods means the level cannot be challenged, which reads as "passed" —
    /// the same rule the dialogs used.</summary>
    public static async Task<AuthOutcome> ShowAsync(AuthLevel level)
    {
        // Two different "nothing to ask" cases, and they must not be confused:
        //
        //   * the level has no methods at all — a policy choice, passes;
        //   * the level has methods but none of them can be satisfied right now
        //     (a bound USB key whose marker is gone, a password record that was
        //     never written) — that is a broken credential, not an open door.
        //
        // The second used to land in the same bucket and returned Ok, which
        // silently took the lock off the section and made the USB key option
        // look like it had been eaten: the window never opened at all.
        var configured = AccessControl.MethodsFor(level);
        if (configured.Count == 0) return AuthOutcome.Ok;

        var methods = configured
            .Where(m => m switch
            {
                AuthMethod.Password => AccessControl.HasPassword,
                AuthMethod.UsbKey => AccessControl.HasUsbKey,
                _ => true,
            })
            .ToList();

        if (methods.Count == 0)
        {
            App.DevLog($"no usable method for {level} (configured: {string.Join(",", configured)}); refusing");
            return AuthOutcome.Cancelled;
        }

        AuthWindow window;
        try
        {
            window = new AuthWindow(level, methods);
        }
        catch (Exception ex)
        {
            // A window that cannot even be built must not read as "verified":
            // refuse the action and leave a line in the log instead.
            App.DevLog("verification window failed to open: " + ex);
            return AuthOutcome.Cancelled;
        }
        return await window.RunAsync();
    }

    /// <summary>
    /// Straight to the reset page — the settings row's "I no longer remember the
    /// old password". There is no verification page here on purpose: asking for
    /// the password in order to replace the password is a closed loop.
    /// <para>Returns true when a new password was actually written.</para>
    /// </summary>
    public static async Task<bool> ShowResetAsync()
    {
        AuthWindow window;
        try
        {
            // The level is only carried, never consulted on this page: nothing
            // is being unlocked, only rewritten.
            window = new AuthWindow(AuthLevel.Admin,
                                    new List<AuthMethod> { AuthMethod.Password },
                                    resetOnly: true);
        }
        catch (Exception ex)
        {
            App.DevLog("password reset window failed to open: " + ex);
            return false;
        }

        return await window.RunAsync() == AuthOutcome.Ok;
    }

    private async Task<AuthOutcome> RunAsync()
    {
        Live.Add(this);
        var hwnd = WindowNative.GetWindowHandle(this);

        try
        {
            // Size before the first show: Activate() is what makes the window
            // visible, and everything it needs is already measured — appearing
            // at the default size and shrinking a frame later was the flash.
            FitSize();
            Activate();
            // In hard mode every key is swallowed except for this window: a
            // password that cannot be typed is not a password.
            KeyboardBlock.AllowWindow(hwnd, true);
            // Correction pass for whatever the first live layout changed; a
            // no-op when the hidden sizing already landed exactly.
            FitSize();
            return await _result.Task;
        }
        finally
        {
            Live.Remove(this);
            _poll?.Stop();
            _poll = null;
            try { KeyboardBlock.AllowWindow(hwnd, false); } catch { }
        }
    }

    private void Finish(AuthOutcome outcome)
    {
        if (_closing) return;
        _closing = true;
        _outcome = outcome;
        try
        {
            Close();
        }
        catch
        {
            // Never leave the caller waiting on a window that refused to close.
            _result.TrySetResult(outcome);
        }
    }

    // ===================== layout =====================

    private void BuildMethods()
    {
        // Always shown, even for a single method. Hiding the picker when there
        // was only one way in made the window look like the other ways had been
        // removed — "where did the USB key go" is a question the card should
        // answer by itself, not one the user has to guess at.
        //
        // Plain RadioButton rows rather than the RadioButtons control: that one
        // stacks 40+ px items with its own padding and turned two short options
        // into the tallest block on the card. The automation surface is the
        // same (ControlType RadioButton + SelectionItemPattern), so nothing that
        // drives this window had to learn a new way of picking.
        MethodGroup.Visibility = Visibility.Visible;
        MethodsHeader.Text = AuthStrings.T("AuthMethodPick");
        MethodsPanel.Children.Clear();

        // Always offered: the recovery drive is the one credential that does not
        // depend on remembering anything, and the moment it is needed is exactly
        // the moment this page is up.
        ForgotButton.Visibility = Visibility.Visible;

        for (var i = 0; i < _methods.Count; i++)
        {
            var index = i;
            var name = AccessControl.MethodName(_methods[i]);
            var option = new RadioButton
            {
                GroupName = "AuthMethod",
                Content = name,
                FontSize = 13,
                MinHeight = 0,
                // The template is a 20 px glyph column plus a * column with no
                // gap between them, and Padding is bound to the content
                // presenter's margin — so this pushes the label only. Without
                // it the first glyph of the label sat flush against the circle.
                Padding = new Thickness(8, 0, 0, 0),
                // The glyph is a 20 px circle; a 13 px CJK label has only 12 px
                // of ink. Top-aligned (the template's default for this style)
                // the label hugged the top of the row and read as sitting ~6 px
                // above the circle's centre — the "text and dot don't line up"
                // complaint. Centring the content puts the label's optical
                // middle on the glyph's middle.
                VerticalContentAlignment = VerticalAlignment.Center,
                IsChecked = i == 0,
            };
            AutomationProperties.SetName(option, name);
            // Checked, not Click: the group also moves by keyboard and by
            // automation, and both must repaint the body.
            option.Checked += (s, e) =>
            {
                if (_chosen == _methods[index]) return;
                _chosen = _methods[index];
                Paint();
            };
            MethodsPanel.Children.Add(option);
        }
    }

    private void Paint()
    {
        _poll?.Stop();
        _poll = null;

        BodyPanel.Children.Clear();
        ErrorText.Visibility = Visibility.Collapsed;
        OkButton.IsEnabled = true;

        // The controls of the body just left the tree; drop the references with
        // them so a stale picker cannot answer for the one about to be built.
        _usbStatus = null;
        _usbPicker = null;
        _usbList = "\0unset";

        // The subtitle follows the method. "The password is never copied" is a
        // promise about the password box, and it read as a mistake sitting above
        // a drive picker.
        var hint = AuthStrings.T(_chosen == AuthMethod.UsbKey ? "AuthUsbPick" : "AuthWindowHint");
        if (SubText.Text != hint) SubText.Text = hint;

        switch (_chosen)
        {
            case AuthMethod.Password:
                _password ??= CreatePasswordBox();
                _password.Password = "";
                BodyPanel.Children.Add(_password);
                _password.Focus(FocusState.Programmatic);
                break;

            case AuthMethod.UsbKey:
                // The card tells the user to press "check", so the button has to
                // exist. The poll below still runs — a stick slipped in while
                // the window is open shows up in the picker on its own — but the
                // button answers straight away when the drive is already seated
                // and the user does not want to wait out a tick.
                BodyPanel.Children.Add(CreateUsbBody());
                UpdateUsb();
                _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _poll.Tick += (s, e) => UpdateUsb();
                _poll.Start();
                break;

            default:
                BodyPanel.Children.Add(new TextBlock
                {
                    Text = AuthStrings.T("M_Hello"),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                });
                break;
        }

        FitSize();

        // The body swap reads as a hard cut unless it fades. Only on switches:
        // the first paint is covered by the window's own entrance.
        if (_shown)
        {
            BodyPanel.Opacity = 0;
            FadeEl(BodyPanel, to: 1, ms: 160);
        }
    }

    private PasswordBox CreatePasswordBox()
    {
        var box = new PasswordBox
        {
            PlaceholderText = AuthStrings.T("M_Pwd"),
            VerticalContentAlignment = VerticalAlignment.Center,
            // No reveal button: the one control that shows the password in
            // clear is the one thing this window exists to avoid.
            PasswordRevealMode = PasswordRevealMode.Hidden,
        };
        AutomationProperties.SetName(box, AuthStrings.T("M_Pwd"));

        // Belt and braces on top of the key handler: the context menu's Paste
        // command raises this event directly and never goes near a keystroke.
        box.Paste += (s, e) => e.Handled = true;
        return box;
    }

    /// <summary>
    /// The USB body: which drive to prove, then the line the check button
    /// answers. Rebuilt for every paint rather than cached — a cached row cannot
    /// be re-parented after the panel is cleared, and the cost of three controls
    /// is nothing.
    /// <para>
    /// The picker is the point of the row. A machine can hold more than one
    /// stick, and the check used to mean "some removable drive carries the bound
    /// marker" — which quietly verified a drive the user had not chosen, and gave
    /// them no way to see which drive the window was looking at.
    /// </para>
    /// </summary>
    private StackPanel CreateUsbBody()
    {
        _usbPicker = new Controls.PickerMenu
        {
            // Full width, so the field shares its two edges with the password
            // box it replaces and the buttons underneath. A right-hugging
            // drop-down left a hole in the middle of an otherwise strictly
            // aligned card.
            FillWidth = true,
            PickerWidth = 200,
            Placeholder = AuthStrings.T("AuthUsbNoDrive"),
        };
        _usbPicker.AccessibleName = AuthStrings.T("AuthUsbDrive");

        _usbStatus = new TextBlock
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var check = new Button
        {
            Content = AuthStrings.T("AuthUsbCheck"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(check, AuthStrings.T("AuthUsbCheck"));
        check.Click += (s, e) => UpdateUsb(announce: true);

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_usbStatus, 0);
        Grid.SetColumn(check, 1);
        row.Children.Add(_usbStatus);
        row.Children.Add(check);

        return new StackPanel { Spacing = 8, Children = { _usbPicker, row } };
    }

    /// <summary>
    /// Rebuilds the drive list when the set of removable drives changes, keeping
    /// the user's choice when that drive is still there. On first fill — and
    /// whenever the chosen drive is unplugged — the bound key wins over "first
    /// one Windows happened to enumerate", because that is the drive the user
    /// means nine times out of ten.
    /// </summary>
    private void RefreshUsbDrives()
    {
        if (_usbPicker is null) return;

        var drives = AccessControl.RemovableDrives().ToList();
        var signature = string.Join("|", drives.Select(d => d.Root + "=" + d.Label));
        if (signature == _usbList) return;
        _usbList = signature;

        var index = drives.FindIndex(d => string.Equals(d.Root, _usbRoot, StringComparison.OrdinalIgnoreCase));
        if (index < 0) index = drives.FindIndex(d => AccessControl.UsbMatches(d.Root));
        if (index < 0 && drives.Count > 0) index = 0;

        _usbRoots.Clear();
        foreach (var drive in drives) _usbRoots.Add(drive.Root);
        _usbRoot = index >= 0 ? drives[index].Root : null;

        var items = drives
            .Select(d => d.Display)
            .ToList();

        _usbPicker.IsEnabled = items.Count > 0;
        _usbPicker.SetItems(items, index, picked =>
        {
            _usbRoot = picked >= 0 && picked < _usbRoots.Count ? _usbRoots[picked] : null;
            // A new choice answers its own eligibility: the red line from the
            // previous drive has to go, and the OK button has to follow.
            UpdateUsb();
        });
    }

    /// <summary>
    /// <paramref name="announce"/> is true only when the user pressed the check
    /// button: an empty result then earns the red line, while the one-second
    /// poll stays quiet — otherwise the card would flash an error every tick
    /// while the user is still reaching for the stick.
    /// </summary>
    private void UpdateUsb(bool announce = false)
    {
        if (_usbStatus is null) return;
        RefreshUsbDrives();
        var present = AccessControl.UsbMatches(_usbRoot);

        // Assign only on change: this runs every second, and pushing the same
        // string into the property each tick is churn the renderer notices.
        // Three states, three sentences: nothing plugged in, a drive here that is
        // not this machine's key, and the key itself. "Plug the key in" is wrong
        // advice while a stick is already sitting in the port.
        var message = present
            ? AuthStrings.T("AuthUsbFound")
            : AuthStrings.T(string.IsNullOrEmpty(_usbRoot) ? "AuthUsbInsert" : "AuthUsbNone");
        if (_usbStatus.Text != message) _usbStatus.Text = message;
        if (OkButton.IsEnabled != present) OkButton.IsEnabled = present;

        // The line is worth a whole row of height, so resize whenever it comes
        // or goes — including the case where the stick turns up later and the
        // The line is worth a whole row of height, so resize whenever it comes
        // or goes — including the case where the stick turns up later and the
        // error has to give way again.
        //
        // "Nothing plugged in" and "this stick is somebody else's key" are
        // different problems with different fixes, so the line says which one it
        // is instead of one catch-all "no key found".
        var wantError = !present && (announce || ErrorText.Visibility == Visibility.Visible);
        if (wantError)
        {
            var line = AuthStrings.T(string.IsNullOrEmpty(_usbRoot) ? "AuthUsbNone" : "AuthUsbWrong");
            if (ErrorText.Visibility != Visibility.Visible)
            {
                ShowErrorLine(line);
                FitSize();
            }
            else if (ErrorText.Text != line)
            {
                // Same slot, new reason: the text changes in place so the line
                // does not jump to a new height.
                ErrorText.Text = line;
            }
        }
        else if (ErrorText.Visibility == Visibility.Visible)
        {
            ErrorText.Visibility = Visibility.Collapsed;
            FitSize();
        }
    }

    /// <summary>Raises the red line with a short fade: an error that pops in at
    /// full opacity reads as a glitch, one that fades in reads as a response.</summary>
    private void ShowErrorLine(string text)
    {
        ErrorText.Text = text;
        ErrorText.Opacity = 0;
        ErrorText.Visibility = Visibility.Visible;
        FadeEl(ErrorText, to: 1, ms: 150);
    }

    /// <summary>Bounds the card: narrower than this and the password field looks
    /// cramped, wider and it stops reading as a dialog.</summary>
    private const double MinDipWidth = 340;
    private const double MaxDipWidth = 520;

    /// <summary>Last geometry handed to the OS. A FitSize pass that computes the
    /// same numbers is a no-op: repainting an unchanged window is the flicker.</summary>
    private int _lastW, _lastH, _lastX, _lastY;
    private bool _sized;

    /// <summary>
    /// Centers the card over the monitor the user is actually looking at: the
    /// foreground window's monitor, falling back to this window's. The primary
    /// screen is the wrong answer on a two-display desk — the dialog used to
    /// pop up a screen away from where the request was made.
    /// </summary>
    private void CenterOnActiveMonitor(int width, int height, out int x, out int y)
    {
        var target = GetForegroundWindow();
        if (target == IntPtr.Zero) target = WindowNative.GetWindowHandle(this);
        var mon = MonitorFromWindow(target, MonitorDefaultToNearest);
        var mi = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
        {
            var w = mi.rcWork.Right - mi.rcWork.Left;
            var h = mi.rcWork.Bottom - mi.rcWork.Top;
            x = w > width ? mi.rcWork.Left + (w - width) / 2 : mi.rcWork.Left;
            y = h > height ? mi.rcWork.Top + (h - height) / 2 : mi.rcWork.Top;
            return;
        }

        var screenW = GetSystemMetrics(SmCxScreen);
        var screenH = GetSystemMetrics(SmCyScreen);
        x = screenW > width ? (screenW - width) / 2 : 0;
        y = screenH > height ? (screenH - height) / 2 : 0;
    }

    /// <summary>
    /// Fits the window to its content. The height depends on which method is
    /// showing and on how many methods there are, so a fixed size would either
    /// clip the picker or leave a band of empty surface under a lone password
    /// box.
    /// <para>
    /// Measured twice on purpose: the method picker is an ItemsControl that
    /// reports a shorter height on the first pass, before its items are
    /// realised. A single measure is what squeezed the buttons at the bottom —
    /// the window was sized for content that had not been laid out yet.
    /// </para>
    /// </summary>
    private void FitSize()
    {
        if (_appWindow is null) return;

        try
        {
            // Width comes from the text, not from a constant. A fixed 420 was
            // either wrapping a one-line message for no reason or crowding a
            // long one, and the same window serves 18 languages. Measure once
            // unconstrained to learn the longest line, clamp it to a card width,
            // then measure again at that width to get the height.
            Root.InvalidateMeasure();
            Root.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            var natural = Root.DesiredSize.Width;
            if (double.IsNaN(natural) || natural < 1) natural = MinDipWidth;
            var dipWidth = Math.Clamp(natural, MinDipWidth, MaxDipWidth);

            var probe = new Windows.Foundation.Size(dipWidth, double.PositiveInfinity);

            // Measure at the chosen width, let the tree lay out so the picker
            // realises its rows, then measure again: the second pass sees the
            // real item heights instead of the placeholder ones. The height is
            // read straight after that measure — an arrange pass afterwards
            // would round it down to the window that exists right now, which is
            // the size that left a freshly shown error line under the buttons.
            Root.InvalidateMeasure();
            Root.Measure(probe);
            Root.UpdateLayout();
            Root.InvalidateMeasure();
            Root.Measure(probe);
            var dipHeight = Root.DesiredSize.Height;

            if (double.IsNaN(dipHeight) || dipHeight < 1) dipHeight = 300;
            dipHeight = Math.Min(dipHeight, 720);

            var hwnd = WindowNative.GetWindowHandle(this);
            var scale = Root.XamlRoot?.RasterizationScale ?? 0.0;
            if (scale <= 0 || double.IsNaN(scale))
            {
                // The window can be sized before its first show, when XamlRoot
                // does not exist yet; the Win32 DPI answer is already valid.
                var dpi = GetDpiForWindow(hwnd);
                scale = dpi > 0 ? dpi / 96.0 : 1.0;
            }

            var width = (int)Math.Ceiling(dipWidth * scale);
            // Two extra pixels: the card draws a 1 px stroke inside the window
            // and the scale is rounded up, so an exact fit can shave the bottom
            // row of the buttons off.
            var height = (int)Math.Ceiling(dipHeight * scale) + 2;
            width = Math.Max(280, width);
            height = Math.Max(160, height);

            CenterOnActiveMonitor(width, height, out var x, out var y);

            if (_sized && width == _lastW && height == _lastH && x == _lastX && y == _lastY)
            {
                // The geometry did not move. Re-cutting the region and resizing
                // again would repaint the whole surface for nothing — that
                // repaint is the flash every text change used to produce.
                return;
            }

            // One atomic move+size. ResizeClient followed by Move showed an
            // intermediate frame — the card visibly grew and then jumped to its
            // place. SetWindowPos does both in the same compositor step; the
            // border offset is compensated so the *client* area still ends up
            // exactly (width, height), which is what the XAML lays out in.
            var applied = false;
            if (GetWindowRect(hwnd, out var wr) && GetClientRect(hwnd, out var cr))
            {
                var borderX = (wr.Right - wr.Left) - (cr.Right - cr.Left);
                var borderY = (wr.Bottom - wr.Top) - (cr.Bottom - cr.Top);
                var offX = Math.Max(0, borderX / 2);
                var offY = Math.Max(0, borderY / 2);
                applied = SetWindowPos(hwnd, IntPtr.Zero,
                    x - offX, y - offY, width + borderX, height + borderY,
                    SwpNoZorder | SwpNoActivate | SwpNoOwnerZorder);
            }
            if (!applied)
            {
                _appWindow.ResizeClient(new SizeInt32(width, height));
                _appWindow.Move(new PointInt32(x, y));
            }

            ClipToClient(scale);
            _lastW = width; _lastH = height; _lastX = x; _lastY = y; _sized = true;
        }
        catch (Exception ex)
        {
            App.DevLog("auth window sizing failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Cuts the window down to its client area with rounded corners.
    /// <para>
    /// A borderless WinUI window still keeps a system frame a few pixels wide,
    /// and on Windows 11 that frame is drawn in the light window colour: on a
    /// dark card it reads as a white outline all the way round. DWM attributes
    /// alone did not remove it (DWMWA_BORDER_COLOR is ignored on several builds
    /// once the presenter is reapplied), but a window region is enforced by the
    /// compositor — everything outside it simply is not part of the window.
    /// </para>
    /// </summary>
    private void ClipToClient(double scale)
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            if (!GetWindowRect(hwnd, out var wr) || !GetClientRect(hwnd, out var cr)) return;

            var clientW = cr.Right - cr.Left;
            var clientH = cr.Bottom - cr.Top;
            if (clientW <= 0 || clientH <= 0) return;

            var offX = ((wr.Right - wr.Left) - clientW) / 2;
            var offY = ((wr.Bottom - wr.Top) - clientH) / 2;
            if (offX < 0) offX = 0;
            if (offY < 0) offY = 0;

            // Same 8 px radius the card draws, doubled because the GDI call
            // wants the diameter of the corner ellipse.
            var radius = (int)Math.Round(8 * scale) * 2;
            if (radius < 2) radius = 2;

            // Clip to the client area, not to the window rectangle: the frame
            // left outside the region by that version measures (255,255,255)
            // on a dark card, which is the white outline this region exists to
            // remove. The couple of pixels the frame keeps outside the region
            // can pick up a blurred edge of whatever sits behind the dialog,
            // but that stays far below white.
            var rgn = CreateRoundRectRgn(offX, offY, offX + clientW + 1, offY + clientH + 1,
                                         radius, radius);
            if (rgn == IntPtr.Zero) return;
            // On success the system owns the region — deleting it would be a bug.
            if (SetWindowRgn(hwnd, rgn, true) == 0)
            {
                DeleteObject(rgn);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("auth window region failed: " + ex.Message);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out WinRect rect);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out WinRect rect);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom,
                                                    int width, int height);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    // ===================== animation =====================

    /// <summary>Opacity tween. Storyboards, not the composition APIs: the same
    /// choice the lock screen makes, so both surfaces move alike.</summary>
    private static void FadeEl(UIElement target, double to, int ms)
    {
        try
        {
            var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.QuadraticEase
                {
                    EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut,
                },
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, target);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, "Opacity");
            var board = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            board.Children.Add(animation);
            board.Begin();
        }
        catch
        {
            // An animation that cannot run must not take the content with it.
            target.Opacity = to;
        }
    }

    private void ShiftRoot(int from, int to, int ms)
    {
        try
        {
            var shift = (TranslateTransform)Root.RenderTransform;
            var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.QuadraticEase
                {
                    EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut,
                },
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, shift);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, "Y");
            var board = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            board.Children.Add(animation);
            board.Begin();
        }
        catch
        {
            if (Root.RenderTransform is TranslateTransform t) t.Y = to;
        }
    }

    // ===================== input =====================

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                e.Handled = true;
                // On the reset page Escape walks back to the question it came
                // from, rather than throwing away the whole window.
                if (_resetMode)
                {
                    OnResetCancel();
                    return;
                }
                Finish(AuthOutcome.Cancelled);
                return;

            case VirtualKey.Enter:
                e.Handled = true;
                if (_resetMode)
                {
                    SubmitReset();
                    return;
                }
                _ = SubmitAsync();
                return;
        }

        // The clipboard is the only way a password leaves a box drawn in dots,
        // and the only way someone else's gets in. Both are refused.
        var ctrl = IsDown(VirtualKey.Control);
        if (ctrl && e.Key is VirtualKey.V or VirtualKey.C or VirtualKey.X)
        {
            e.Handled = true;
            return;
        }

        if (IsDown(VirtualKey.Shift) && e.Key == VirtualKey.Insert)
        {
            e.Handled = true;
        }
    }

    private static bool IsDown(VirtualKey key)
    {
        try
        {
            var state = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key);
            return (state & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
        }
        catch
        {
            return false;
        }
    }

    // ===================== verify =====================

    private async Task SubmitAsync()
    {
        if (_busy) return;
        _busy = true;
        OkButton.IsEnabled = false;
        ErrorText.Visibility = Visibility.Collapsed;

        var ok = false;
        try
        {
            switch (_chosen)
            {
                case AuthMethod.Password:
                    ok = AccessControl.CheckPassword(_password?.Password ?? "");
                    break;

                case AuthMethod.UsbKey:
                    // The drive the user picked, not "any drive that happens to
                    // carry the marker": the card now shows a choice, and a
                    // choice that is not consulted is a lie.
                    ok = AccessControl.UsbMatches(_usbRoot);
                    break;

                default:
                    // Windows Hello raises the system's own credential UI, which
                    // is another process: the hard keyboard block has to stand
                    // down while it is up, or the PIN cannot be typed.
                    KeyboardBlock.Suspend();
                    try
                    {
                        ok = await AuthDialogs.HelloAsync();
                    }
                    finally
                    {
                        KeyboardBlock.Resume();
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            App.DevLog("verification failed: " + ex.Message);
            ok = false;
        }

        _busy = false;
        if (_closing) return;

        if (ok)
        {
            AccessControl.ResetFailures();
            Finish(AuthOutcome.Ok);
            return;
        }

        // Counted here, not by the caller: a wrong password keeps this window
        // open, so a caller-side count would only run once the user gave up and
        // the lockout could never arm while someone sat there guessing.
        AccessControl.RecordFailure();

        if (AccessControl.LockRemainingSeconds > 0)
        {
            // Limit reached: close so the full-screen disabled screen takes
            // over. It is not something this window can be dismissed from.
            Finish(AuthOutcome.Failed);
            return;
        }

        OkButton.IsEnabled = _chosen != AuthMethod.UsbKey || AccessControl.UsbMatches(_usbRoot);
        ShowErrorLine(AuthStrings.T(_chosen == AuthMethod.Password ? "PwdWrong" : "AuthWrong"));

        if (_password is not null)
        {
            _password.Password = "";
            _password.Focus(FocusState.Programmatic);
        }

        FitSize();
    }

    // ===================== reset (forgot password) =====================

    /// <summary>
    /// Page two: a recovery drive stands in for the password nobody remembers.
    /// <para>
    /// Same window, not a second one. An always-on-top window opened from an
    /// always-on-top window fights the first one for the foreground, and a card
    /// that half-disappears while the user is typing a new password is worse
    /// than no card at all.
    /// </para>
    /// </summary>
    private void ShowResetPage()
    {
        _resetMode = true;
        _poll?.Stop();
        _poll = null;

        VerifyRoot.Visibility = Visibility.Collapsed;
        ResetRoot.Visibility = Visibility.Visible;

        ResetTitleText.Text = AuthStrings.T("ResetTitle");
        ResetHintText.Text = AuthStrings.T("ResetHint");
        ResetDriveLabel.Text = AuthStrings.T("ResetDrive");
        ResetNewBox.PlaceholderText = AuthStrings.T("PwdNew");
        ResetConfirmBox.PlaceholderText = AuthStrings.T("PwdConfirm");
        ResetErrorText.Visibility = Visibility.Collapsed;
        ResetGoButton.IsEnabled = false;

        AutomationProperties.SetName(ResetNewBox, AuthStrings.T("PwdNew"));
        AutomationProperties.SetName(ResetConfirmBox, AuthStrings.T("PwdConfirm"));

        BuildResetDrive();
        FitSize();

        if (_shown)
        {
            ResetRoot.Opacity = 0;
            FadeEl(ResetRoot, to: 1, ms: 180);
        }

        ResetNewBox.Focus(FocusState.Programmatic);
    }

    /// <summary>Back to the question, unless this window was opened with nothing
    /// behind it (the settings row) — there "cancel" can only mean close.</summary>
    private void OnResetCancel()
    {
        if (_busy) return;
        if (_resetStandalone)
        {
            Finish(AuthOutcome.Cancelled);
            return;
        }

        _resetMode = false;
        _resetDone?.Stop();
        _resetDone = null;

        ResetRoot.Visibility = Visibility.Collapsed;
        VerifyRoot.Visibility = Visibility.Visible;
        ResetErrorText.Visibility = Visibility.Collapsed;
        ErrorText.Visibility = Visibility.Collapsed;

        Paint();

        if (_shown)
        {
            VerifyRoot.Opacity = 0;
            FadeEl(VerifyRoot, to: 1, ms: 180);
        }
    }

    /// <summary>The picker and the line under it. Rebuilt per visit rather than
    /// cached: a cached picker cannot be re-parented after the host panel is
    /// cleared, and the cost of two controls is nothing.</summary>
    private void BuildResetDrive()
    {
        ResetDriveHost.Children.Clear();
        _resetPicker = null;
        _resetStatus = null;
        _resetList = "\0unset";
        _resetRoot = null;
        _resetRoots.Clear();

        _resetPicker = new Controls.PickerMenu
        {
            FillWidth = true,
            PickerWidth = 200,
            Placeholder = AuthStrings.T("AuthUsbNoDrive"),
        };
        _resetPicker.AccessibleName = AuthStrings.T("ResetDrive");

        _resetStatus = new TextBlock
        {
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            // Borrowed from the hint above it: that is the secondary text colour
            // in the current theme, without a resource lookup that can miss.
            Foreground = ResetHintText.Foreground,
        };

        ResetDriveHost.Children.Add(_resetPicker);
        ResetDriveHost.Children.Add(_resetStatus);

        RefreshResetDrives();

        // The same one-second poll the key picker runs: a stick pushed in after
        // the page opened has to show up on its own, because this page has no
        // "check" button to press.
        _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _poll.Tick += (s, e) => UpdateResetState(refresh: true);
        _poll.Start();
    }

    /// <summary>Rebuilds the drive list only when the set of drives changed, and
    /// keeps the user's choice while that drive is still there.</summary>
    private void RefreshResetDrives()
    {
        if (_resetPicker is null) return;

        var drives = AccessControl.RemovableDrives().ToList();
        var signature = string.Join("|", drives.Select(d => d.Root + "=" + d.Label));
        if (signature == _resetList) return;
        _resetList = signature;

        var index = drives.FindIndex(d => string.Equals(d.Root, _resetRoot, StringComparison.OrdinalIgnoreCase));
        // First fill, or the chosen drive was pulled: the drive that actually
        // carries a key wins over whichever one Windows enumerated first.
        if (index < 0) index = drives.FindIndex(d => AccessControl.HasRecoveryMarker(d.Root));
        if (index < 0 && drives.Count > 0) index = 0;

        _resetRoots.Clear();
        foreach (var drive in drives) _resetRoots.Add(drive.Root);
        _resetRoot = index >= 0 ? drives[index].Root : null;

        _resetPicker.IsEnabled = drives.Count > 0;
        _resetPicker.SetItems(drives.Select(d => d.Display).ToList(), index, picked =>
        {
            _resetRoot = picked >= 0 && picked < _resetRoots.Count ? _resetRoots[picked] : null;
            UpdateResetState();
        });
    }

    /// <summary>
    /// One line says whether the drive on screen is the master key, and the
    /// button follows it: "reset" with no key in the port would write a password
    /// that nothing had authorised.
    /// <para>
    /// A key made on another PC is not "no key": it is a real one that cannot
    /// open this machine. Neither is a key in the oldest format, which is a
    /// key anyone could have written. Naming the three cases stops the owner
    /// from swapping sticks at random.
    /// </para>
    /// </summary>
    private void UpdateResetState(bool refresh = false)
    {
        if (refresh) RefreshResetDrives();
        if (_resetStatus is null) return;

        var kind = AccessControl.RecoveryKeyKind.None;
        try
        {
            if (!string.IsNullOrEmpty(_resetRoot)) kind = AccessControl.RecoveryKeyOn(_resetRoot);
        }
        catch
        {
            // an unreadable stick is not a key
        }

        var hasKey = kind == AccessControl.RecoveryKeyKind.Current;
        var message = kind switch
        {
            AccessControl.RecoveryKeyKind.Current => AuthStrings.T("RecoveryKeyHere"),
            AccessControl.RecoveryKeyKind.Foreign => AuthStrings.T("ResetForeignKey"),
            AccessControl.RecoveryKeyKind.Legacy => AuthStrings.T("ResetLegacyKey"),
            _ => AuthStrings.T(string.IsNullOrEmpty(_resetRoot) ? "ResetPlug" : "ResetNoKey"),
        };

        if (_resetStatus.Text != message)
        {
            _resetStatus.Text = message;
            // A wrapped sentence is a row taller than the one it replaced.
            FitSize();
        }

        if (ResetGoButton.IsEnabled != hasKey) ResetGoButton.IsEnabled = hasKey;
    }

    private void SubmitReset()
    {
        if (_busy) return;
        ResetErrorText.Visibility = Visibility.Collapsed;

        var kind = AccessControl.RecoveryKeyKind.None;
        try
        {
            if (!string.IsNullOrEmpty(_resetRoot)) kind = AccessControl.RecoveryKeyOn(_resetRoot);
        }
        catch
        {
            // an unreadable stick is not a key
        }

        if (kind != AccessControl.RecoveryKeyKind.Current)
        {
            // The gate is the drive, not the keyboard — say which of the four
            // things is wrong instead of one catch-all "reset failed".
            ShowResetLine(AuthStrings.T(kind switch
            {
                AccessControl.RecoveryKeyKind.Foreign => "ResetForeignKey",
                AccessControl.RecoveryKeyKind.Legacy => "ResetLegacyKey",
                _ => string.IsNullOrEmpty(_resetRoot) ? "ResetPlug" : "ResetNoKey",
            }), ResetErrorColor);
            return;
        }

        var next = ResetNewBox.Password;
        if (next != ResetConfirmBox.Password)
        {
            ShowResetLine(AuthStrings.T("PwdMismatch"), ResetErrorColor);
            ResetConfirmBox.Password = "";
            ResetConfirmBox.Focus(FocusState.Programmatic);
            return;
        }

        if (!AccessControl.ResetPassword(next, out var key))
        {
            ShowResetLine(AuthStrings.T(key), ResetErrorColor);
            ResetNewBox.Focus(FocusState.Programmatic);
            return;
        }

        // The drive proved the machine belongs to whoever is holding it, so the
        // failed attempts that led here are spent as well.
        AccessControl.ResetFailures();

        _busy = true;
        ResetGoButton.IsEnabled = false;
        ResetCancelButton.IsEnabled = false;
        ResetNewBox.IsEnabled = false;
        ResetConfirmBox.IsEnabled = false;
        ShowResetLine(AuthStrings.T("ResetDone"), ResetOkColor);

        // The line stays up for a beat, then the window closes with Ok: the
        // caller's guarded action continues, or the settings page repaints its
        // password row.
        _resetDone?.Stop();
        _resetDone = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _resetDone.Tick += (s, e) =>
        {
            _resetDone?.Stop();
            _resetDone = null;
            Finish(AuthOutcome.Ok);
        };
        _resetDone.Start();
    }

    private static readonly Windows.UI.Color ResetErrorColor =
        Windows.UI.Color.FromArgb(255, 0xC4, 0x2B, 0x1C);

    private static readonly Windows.UI.Color ResetOkColor =
        Windows.UI.Color.FromArgb(255, 0x3F, 0xB9, 0x50);

    /// <summary>One slot for every answer on this page — red while something is
    /// wrong, green once the password is written — so a failure turning into a
    /// success does not make the card jump to a new height.</summary>
    private void ShowResetLine(string text, Windows.UI.Color color)
    {
        ResetErrorText.Text = text;
        ResetErrorText.Foreground = new SolidColorBrush(color);
        if (ResetErrorText.Visibility != Visibility.Visible)
        {
            ResetErrorText.Opacity = 0;
            ResetErrorText.Visibility = Visibility.Visible;
            FadeEl(ResetErrorText, to: 1, ms: 150);
        }
        FitSize();
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private const uint MonitorDefaultToNearest = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public WinRect rcMonitor;
        public WinRect rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo info);

    private const uint SwpNoZorder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZorder = 0x0200;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint flags);
}
