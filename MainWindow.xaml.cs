using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Windowing;
using Windows.Foundation;
using Windows.System;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;
using SevenEndpoint.Console.Views;

namespace SevenEndpoint.Console;

public sealed partial class MainWindow : Window
{
    // Title bar text per page, as a Localization key so it follows the language.
    private static readonly System.Collections.Generic.Dictionary<string, string> TitleKeys = new()
    {
        ["dash"] = "Nav_Dashboard",
        ["notis"] = "Nav_Notifications",
        ["events"] = "Nav_Events",
        ["inter"] = "Nav_Interceptions",
        ["set"] = "Nav_Settings",
        ["chains"] = "Nav_AttackChains",
        ["logs"] = "Nav_Logs",
        ["about"] = "Nav_About",
        ["cloud"] = "Nav_CloudScan",
        ["quar"] = "Nav_Quarantine",
        ["cleanup"] = "Nav_Cleanup",
        ["boost"] = "Nav_Boost",
        ["tool-autorun"] = "Tool_AutorunTitle",
        ["tool-uninstall"] = "Tool_UninstallTitle",
        ["tool-device"] = "Tool_DeviceTitle",
        ["dev"] = "Dev_Title",
    };

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;

    /// <summary>Watches the clock for the start of a quiet window. Separate from
    /// the engine poll on purpose: one is telemetry, the other is policy, and
    /// changing the poll rate must not change when the console disables itself.</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _lockWatch;
    private NotificationRow? _detailRow;
    /// <summary>The interception the detail sheet is showing, so "show in
    /// Explorer" acts on the row the user opened rather than on a stale pick.</summary>
    private InterceptionRow? _interRow;
    /// <summary>Report currently in the in-app viewer, for the browser fallback.</summary>
    private ChainRow? _chainRow;
    /// <summary>Which of the two cards inside <c>Overlay</c> is on screen. The
    /// entrance and the dissolve both animate it, and only one is ever visible.</summary>
    private Border? _activeCard;
    private string _currentTag = "dash";
    private OobeFlow? _oobe;

    public MainWindow()
    {
        Shell = this;
        InitializeComponent();

        // The boost page's rocket is the official Fluent System Icons
        // rocket_24_regular stroke path, embedded as a string in XAML on its
        // 24 grid. Here it is only fitted into the 16 px nav slot — scaling
        // the parsed geometry keeps the PathIcon an IconElement, so the pane
        // still paints it with the right colour when the row is selected.
        NavBoostIcon.Data.Transform = new ScaleTransform
        {
            ScaleX = 16 / 24.0,
            ScaleY = 16 / 24.0,
        };

        // Shell preferences first: the very first page must already be painted in
        // the saved language / theme / accent, not repainted afterwards.
        AppSettings.Load();
        Localization.SetLanguage(AppSettings.LanguageId);
        // Following the system hands the accent to Windows before the first page
        // is built; otherwise the stored swatch applies. Either way the shared
        // brushes repaint in place — no page knows which source decided.
        if (AppSettings.AccentFollowSystem)
        {
            Services.SystemAccent.Apply();
        }
        else
        {
            AccentPalette.Apply(AppSettings.Accent);
        }
        // Live updates: Windows fires ColorValuesChanged when the personalisation
        // colour changes, and Watch() repaints through the shared brushes.
        Services.SystemAccent.Watch();
        // Developer-mode toy, but it has to survive a restart once it is on.
        // Gated on its own developer switch (AppSettings.RainbowDev) rather than
        // on "show developer options": hiding unrelated developer rows used to
        // stop the colours with nothing on screen saying why.
        // The rainbow owns the brushes while it runs, so it must not start over a
        // system colour that following would keep repainting underneath it.
        if (!AppSettings.AccentFollowSystem && AppSettings.RainbowDev && AppSettings.AccentRainbow)
        {
            AccentPalette.StartRainbow(AppSettings.RainbowSpeed);
        }

        Vm = new ConsoleViewModel();

        // Cloud scan (Beta): the download guard starts with the shell — it
        // watches the Downloads folder in the background either way; whether
        // files are actually scanned is the user's switch on the cloud page.
        // Scan progress drives the bottom-right toast.
        Services.DownloadGuard.ThreatDetected += OnCloudThreatDetected;
        Services.DownloadGuard.ScanStarted += OnCloudScanStarted;
        Services.DownloadGuard.ScanProgress += OnCloudScanProgress;
        Services.DownloadGuard.ScanEnded += OnCloudScanEnded;
        Services.DownloadGuard.Start();

        // Real device arrivals feed the experimental popups. Started either way:
        // the watcher itself is idle until the master switch is on, and starting
        // it later would need a restart before the first USB stick reacts.
        Services.DeviceWatcher.Start();

        // The chime player spins up the media stack the first time it is built.
        // Do that at idle priority while the shell is settling, not inside the
        // click handler of the first device card.
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () =>
            {
                Services.PopupSounds.Warmup();
                Services.DevicePopupHost.Warmup();
            });

        // Window has no DataContext in WinUI 3; the root Grid carries it so the
        // page and nav bindings ({Binding Strings.*}) resolve.
        RootGrid.DataContext = Vm;

        Title = "SevenEndpoint Security Console";
        ExtendsContentIntoTitleBar = true;
        // The Window-level property is only a WinUI-side flag; the actual window
        // chrome is owned by AppWindow. Keep both in sync.
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        ConfigureCaptionButtons();

        // Win11 material: the desktop wallpaper tints the window background.
        // Theme.xaml keeps "Bg" transparent so this is actually visible. The
        // saved choice also covers acrylic / solid, hence ApplyBackdrop.
        ApplyBackdrop(AppSettings.Backdrop);

        // WinUI windows have no XAML Width/Height; size via AppWindow.
        // AppWindow.Resize/MoveAndResize speak *physical* pixels, so the target
        // size has to be scaled by the monitor DPI — otherwise the shell comes up
        // at ~787 DIP on a 150% display and every card looks crammed.
        SizeAndCentre(1280, 860);

        // Minimising is leaving: the Management section locks on the way out.
        Activated += OnWindowActivated;

        try
        {
            var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "SevenEndpoint.ico");
            if (System.IO.File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
        }
        catch
        {
            // icon is cosmetic; never block startup on it
        }

        _timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(AppSettings.PollIntervalMs);
        _timer.Tick += async (s, e) => await PollAsync();
        _timer.Start();

        _ = PollAsync();

        // Quiet hours start on the clock, not on an action: without a standing
        // check, a console sitting in the tray would simply miss the window.
        // Ten seconds is close enough to "on time" and costs nothing.
        _lockWatch = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _lockWatch.Interval = TimeSpan.FromSeconds(10);
        _lockWatch.Tick += (s, e) => Views.LockScreenHost.Sync();
        _lockWatch.Start();

        // Tray: created before the first paint so a startup launch has its icon
        // up even though the window never shows.
        SetupTray();

        // Pin the code-behind palette before any page builds its rows, and honour
        // the saved light/dark override.
        ApplyThemeMode(AppSettings.Theme);

        // The system backdrop re-tints itself on a light/dark flip — Mica and
        // acrylic must NOT be re-assigned here. Assigning SystemBackdrop from
        // inside ActualThemeChanged (which RequestedTheme raises synchronously)
        // failfasts the compositor with no managed exception: every material
        // except None died on light theme (fixed Oct 25). Only the no-backdrop
        // solid fill tracks the theme, and it is refreshed outside the event.
        RootGrid.ActualThemeChanged += (s, e) => Queue(RefreshNoBackdropFill);

        // A language switch must rebuild every page: rows capture their brushes
        // and strings when they are constructed. RTL languages (Arabic) also
        // mirror the whole shell.
        Localization.Changed += (s, e) => Queue(() => { ApplyFlowDirection(); ReloadChrome(); });
        ApplyFlowDirection();

        // Selecting the first item drives the initial navigation, so the Frame
        // and the NavigationView highlight can never disagree.
        NavView.SelectedItem = NavView.MenuItems[0];

        // Probe/diagnostic entry: "--goto:tool-device" lands the shell directly
        // on a page. Screenshot probes used to walk the sidebar through UIA,
        // whose tree on this XAML island resolves lazily and sometimes comes
        // back empty; a command line tag removes that flakiness.
        var gotoTag = GotoTagFromArgs();
        if (gotoTag is not null)
        {
            Queue(() => NavigateTo(gotoTag));
        }

        // Otherwise WinUI hands startup keyboard focus to the pane toggle, which
        // paints a white system focus ring around the hamburger before the user
        // has touched anything. The template part is reachable once it is loaded.
        NavView.Loaded += (s, e) =>
        {
            SuppressPaneToggleFocusRing();
            // the template parts can still be settling on the first pass
            Queue(SuppressPaneToggleFocusRing);
            // WinUI hands startup focus to the pane toggle, which paints a
            // system focus ring on the hamburger before the user has touched
            // anything. Park focus on the frame instead — it draws no ring of
            // its own — so the window opens clean, like a platform app.
            Queue(() =>
            {
                ContentFrame.IsTabStop = true;
                ContentFrame.UseSystemFocusVisuals = false;
                ContentFrame.Focus(FocusState.Programmatic);
            });
        };

        // First launch (or "run again" from About): the welcome wizard covers
        // the shell until the user finishes it.
        if (!AppSettings.OobeDone)
        {
            Queue(ShowOobe);
        }

    }

    // ===================== out-of-box experience =====================

    /// <summary>
    /// Mirrors the whole shell for right-to-left languages. Applied to the root
    /// grid so every page, the nav pane and the OOBE wizard inherit it; WinUI
    /// flips most layout automatically once FlowDirection is set.
    /// </summary>
    private void ApplyFlowDirection()
    {
        RootGrid.FlowDirection = Localization.IsRightToLeft
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
    }

    public void ShowOobe()
    {
        if (_oobe is not null)
        {
            return;
        }

        if (Overlay.Visibility == Visibility.Visible)
        {
            CloseDetail();
        }

        _oobe = new OobeFlow(CloseOobe);
        Grid.SetRowSpan(_oobe, RootGrid.RowDefinitions.Count);
        RootGrid.Children.Add(_oobe);

        // The wizard has no background of its own — it floats on the same Mica as
        // the rest of the app. The shell content behind the overlay has to step
        // out of the way, or it would show through the transparent wizard — but
        // a visibility flip reads as a hard cut, so the shell dips out on a fast
        // fade that overlaps the wizard's own fade-in.
        Comp.Fade(NavView, 1, 0, 140, () => NavView.Visibility = Visibility.Collapsed);
        Comp.Fade(PageTitle, 1, 0, 140);
    }

    private void CloseOobe()
    {
        if (_oobe is null)
        {
            return;
        }

        AppSettings.SetOobeDone();
        RootGrid.Children.Remove(_oobe);
        _oobe = null;
        // the reverse cut: the shell returns on a fade instead of snapping back
        // the moment the wizard is gone
        NavView.Visibility = Visibility.Visible;
        PageTitle.Visibility = Visibility.Visible;
        Comp.Fade(NavView, 0, 1, 240);
        Comp.Fade(PageTitle, 0, 1, 240);
        Comp.Fade(ContentFrame, 0, 1, 280);

        // Focus falls back to the first focusable element (the pane toggle), which
        // paints the white system ring. Park it on the content frame instead — with
        // its own focus visual disabled, the hand-off is invisible.
        Queue(() =>
        {
            SuppressPaneToggleFocusRing();
            ContentFrame.IsTabStop = true;
            ContentFrame.UseSystemFocusVisuals = false;
            ContentFrame.Focus(FocusState.Programmatic);
        });
    }

    private void SuppressPaneToggleFocusRing()
    {
        // The template can carry more than one toggle button (pane header vs.
        // top), so kill the ring on every match rather than the first one.
        foreach (var candidate in FindDescendants<Button>(NavView, "PaneToggle"))
        {
            candidate.UseSystemFocusVisuals = false;
            candidate.FocusVisualPrimaryThickness = new Thickness(0);
            candidate.FocusVisualSecondaryThickness = new Thickness(0);
        }
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root, string nameFragment)
        where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && match.Name.Contains(nameFragment, StringComparison.Ordinal))
            {
                yield return match;
            }
            foreach (var nested in FindDescendants<T>(child, nameFragment))
            {
                yield return nested;
            }
        }
    }

    // ---- tray: resident icon, so a logon launch stays in the background ----

    private TrayIcon? _tray;
    private bool _exiting;

    private void SetupTray()
    {
        try
        {
            _tray = new TrayIcon
            {
                OpenRequested = RevealWithPolicy,
                ExitRequested = ExitFromTray,
                MenuRequested = ShowTrayMenu,
            };

            if (!_tray.Create())
            {
                App.DevLog("tray icon could not be added");
                return;
            }

            // AppWindow.Closing is the only cancellable close hook WinUI 3 gives
            // us; cancelling it keeps the process — and the poll — running.
            AppWindow.Closing += OnWindowClosing;
        }
        catch (Exception ex)
        {
            // the tray must never block or kill the shell
            App.DevLog("tray setup failed: " + ex.Message);
        }
    }

    /// <summary>Close button (or Alt+F4): hide into the tray instead of
    /// quitting, unless the exit came from the tray menu.</summary>
    private void OnWindowClosing(Microsoft.UI.Windowing.AppWindow sender,
                                 Microsoft.UI.Windowing.AppWindowClosingEventArgs e)
    {
        if (_exiting || _tray is null)
        {
            return;
        }

        e.Cancel = true;
        HideWindow();
    }

    /// <summary>Minimising counts as leaving the section; switching to another
    /// application does not (the window is still there, still unlocked).</summary>
    private void OnWindowActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState != WindowActivationState.Deactivated) return;
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (IsIconic(hwnd))
            {
                AccessControl.LockManagement();
            }
        }
        catch
        {
            // activation bookkeeping must never throw
        }
    }

    /// <summary>Background launch: the window is built but never shown.</summary>
    public void HideWindow()
    {
        // Closing/hiding counts as leaving: the Management section must not be
        // waiting unlocked when the window comes back.
        AccessControl.LockManagement();

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ShowWindow(hwnd, 0);   // SW_HIDE
        App.DevLog("window hidden (background)");
    }

    /// <summary>Shows the console again: SW_RESTORE for a minimised window,
    /// SW_SHOW for one hidden with SW_HIDE, then an explicit foreground push.
    /// While the console is disabled the request only refreshes the screen — the
    /// tray is not a way around the policy.</summary>
    public void RevealWindow()
    {
        if (Views.LockScreenHost.Wanted)
        {
            Views.LockScreenHost.Sync();
            App.DevLog("reveal refused: console is disabled");
            return;
        }

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ShowWindow(hwnd, IsIconic(hwnd) ? 9 : 5);
        SetForegroundWindow(hwnd);
        Activate();
        App.DevLog("window revealed");
    }

    /// <summary>
    /// "Open the console", behind the <see cref="Services.AccessControl.ActOpen"/>
    /// policy: the tray icon, a second launch, and every tray navigation row go
    /// through here. <see cref="RevealWindow"/> stays the raw show for the paths
    /// that are already inside the app.
    /// </summary>
    public void RevealWithPolicy()
    {
        _ = RevealWithPolicyAsync(null);
    }

    private async Task RevealWithPolicyAsync(string? nav)
    {
        // One prompt at a time: the tray can be clicked again while a
        // verification window is already asking.
        if (Views.AuthWindow.IsOpen) return;

        if (!await Views.AuthDialogs.RequireAsync(RootGrid.XamlRoot, Services.AccessControl.ActOpen))
        {
            return;
        }

        RevealWindow();
        if (nav is not null) NavigateTo(nav);
    }

    // ===================== tray menu =====================

    /// <summary>The one menu window, reused; rebuilt on every open so the labels
    /// follow the active language.</summary>
    private Views.TrayMenuWindow? _trayMenu;

    /// <summary>Tray right-click: a WinUI menu rather than the classic one, so
    /// the rows, their hover tint and the colours follow the app theme.</summary>
    private void ShowTrayMenu(Services.TrayIcon.RECT icon, int cursorX, int cursorY)
    {
        try
        {
            _trayMenu ??= new Views.TrayMenuWindow();
            _trayMenu.ItemClicked = OnTrayMenuItem;
            _trayMenu.ShowMenu(TrayMenuRows(),
                               icon.Left, icon.Top, icon.Right, icon.Bottom,
                               cursorX, cursorY);
        }
        catch (Exception ex)
        {
            // the tray must never die because the menu could not be drawn
            App.DevLog("tray menu failed: " + ex.Message);
        }
    }

    private static (string Tag, string Label)[] TrayMenuRows() => new[]
    {
        ("main", Localization.T("Tray_Main")),
        ("notis", Localization.T("Nav_Notifications")),
        ("settings", Localization.T("Nav_Settings")),
        ("about", Localization.T("Nav_About")),
        ("restart", Localization.T("Tray_Restart")),
        ("close", Localization.T("Tray_Close")),
    };

    private async void OnTrayMenuItem(string tag)
    {
        switch (tag)
        {
            case "notis":
                await RevealWithPolicyAsync("notis");
                break;
            case "settings":
                await RevealWithPolicyAsync("set");
                break;
            case "about":
                await RevealWithPolicyAsync("about");
                break;
            case "restart":
                App.Restart();
                break;
            case "close":
                await ExitWithAuthAsync();
                break;
            default:
                await RevealWithPolicyAsync(null);
                break;
        }
    }

    /// <summary>
    /// Tray "Exit" behind the access-control policy. The menu is taken down
    /// before the prompt so the dialog is not competing with a window that sits
    /// above everything, and the console is revealed behind it.
    /// </summary>
    private async Task ExitWithAuthAsync()
    {
        try
        {
            _trayMenu?.Close();
        }
        catch
        {
            // already gone
        }
        _trayMenu = null;

        RevealWindow();

        if (!await Views.AuthDialogs.RequireAsync(RootGrid.XamlRoot, Services.AccessControl.ActExit))
        {
            return;
        }

        ExitFromTray();
    }

    /// <summary>Tray "Exit": dispose the icon first, then close for real — the
    /// closing handler lets a flagged close through. Public because a restart
    /// has to come down the same way.</summary>
    public void ExitFromTray()
    {
        _exiting = true;
        // an open menu is its own window; left up it would keep the process alive
        try
        {
            _trayMenu?.Close();
        }
        catch
        {
            // already gone — nothing to do
        }
        _trayMenu = null;
        _tray?.Dispose();
        _tray = null;

        // Stop the clocks before the window goes. A poll that lands while the
        // tree is being torn down touches bindings that no longer exist, and
        // WinUI answers that with a stowed exception (0xc000027b) rather than a
        // managed one — no dialog, no crash log, just a process that vanishes
        // when the user asks it to quit.
        try { _timer.Stop(); } catch { }
        try { _lockWatch?.Stop(); } catch { }
        _lockWatch = null;

        App.DevLog("exit requested from the tray menu");
        Close();
    }

    /// <summary>Poll wrapper: refreshes the view model, then keeps the tray tip
    /// in step with the engine state.</summary>
    private async Task PollAsync()
    {
        if (_polling)
        {
            return; // a slow sweep must not pile ticks on top of itself
        }

        // A sweep that outlives the window would touch a torn-down tree.
        if (_exiting)
        {
            return;
        }

        _polling = true;
        try
        {
            await Vm.RefreshAsync();
            _tray?.SetProtectionState(Vm.IsConnected, Vm.ProtectionStatus);
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>Guards the poll loop from overlapping sweeps (a 10-port probe can
    /// outlive the 1.5 s tick, and piled-up sweeps starve the UI thread).</summary>
    private bool _polling;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    private static void Queue(Action action)
        => Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
               .TryEnqueue(() => action()); // TryEnqueue wants a DispatcherQueueHandler, not Action

    /// <summary>
    /// Sizes the window in device-independent pixels and centres it on the
    /// monitor that owns it, clamped to the work area so it never opens larger
    /// than the screen.
    /// </summary>
    private void SizeAndCentre(int dipWidth, int dipHeight)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            double scale = GetDpiForWindow(hwnd) / 96.0;
            if (scale <= 0) scale = 1;

            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
            var work = area.WorkArea;

            int width = Math.Min((int)Math.Round(dipWidth * scale), work.Width - 40);
            int height = Math.Min((int)Math.Round(dipHeight * scale), work.Height - 40);
            // keep the shell usable even on tiny screens
            width = Math.Max(width, (int)Math.Round(980 * scale));
            height = Math.Max(height, (int)Math.Round(640 * scale));

            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                work.X + (work.Width - width) / 2,
                work.Y + (work.Height - height) / 2,
                width,
                height));
        }
        catch
        {
            // sizing is cosmetic; never block startup on it
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 860));
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>Applies the saved / chosen light-dark mode to the whole shell.</summary>
    public void ApplyThemeMode(ThemeMode mode)
    {
        Palette.ForceDark = mode switch
        {
            ThemeMode.Light => false,
            ThemeMode.Dark => true,
            _ => null,
        };

        // Assigning RequestedTheme raises ActualThemeChanged synchronously, which
        // re-pins ForceDark from the resolved theme — the same value for Follow.
        // The mapping comes from ShellTheme so dialogs, which are not children of
        // this grid and cannot inherit it, read the same mode.
        RootGrid.RequestedTheme = ShellTheme.Resolve(mode);
    }

    /// <summary>
    /// Re-pins the solid background used when no system backdrop is active.
    /// Runs on light/dark flips, deferred off the event callback; it only
    /// touches an element brush, never the window's SystemBackdrop.
    /// </summary>
    private void RefreshNoBackdropFill()
    {
        if (AppSettings.Backdrop == BackdropKind.None)
        {
            RootGrid.Background = Palette.Brush("SolidBg");
        }
    }

    /// <summary>
    /// Window background material: Mica, Mica Alt, one of the acrylic blurs, or
    /// no backdrop at all (a plain solid fill). Swap is live — SystemBackdrop
    /// accepts a new value while the window is visible.
    /// </summary>
    public void ApplyBackdrop(BackdropKind kind)
    {
        try
        {
            switch (kind)
            {
                case BackdropKind.MicaAlt:
                    SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop
                    {
                        Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.BaseAlt,
                    };
                    break;
                case BackdropKind.Acrylic:
                    // This WinAppSDK projection exposes only the standard acrylic
                    // (DesktopAcrylicBackdrop has no Kind property here), so "thin"
                    // acrylic would need a hand-rolled DesktopAcrylicController.
                    SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();
                    break;
                case BackdropKind.None:
                    SystemBackdrop = null;
                    break;
                default:
                    SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop
                    {
                        Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base,
                    };
                    break;
            }
        }
        catch
        {
            // A backdrop that refuses to apply must never take the console
            // down with it (the saved settings could then brick every launch).
            // Degrade to the plain solid fill instead.
            kind = BackdropKind.None;
            SystemBackdrop = null;
        }

        // "Bg" is transparent so the backdrop shows through the shell; with no
        // backdrop the window would render black, so pin the solid fill instead.
        RootGrid.Background = kind == BackdropKind.None
            ? Palette.Brush("SolidBg")
            : Palette.Brush("Bg");
    }

    // WinUI paints the caption buttons from the *system* theme — not from
    // RequestedTheme, and not from our theme dictionaries. Left alone, a dark OS
    // over a light bar (or the reverse) renders three invisible buttons. So they
    // are coloured from whichever theme is actually in effect, and re-coloured
    // whenever the OS flips themes underneath a running app.
    private void ConfigureCaptionButtons()
    {
        RootGrid.ActualThemeChanged += (s, e) =>
        {
            // Keep the code-behind palette in lockstep with the XAML one; rows
            // built with Palette.Brush read this rather than guessing the OS.
            if (RootGrid.ActualTheme is ElementTheme.Light or ElementTheme.Dark)
            {
                Palette.ForceDark = RootGrid.ActualTheme == ElementTheme.Dark;
            }

            ReloadChrome();
        };

        // ActualThemeChanged does not always fire on an OS-level switch, so keep
        // a direct eye on the system colour values as well.
        try
        {
            var uiSettings = new Windows.UI.ViewManagement.UISettings();
            uiSettings.ColorValuesChanged += (s, e) =>
                Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
                    .TryEnqueue(ApplyCaptionTheme);
        }
        catch
        {
            // UISettings is a nicety; ActualThemeChanged is the primary path
        }

        ApplyCaptionTheme();
    }

    private void ApplyCaptionTheme()
    {
        Windows.UI.Color Rgb(byte r, byte g, byte b) => Windows.UI.Color.FromArgb(255, r, g, b);
        var dark = IsDarkTheme();

        var tb = AppWindow.TitleBar;
        tb.BackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
        tb.ButtonBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
        tb.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);

        if (dark)
        {
            tb.ButtonForegroundColor = Rgb(0xF3, 0xF3, 0xF3);
            tb.ButtonInactiveForegroundColor = Rgb(0x8A, 0x8A, 0x8A);
            tb.ButtonHoverForegroundColor = Rgb(0xF3, 0xF3, 0xF3);
            tb.ButtonPressedForegroundColor = Rgb(0xF3, 0xF3, 0xF3);
            tb.ButtonHoverBackgroundColor = Rgb(0x33, 0x33, 0x33);
            tb.ButtonPressedBackgroundColor = Rgb(0x3F, 0x3F, 0x3F);
        }
        else
        {
            tb.ButtonForegroundColor = Rgb(0x1F, 0x29, 0x37);
            tb.ButtonInactiveForegroundColor = Rgb(0x9C, 0xA3, 0xAF);
            tb.ButtonHoverForegroundColor = Rgb(0x1F, 0x29, 0x37);
            tb.ButtonPressedForegroundColor = Rgb(0x1F, 0x29, 0x37);
            tb.ButtonHoverBackgroundColor = Rgb(0xE3, 0xE8, 0xEF);
            tb.ButtonPressedBackgroundColor = Rgb(0xCB, 0xD5, 0xE1);
        }
    }

    // Pages assemble part of their tree in code, and the row objects capture
    // brush instances (and now localized strings) at construction time.
    // ThemeResource only re-resolves what the XAML compiler wired up, so a live
    // theme or language switch needs an explicit rebuild.
    public void ReloadChrome()
    {
        // A translated overlay would keep its old labels, so dismiss it.
        if (Overlay.Visibility == Visibility.Visible)
        {
            CloseDetail();
        }

        ApplyCaptionTheme();
        Vm.Invalidate();
        _ = Vm.RefreshAsync();

        // Re-entering the same page (theme/accent/language change) is a swap,
        // not a navigation: SuppressNavigationTransitionInfo keeps the platform
        // entrance from replaying over an already drawn page.
        if (ContentFrame.Content?.GetType() is { } type)
        {
            ContentFrame.Navigate(type, null, new SuppressNavigationTransitionInfo());
            ContentFrame.BackStack.Clear();
        }

        UpdatePageTitle();
    }

    /// <summary>
    /// The shell header is the only page title: one line at the top of the
    /// content column, the way every WinUI 3 navigation app does it. No page
    /// draws a second one, so there is nothing to hide, fade, or size around
    /// before a navigation — which is also what used to make the toolbox page
    /// flash in a header-height too low.
    /// </summary>
    private void UpdatePageTitle()
    {
        if (PageTitle is null) return;

        PageTitle.Text = TitleKeys.TryGetValue(_currentTag, out var key)
            ? Localization.T(key)
            : Localization.T("Nav_Dashboard");
    }

    private bool IsDarkTheme()
    {
        if (RootGrid.ActualTheme == ElementTheme.Dark)
        {
            return true;
        }

        if (RootGrid.ActualTheme == ElementTheme.Light)
        {
            return false;
        }

        // ElementTheme.Default: the element hasn't resolved yet, ask the OS.
        var settings = new Windows.UI.ViewManagement.UISettings();
        var bg = settings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
        return (bg.R + bg.G + bg.B) < 384;
    }

    public static MainWindow? Shell { get; private set; }

    public ConsoleViewModel Vm { get; }

    // ===================== navigation =====================

    /// <summary>Opens the hidden developer page (About-page logo, six taps).
    /// The nav highlight stays on About on purpose: this is an About subpage,
    /// not a shell destination.</summary>
    public void ShowDevPage()
    {
        // The easter egg already refuses in a restricted region; this is the
        // backstop for any other way in (a restored window, a stale tag). One
        // check at the only door is better than a check on every control inside.
        if (RegionPolicy.CurrentLacks(Capability.DeveloperOptions))
        {
            App.DevLog("dev page refused by region policy");
            return;
        }

        App.DevLog("developer mode unlocked");
        NavigateTo("dev");
    }

    /// <summary>Back out of the developer page to About.</summary>
    public void ReturnToAbout() => NavigateTo("about");

    /// <summary>Restarts the refresh timer on the newly chosen interval. The
    /// timer keeps its tick handler; only the period changes.</summary>
    public void ApplyPollInterval()
    {
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(AppSettings.PollIntervalMs);
        _timer.Start();
        App.DevLog($"poll interval = {AppSettings.PollIntervalMs} ms");
    }

    private async void OnNavSelectionChanged(NavigationView sender,
                                             NavigationViewSelectionChangedEventArgs e)
    {
        // Restoring the selection after a refused navigation raises this event
        // again; that second pass must not try to navigate a second time.
        if (_navGating)
        {
            return;
        }

        if (e.SelectedItem is NavigationViewItem { Tag: string tag })
        {
            if (!await PageGateAsync(tag))
            {
                RestoreNavSelection();
                return;
            }

            NavigateTo(tag);
        }
    }

    /// <summary>
    /// True when the destination may be opened. The developer-mode tools hang
    /// off the developer page but carry their own locks, so a policy can allow
    /// the list and still stop someone at one tool.
    /// </summary>
    private async Task<bool> PageGateAsync(string tag)
    {
        var action = Services.AccessControl.ActionForPage(tag);
        if (action is null) return true;

        return await Views.AuthDialogs.RequireAsync(RootGrid.XamlRoot, action);
    }

    /// <summary>
    /// Puts the sidebar back where it was after a refused navigation. The tool
    /// sub-pages have no row of their own — they live in the developer mode
    /// page, which is itself an About subpage, so they restore to About.
    /// </summary>
    private void RestoreNavSelection()
    {
        var wanted = _currentTag.StartsWith("tool-", StringComparison.Ordinal) ? "about" : _currentTag;

        foreach (var item in NavItems())
        {
            if (item.Tag is not string tag || tag != wanted) continue;

            _navGating = true;
            try
            {
                NavView.SelectedItem = item;
            }
            finally
            {
                _navGating = false;
            }
            return;
        }
    }

    private IEnumerable<NavigationViewItem> NavItems()
    {
        foreach (var item in NavView.MenuItems)
        {
            if (item is NavigationViewItem nav) yield return nav;
        }

        foreach (var item in NavView.FooterMenuItems)
        {
            if (item is NavigationViewItem nav) yield return nav;
        }
    }

    private bool _navGating;

    /// <summary>
    /// Opens a page that has no nav item of its own — the developer-mode tools
    /// are reached through the developer page, so the pane keeps highlighting
    /// the section the user came from instead of jumping to a row that does
    /// not exist.
    /// </summary>
    public async void OpenTag(string tag)
    {
        // A tool page reached from the developer card still has to answer to
        // its own lock, otherwise the page-level policy is decoration.
        var action = Services.AccessControl.ActionForPage(tag);
        if (action is not null
            && !await Views.AuthDialogs.RequireAsync(RootGrid.XamlRoot, action))
        {
            return;
        }

        NavigateTo(tag);
    }

    /// <summary>Reads "--goto:&lt;tag&gt;" from the command line; null when absent
    /// or the tag is unknown. Used by screenshot probes.</summary>
    private static string? GotoTagFromArgs()
    {
        var args = System.Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.StartsWith("--goto:", System.StringComparison.OrdinalIgnoreCase))
            {
                var tag = a["--goto:".Length..].Trim();
                if (TitleKeys.ContainsKey(tag))
                {
                    return tag;
                }
            }
        }
        return null;
    }

    private void NavigateTo(string tag)
    {
        // IsChecked="True" on the Dashboard button raises Checked while XAML is
        // still being parsed; ContentFrame/PageTitle don't exist yet.
        if (ContentFrame is null || PageTitle is null)
        {
            return;
        }

        var page = tag switch
        {
            "dash" => typeof(DashboardPage),
            "notis" => typeof(NotificationsPage),
            "events" => typeof(EventsPage),
            "inter" => typeof(InterceptionsPage),
            "set" => typeof(SettingsPage),
            "chains" => typeof(ChainsPage),
            "logs" => typeof(LogsPage),
            "about" => typeof(AboutPage),
            "cloud" => typeof(CloudScanPage),
            "quar" => typeof(QuarantinePage),
            "cleanup" => typeof(CleanupPage),
            "boost" => typeof(BoostPage),
            "tool-autorun" => typeof(AutorunToolPage),
            "tool-uninstall" => typeof(UninstallToolPage),
            "tool-device" => typeof(DevicePopupToolPage),
            "dev" => typeof(DevPage),
            _ => typeof(DashboardPage),
        };

        var newTag = TitleKeys.ContainsKey(tag) ? tag : "dash";
        _currentTag = newTag;
        UpdatePageTitle();

        if (ContentFrame.Content?.GetType() == page)
        {
            return;
        }

        ContentFrame.Navigate(page);
    }

    private void OnFrameNavigated(object sender, NavigationEventArgs e)
    {
        // A verification belongs to the page it was raised on: switching pages is
        // the lock. This also covers the gated actions outside Settings (open a
        // program, exit, reset) — they must not inherit a session raised on the
        // page the user has already left.
        AccessControl.CloseSessions();

        // Leaving Settings re-locks the Management section. The page's own
        // Unloaded event is not dependable inside a Frame (a page that was
        // never fully unloaded keeps its state), so hook the navigation itself.
        if (e.SourcePageType == typeof(SettingsPage) && e.Content is not SettingsPage)
        {
            AccessControl.LockManagement();
        }

        // The page itself needs no entrance: the Frame's NavigationThemeTransition
        // owns that, on the platform's own curve and timing.
    }

    // ===================== notification detail =====================

    public void ShowNotificationDetail(NotificationRow row)
    {
        _detailRow = row;
        _interRow = null;
        ShowCard(DetailCard);

        DetailTitle.Text = row.Title;
        DetailTime.Text = row.Time;
        DetailBody.Text = row.Body;
        DetailName.Text = string.IsNullOrEmpty(row.Item.Name) ? "-" : row.Item.Name!;
        DetailPid.Text = row.Pid > 0 ? row.Pid.ToString() : "-";
        DetailPath.Text = string.IsNullOrEmpty(row.Item.Path) ? "-" : row.Item.Path!;
        // fresh Path per detail view: a Geometry cannot be shared by two Paths
        DetailIconHost.Content = Icons.Create(row.IconKey, row.IconStroke, 18);
        DetailChip.Background = row.ChipBackground;
        DetailCmd.Text = S("Detail_Loading");

        if (row.Pid <= 0)
        {
            SetStatus(S("Detail_NoPid"), "PillExitBg", "Muted");
            DetailCmd.Text = S("Detail_Unavailable");
            NetList.Children.Clear();
            NetEmpty.Text = S("Detail_NoConnections");
            NetEmpty.Visibility = Visibility.Visible;
        }
        else
        {
            SetStatus(S("Detail_Checking"), "PillOkBg", "Ok");
            NetEmpty.Text = S("Detail_Loading");
            NetEmpty.Visibility = Visibility.Visible;
            _ = LoadDetailProcAsync(row);
        }

        ShowCard(DetailCard);
    }

    // ===================== interception detail =====================

    /// <summary>
    /// Fills the second sheet and shows it. Everything here is already in the
    /// row — the point is that the table trims the path and folds the confidence
    /// into the threat line, so this is the only place both are readable.
    /// </summary>
    public void ShowInterceptionDetail(InterceptionRow row)
    {
        _interRow = row;
        _detailRow = null;

        InterTitle.Text = row.Name;
        InterTime.Text = row.Time;
        InterType.Text = row.Type;
        InterThreat.Text = row.ThreatLine;
        // The engine sends a score ("0.97"), the cloud guard sends its verdict
        // token ("Clean") in the same field. Only the score is a confidence —
        // printing "Clean" under that label reads as a contradiction.
        var conf = row.Item.Confidence;
        var showConf = !string.IsNullOrWhiteSpace(conf) && char.IsDigit(conf![0]);
        InterConfidence.Text = showConf ? conf! : "-";
        InterConfidence.Visibility = showConf ? Visibility.Visible : Visibility.Collapsed;
        InterConfidenceLabel.Visibility = InterConfidence.Visibility;
        InterPath.Text = row.Path;

        InterActionText.Text = row.ActionLabel;
        InterActionText.Foreground = row.ActionForeground;
        InterActionPill.Background = row.ActionBackground;
        InterChip.Background = row.ActionBackground;
        // fresh Path per view: a Geometry cannot be shared between two Paths
        InterIconHost.Content = Icons.Create(row.IconKey, row.ActionForeground, 18);

        ShowCard(InterDetailCard);
    }

    /// <summary>
    /// Opens <paramref name="card"/> and dims the shell behind it. Both cards
    /// share the overlay, so the one that is not wanted is hidden first: a
    /// notification detail left visible under an interception sheet would show
    /// through the moment the new card is shorter.
    /// </summary>
    private void ShowCard(Border card)
    {
        foreach (var other in new[] { DetailCard, InterDetailCard, ChainCard })
        {
            other.Visibility = ReferenceEquals(other, card) ? Visibility.Visible : Visibility.Collapsed;
        }

        _activeCard = card;
        Overlay.Visibility = Visibility.Visible;
        EnsureDetailShadow();
        PlayOverlayIn();
    }

    /// <summary>Platform drop shadow under the open sheet. The cards cast onto
    /// ShadowCatcher — a ThemeShadow receiver may not be an ancestor of the
    /// element casting the shadow, so the shell grid itself cannot do it. A
    /// small Z lift is what makes the shadow read at all.</summary>
    private bool _shadowWired;

    private void EnsureDetailShadow()
    {
        if (_shadowWired) return;
        _shadowWired = true;

        try
        {
            var shadow = new Microsoft.UI.Xaml.Media.ThemeShadow();
            shadow.Receivers.Add(ShadowCatcher);
            foreach (var c in new[] { DetailCard, InterDetailCard, ChainCard })
            {
                c.Shadow = shadow;
                // The shadow's distance is the element's Translation.Z; the
                // same channel Comp.SlideFadeX animates, set statically here.
                Microsoft.UI.Xaml.Hosting.ElementCompositionPreview
                    .SetIsTranslationEnabled(c, true);
                Microsoft.UI.Xaml.Hosting.ElementCompositionPreview
                    .GetElementVisual(c)
                    .Properties.InsertVector3("Translation",
                        new System.Numerics.Vector3(0, 0, 48));
            }
        }
        catch
        {
            // shadow is cosmetic; the sheets work without it
        }
    }

    // ===================== attack chain viewer =====================

    /// <summary>
    /// Opens the engine's HTML report inside the console instead of handing it
    /// to the default browser. Same URL the row used to launch — only the
    /// surface changed, so an engine that serves the report keeps working.
    /// </summary>
    public async void ShowChainReport(ChainRow row)
    {
        _chainRow = row;
        _detailRow = null;
        _interRow = null;

        ChainTitle.Text = row.File;
        ChainSubtitle.Text = row.Mtime;
        ChainIconHost.Content = Icons.Create("IconLink", Palette.Brush("Accent"), 18);

        ChainSpin.Visibility = Visibility.Visible;
        ChainSpin.IsActive = true;
        ChainError.Visibility = Visibility.Collapsed;
        ChainState.Visibility = Visibility.Visible;

        // The card has to be on screen before the control can initialise: the
        // WebView2 needs a XamlRoot, and a collapsed element has none.
        SwapBackdropForWebView(true);
        ShowCard(ChainCard);

        // Flat fill behind the page until it paints, in the panel's own tone:
        // WebView2 defaults to white, which flashes in the dark theme.
        ChainView.DefaultBackgroundColor = ShellTheme.IsDark()
            ? Windows.UI.Color.FromArgb(0xFF, 0x20, 0x20, 0x22)
            : Windows.UI.Color.FromArgb(0xFF, 0xF7, 0xF7, 0xF9);

        var url = Vm.ApiBaseUrl.TrimEnd('/') + "/chain/" + Uri.EscapeDataString(row.File);
        try
        {
            await ChainView.EnsureCoreWebView2Async();
            ChainView.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            // No WebView2 runtime, or the control could not be hosted. Say so
            // and leave the browser button as the way out.
            App.DevLog("chain viewer: webview2 unavailable — " + ex.Message);
            ShowChainError(S("Chain_Error"));
        }
    }

    private void OnChainNavigationCompleted(
        Microsoft.UI.Xaml.Controls.WebView2 sender,
        Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs args)
    {
        if (!args.IsSuccess)
        {
            ShowChainError(S("Chain_Error"));
            return;
        }

        ChainSpin.IsActive = false;
        ChainSpin.Visibility = Visibility.Collapsed;
        ChainState.Visibility = Visibility.Collapsed;
    }

    private void ShowChainError(string message)
    {
        ChainSpin.IsActive = false;
        ChainSpin.Visibility = Visibility.Collapsed;
        ChainError.Text = message;
        ChainError.Visibility = Visibility.Visible;
        ChainState.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// True while the shell borrowed acrylic because a WebView2 was on screen.
    /// </summary>
    private bool _backdropSwapped;

    /// <summary>
    /// Mica and a live WebView2 in the same window do not get along: on Windows
    /// App SDK 1.8 the browser surface paints far outside its card (a torn white
    /// wedge), while DesktopAcrylic and "no backdrop" both render correctly. The
    /// report therefore borrows acrylic for as long as it is open, and the
    /// window gets the user's real choice back when the sheet closes.
    /// </summary>
    private void SwapBackdropForWebView(bool on)
    {
        if (on)
        {
            if (AppSettings.Backdrop is BackdropKind.Mica or BackdropKind.MicaAlt)
            {
                SystemBackdrop = new DesktopAcrylicBackdrop();
                _backdropSwapped = true;
            }
            return;
        }

        if (_backdropSwapped)
        {
            _backdropSwapped = false;
            ApplyBackdrop(AppSettings.Backdrop);
        }
    }

    private async void OnChainOpenBrowser(object sender, RoutedEventArgs e)
    {
        if (_chainRow is null)
        {
            return;
        }

        var url = Vm.ApiBaseUrl.TrimEnd('/') + "/chain/" + Uri.EscapeDataString(_chainRow.File);
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(url));
        }
        catch
        {
            // no browser handler; the report stays listed
        }
    }

    /// <summary>
    /// Selects the file in Explorer (falls back to its folder when the file is
    /// already gone, which is the normal case for a quarantined one). Best
    /// effort: a failure here must not take the sheet down with it.
    /// </summary>
    private void OnRevealInterPath(object sender, RoutedEventArgs e)
    {
        var path = _interRow?.Item.Path;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"")
                {
                    UseShellExecute = true,
                });
                return;
            }

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            }
            else
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"")
                {
                    UseShellExecute = true,
                });
            }
        }
        catch
        {
            // nothing to open: leave the sheet as it is
        }
    }

    private async Task LoadDetailProcAsync(NotificationRow row)
    {
        var proc = await Vm.GetProcAsync(row);
        if (!ReferenceEquals(_detailRow, row))
        {
            return; // user opened another notification meanwhile
        }

        if (proc is null)
        {
            SetStatus(S("Detail_QueryFailed"), "PillExitBg", "Muted");
            DetailCmd.Text = S("Detail_Unavailable");
            NetEmpty.Text = S("Detail_NoConnections");
            return;
        }

        SetStatus(S(proc.Alive ? "Detail_Running" : "Detail_Exited"),
            proc.Alive ? "PillOkBg" : "PillExitBg",
            proc.Alive ? "Ok" : "Muted");

        if (proc.Name is { Length: > 0 } name && DetailName.Text == "-")
        {
            DetailName.Text = name;
        }
        if (proc.Path is { Length: > 0 } path && DetailPath.Text == "-")
        {
            DetailPath.Text = path;
        }
        DetailCmd.Text = string.IsNullOrEmpty(proc.Cmdline)
            ? S("Detail_Unavailable")
            : proc.Cmdline!;

        NetList.Children.Clear();
        if (proc.Net is { Count: > 0 })
        {
            foreach (var c in proc.Net)
            {
                NetList.Children.Add(MakeNetRow(c));
            }
            NetEmpty.Visibility = Visibility.Collapsed;
        }
        else
        {
            NetEmpty.Text = S("Detail_NoConnections");
            NetEmpty.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Short alias for the localized string lookup used in this file.</summary>
    private static string S(string key) => Localization.T(key);

    private static Grid MakeNetRow(Models.NetConn c)
    {
        var grid = new Grid { Padding = new Thickness(0, 6, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });

        string[] values = { c.Proto ?? "-", c.Local ?? "-", c.Remote ?? "-", c.State ?? "-" };
        for (int i = 0; i < values.Length; i++)
        {
            var tb = new TextBlock
            {
                Text = values[i],
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                FontSize = 12,
                Foreground = Palette.Brush("Text"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(tb, i);
            grid.Children.Add(tb);
        }
        return grid;
    }

    private void SetStatus(string text, string pillBgKey, string pillFgKey)
    {
        DetailStatusText.Text = text;
        DetailStatusPill.Background = Palette.Brush(pillBgKey);
        DetailStatusText.Foreground = Palette.Brush(pillFgKey);
    }

    private void OnCloseDetail(object sender, RoutedEventArgs e) => CloseDetail();

    private bool _closingDetail;

    private void CloseDetail()
    {
        if (Overlay.Visibility != Visibility.Visible || _closingDetail)
        {
            return;
        }

        // Quick dissolve instead of an instant vanish: the card shrinks a touch
        // while the whole overlay fades. A reopen during the run cancels it.
        // Whichever card is up gets the animation — the other one is collapsed
        // and animating it would leave a stale scale behind for the next open.
        _closingDetail = true;
        var card = _activeCard ?? DetailCard;
        if (!ReferenceEquals(card, ChainCard))
        {
            Comp.ScaleIn(card, 1f, 0.98f, 120,
                new Vector2(0.5f, 0f), new Vector2(0.8f, 0.4f));
        }
        Comp.Fade(Overlay, 1, 0, 120, () =>
        {
            if (!_closingDetail)
            {
                return; // reopened meanwhile — leave the overlay alone
            }

            _closingDetail = false;
            _detailRow = null;
            _interRow = null;
            _chainRow = null;
            Overlay.Visibility = Visibility.Collapsed;
            Overlay.Opacity = 1;
            SwapBackdropForWebView(false);
            foreach (var c in new[] { DetailCard, InterDetailCard, ChainCard })
            {
                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview
                    .GetElementVisual(c);
                visual.StopAnimation("Scale");
                visual.Scale = System.Numerics.Vector3.One;
            }
        });
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // the wizard is deliberately modal: keys must not reach the shell below
        if (_oobe is not null)
        {
            return;
        }

        if (e.Key == VirtualKey.Escape && Overlay.Visibility == Visibility.Visible)
        {
            CloseDetail();
            e.Handled = true;
        }
    }

    private void OnOverlayPressed(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Overlay))
        {
            CloseDetail();
        }
    }

    // ===================== animations =====================
    //
    // All shell motion is composition-driven (render thread); see Services/Comp.
    // XAML storyboards made the same moves stutter whenever the UI thread was
    // busy rebuilding pages or polling the endpoint service.

    private void PlayOverlayIn()
    {
        var card = _activeCard ?? DetailCard;
        _closingDetail = false;
        Comp.Fade(Overlay, 0, 1, 180);

        // WebView2 is a composition island: scaling or sliding its ancestor
        // makes the surface spill out of the card's clip (a torn white edge,
        // which stayed behind even after the animation finished). The chain card
        // therefore just fades in with the dimmer.
        if (ReferenceEquals(card, ChainCard))
        {
            return;
        }

        Comp.FadeSlide(card, 1, 1, 10, 0, 220,
            new Vector2(0.2f, 0.8f), new Vector2(0.3f, 1.15f));
        Comp.ScaleIn(card, 0.94f, 1f, 220,
            new Vector2(0.2f, 0.8f), new Vector2(0.3f, 1.15f));
    }

    // ===================== cloud scan toast =====================
    //
    // One frameless always-on-top window at the bottom-right serves every
    // active scan; it closes itself when the last scan ends.

    private Views.CloudScanToast? _scanToast;
    private DateTime _lastToastDemo = DateTime.MinValue;

    private void OnCloudScanStarted(string fileName)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                _scanToast ??= new Views.CloudScanToast();
                _scanToast.ShowScan(fileName);
            }
            catch (Exception ex)
            {
                App.DevLog("scan toast failed: " + ex.Message);
            }
        });
    }

    private void OnCloudScanProgress(string fileName, double fraction)
    {
        DispatcherQueue.TryEnqueue(() => _scanToast?.UpdateProgress(fileName, fraction));
    }

    private void OnCloudScanEnded(string verdict)
    {
        DispatcherQueue.TryEnqueue(() => _scanToast?.EndScan(verdict));
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _toastDemo;
    private bool _toastDemoBusy;

    /// <summary>
    /// Runs a scan the user asked for from Explorer's context menu. It goes
    /// through the download pipeline, so the file is locked while the engine
    /// looks at it, the verdict lands in the report and the configured policy
    /// applies — and the toast picks it up from the same events a download
    /// would raise, which is the whole point: one way to report a scan.
    /// </summary>
    public void ScanFromShell(string path)
    {
        App.DevLog("shell scan requested for " + path);
        _ = Services.DownloadGuard.ScanFileAsync(path);
    }

    /// <summary>
    /// Developer preview for the download-guard toast: reuses the very same
    /// window the guard uses, ramps the bar over ~2.7s and then reports a
    /// verdict — clean or malicious — so both result states can be judged
    /// without downloading anything. If a real scan is running the demo still
    /// balances its own +1/−1 on the active counter, so the toast never closes
    /// early on the guard.
    /// </summary>
    public bool PlayScanToastDemo(bool threat)
    {
        // UI automation re-fires Invoke on this button from time to time; a
        // second trigger during the run (or during the verdict dwell) would
        // yank the toast back to its scanning state mid-verdict. Two seconds
        // of debounce keeps the preview a single clean gesture.
        if (_toastDemoBusy || DateTime.UtcNow - _lastToastDemo < TimeSpan.FromSeconds(2))
        {
            return false;
        }

        const string demoName = "SevenEndpoint-demo-setup.exe";
        try
        {
            _scanToast ??= new Views.CloudScanToast();
            _scanToast.ShowScan(demoName);
        }
        catch (Exception ex)
        {
            App.DevLog("scan toast preview failed: " + ex.Message);
            return false;
        }

        _lastToastDemo = DateTime.UtcNow;
        _toastDemoBusy = true;
        const int steps = 24;
        var step = 0;
        var timer = DispatcherQueue.CreateTimer();
        _toastDemo = timer;
        timer.Interval = TimeSpan.FromMilliseconds(110);
        timer.Tick += (t, e) =>
        {
            step++;
            if (step >= steps)
            {
                t.Stop();
                _toastDemo = null;
                _toastDemoBusy = false;
                // The verdict is held on screen for 8s by the toast itself,
                // then it slides out to the left.
                _scanToast?.EndScan(threat ? "malware" : "clean");
                return;
            }
            _scanToast?.UpdateProgress(demoName, step / (double)steps);
        };
        timer.Start();
        return true;
    }

    // ===================== cloud threat prompt =====================
    //
    // The download guard raises one event per malicious file; ContentDialog
    // refuses to overlap on one XamlRoot, so prompts wait in a queue and are
    // answered strictly in order. The file stays locked either way — the user
    // picks "recycle" or "keep locked", never "open".

    private readonly Queue<CloudScanRecord> _cloudThreatQueue = new();
    private bool _cloudThreatShowing;

    private void OnCloudThreatDetected(CloudScanRecord record)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _cloudThreatQueue.Enqueue(record);
            _ = ShowNextCloudThreatAsync();
        });
    }

    private async Task ShowNextCloudThreatAsync()
    {
        if (_cloudThreatShowing || _cloudThreatQueue.Count == 0) return;
        if (Content?.XamlRoot is null) return;

        _cloudThreatShowing = true;
        try
        {
            while (_cloudThreatQueue.Count > 0)
            {
                var record = _cloudThreatQueue.Dequeue();
                var score = record.Score is null ? "-" : System.Math.Round(record.Score.Value).ToString("0");
                var dlg = new ContentDialog
                {
                    Title = Localization.T("Cloud_DialogTitle"),
                    Content = string.Format(Localization.T("Cloud_DialogBody"), record.Name, score),
                    PrimaryButtonText = Localization.T("Cloud_Remove"),
                    SecondaryButtonText = Localization.T("Cloud_Keep"),
                    XamlRoot = Content.XamlRoot,
                };
                ShellTheme.ApplyTo(dlg);
                var choice = await dlg.ShowAsync();
                // Only an explicit "remove" disposes of the file; closing the
                // dialog keeps it locked, same as "keep".
                Services.DownloadGuard.ResolveThreat(
                    record.Path + Services.DownloadGuard.LockSuffix,
                    choice == ContentDialogResult.Primary);
            }
        }
        finally
        {
            _cloudThreatShowing = false;
        }
    }
}
