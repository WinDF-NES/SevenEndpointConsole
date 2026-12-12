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
        ["perm"] = "Nav_Perm",
        ["notis"] = "Nav_Notifications",
        ["events"] = "Nav_Events",
        ["inter"] = "Nav_Interceptions",
        ["set"] = "Nav_Settings",
        ["chains"] = "Nav_AttackChains",
        ["logs"] = "Nav_Logs",
        ["fleet"] = "Nav_Fleet",
        ["about"] = "Nav_About",
        ["scan"] = "Nav_Scan",
        ["cloud"] = "Nav_CloudScan",
        ["quar"] = "Nav_Quarantine",
        ["cleanup"] = "Nav_Cleanup",
        ["boost"] = "Nav_Boost",
        ["tool-autorun"] = "Tool_AutorunTitle",
        ["tool-uninstall"] = "Tool_UninstallTitle",
        ["dev"] = "Dev_Title",
        ["store"] = "Nav_PluginStore",
        ["plugins"] = "Nav_PluginManage",
    };

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;

    /// <summary>Plugin changes made in this session that need a full restart to
    /// take effect everywhere (the shell already applies most overlays live).
    /// Counted per successful operation; shown as a pinned rail button after
    /// the user chooses "later" in the restart prompt.</summary>
    private int _pendingRestartChanges;
    private bool _restartPromptOpen;

    /// <summary>Called by the plugin store / manager after every successful
    /// install, uninstall, enable or disable. Shows the restart prompt once at
    /// a time; "later" leaves the count pinned in the sidebar.</summary>
    public void NotifyPluginChanged()
    {
        _pendingRestartChanges++;
        UpdatePendingRestartUi();
        if (_restartPromptOpen) return;
        _ = PromptRestartAsync();
    }

    private void UpdatePendingRestartUi()
    {
        if (PendingRestartItem is null) return;
        PendingRestartItem.Visibility = _pendingRestartChanges > 0
            ? Visibility.Visible : Visibility.Collapsed;
        PendingRestartCount.Text = _pendingRestartChanges.ToString();
        PendingRestartLabel.Text = Localization.T("Plug_RestartPending");
    }

    private async Task PromptRestartAsync()
    {
        _restartPromptOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = Localization.T("Plug_RestartTitle"),
                Content = Localization.T("Plug_RestartBody"),
                PrimaryButtonText = Localization.T("Plug_RestartNow"),
                CloseButtonText = Localization.T("Plug_RestartLater"),
                DefaultButton = ContentDialogButton.Close,
            };
            ShellTheme.ApplyTo(dialog);
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                App.Restart();
            }
        }
        catch (Exception)
        {
            // A failed prompt must never undo the plugin change itself.
        }
        finally
        {
            _restartPromptOpen = false;
        }
    }

    /// <summary>The pending-restart footer item is a NavigationViewItem with
    /// SelectsOnInvoked=False: it raises ItemInvoked but never takes the
    /// selection, so the shell stays on the current page.</summary>
    private void OnNavItemInvoked(NavigationView sender,
        NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem item
            && ReferenceEquals(item, PendingRestartItem))
        {
            App.Restart();
        }
    }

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
    private UsbFloatWindow? _usbFloat;

    public MainWindow()
    {
        Shell = this;
        InitializeComponent();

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

        // Regression hook: --sim-phase:waiting|connected|disconnected|abnormal
        // applies the same override the developer page exposes, so screenshots
        // can be taken before the six-tap unlock without touching the poller.
        var simArg = System.Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith("--sim-phase:", StringComparison.OrdinalIgnoreCase));
        if (simArg is not null && Enum.TryParse<EnginePhase>(
                simArg["--sim-phase:".Length..].Trim(), ignoreCase: true, out var sim))
        {
            Vm.SimulatePhase(sim);
        }

        // Regression hook for the language/region restart notice.
        if (System.Environment.GetCommandLineArgs().Any(
                a => string.Equals(a, "--test-restart-notice", StringComparison.OrdinalIgnoreCase)))
        {
            void OnLoadedOnce(object sender, RoutedEventArgs e)
            {
                RootGrid.Loaded -= OnLoadedOnce;
                _ = ShowRestartNoticeAsync();
            }
            RootGrid.Loaded += OnLoadedOnce;
        }

        // Regression hook for the notification detail surface. Uses the same
        // production path as a real row, with no synthetic engine/API response.
        if (System.Environment.GetCommandLineArgs().Any(
                a => string.Equals(a, "--test-notification-detail", StringComparison.OrdinalIgnoreCase)))
        {
            void OnDetailProbeLoaded(object sender, RoutedEventArgs e)
            {
                RootGrid.Loaded -= OnDetailProbeLoaded;
                Queue(() => ShowNotificationDetail(new NotificationRow(new Models.NotificationItem
                {
                    Title = "威胁已拦截",
                    Body = "检测到可疑进程行为，SevenEndpoint Security 已阻止本次操作。此诊断通知用于验证长文本换行、详情滚动、材质和复制操作。",
                    Name = "SevenEndpointConsole.exe",
                    Pid = Environment.ProcessId,
                    Path = Environment.ProcessPath,
                    Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                })));
            }
            RootGrid.Loaded += OnDetailProbeLoaded;
        }

        // Behaviour-consent engine: watchers raise requests on worker threads;
        // the dialog (and every Window) must be created on the UI thread, so
        // the event is marshalled through the dispatcher before queueing.
        // This one stays in the constructor — a consent prompt for a program
        // launched in the same second as the console must not be missed while
        // a deferred watcher sleeps.
        Services.BehaviorMonitor.Requested += req =>
            DispatcherQueue.TryEnqueue(() => UiSafe.Run("MainWindow.xaml.cs:108", () => Views.ConsentWindow.Enqueue(req)));
        // The consent watchers also carry the ransomware behaviour guard (mass
        // encryption / shadow-copy deletion); the settings rule turns the whole
        // watcher set off, not just the prompts.
        if (AppSettings.Flag("rule_ransom", true))
        {
            Services.BehaviorMonitor.Start();
        }

        // The download guard and the removable-drive watcher are background
        // conveniences, not the first frame: starting them ~1.2 s later, once
        // the shell has painted, takes real work off the launch path. Their
        // event subscriptions move with them so nothing can fire before the
        // handlers exist.
        var deferred = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        deferred.IsRepeating = false;
        deferred.Interval = TimeSpan.FromMilliseconds(1200);
        deferred.Tick += (s, e) =>
        {
            try
            {
                // Cloud scan (Beta): the download guard watches the Downloads
                // folder in the background; whether files are actually
                // scanned is the user's switch on the cloud page. Scan
                // progress drives the bottom-right toast.
                Services.DownloadGuard.ThreatDetected += OnCloudThreatDetected;
                Services.DownloadGuard.ScanStarted += OnCloudScanStarted;
                Services.DownloadGuard.ScanProgress += OnCloudScanProgress;
                Services.DownloadGuard.ScanEnded += OnCloudScanEnded;
                Services.DownloadGuard.Start();
            }
            catch (Exception ex)
            {
                App.DevLog("download guard start failed: " + ex.Message);
            }

            try
            {
                // Removable-drive float. The watcher only watches; the shell
                // decides whether a card is allowed and whether it scans on
                // arrival.
                StartUsbWatch();
            }
            catch (Exception ex)
            {
                App.DevLog("usb watcher start failed: " + ex.Message);
            }
        };
        deferred.Start();

        // Probe hook: raise the very same arrival path with a synthetic volume
        // so the card, its Mica backdrop and its actions can be inspected
        // without plugging hardware in. The scan is NOT started by the probe.
        if (System.Environment.GetEnvironmentVariable("SEVENENDPOINT_USB_PROBE") == "1")
        {
            Queue(() =>
            {
                // A small scratch folder keeps the probe's Scan button fast;
                // the real card is handed the removable drive's root.
                var scratch = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(), "SevenEndpointUsbProbe");
                try { System.IO.Directory.CreateDirectory(scratch); } catch { }
                var sample = new Services.UsbDrive(
                    scratch, "U:", "SevenEndpoint Demo", 64L * 1024 * 1024 * 1024,
                    24L * 1024 * 1024 * 1024);
                OnUsbArrived(sample);
            });
        }

        // Diagnostic hook: run the whole bounded tree-scan pipeline against a
        // real folder and log every stage, so a headless launch can prove the
        // full-scan path enumerates, stages, streams verdicts and reports real
        // progress without hardware or UI clicks.
        var scanProbe = System.Environment.GetEnvironmentVariable("SEVENENDPOINT_SCAN_PROBE");
        if (!string.IsNullOrEmpty(scanProbe))
        {
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var progress = new Progress<Services.EngineScanProgress>(p =>
                    App.DevLog($"scan probe: {p.Checked}/{p.Total} checked · {p.Threats} threats · {p.Phase} · {p.Current}"));
                var options = new Services.EngineScanOptions
                {
                    IncludeSystemDirs = true,
                    MaxCandidates = 5000,
                    BatchSize = 500,
                    BatchTimeout = System.TimeSpan.FromMinutes(2),
                };
                try
                {
                    var outcome = await Services.LocalEngineService.ScanTreeAsync(
                        scanProbe!, options, progress, System.Threading.CancellationToken.None);
                    var first = outcome.Findings.Count > 0 ? outcome.Findings[0].File : "(none)";
                    App.DevLog($"scan probe: DONE in {sw.ElapsedMilliseconds} ms · checked={outcome.Checked} threats={outcome.Threats} errors={outcome.Errors} skipped={outcome.Skipped} timedOut={outcome.TimedOut} truncated={outcome.Truncated} firstFinding={first}");
                }
                catch (System.Exception ex)
                {
                    App.DevLog("scan probe: FAILED — " + ex);
                }
            });
        }

        // Window has no DataContext in WinUI 3; the root Grid carries it so the
        // page and nav bindings ({Binding Strings.*}) resolve.
        RootGrid.DataContext = Vm;

        // A modification plugin may rename the window (windowTitle) and append
        // a suffix (titleSuffix); both land in the taskbar caption and the
        // extended title bar. Applied at construction, refreshed with the rest
        // of the overlays.
        Title = AppSettings.WindowTitle + AppSettings.TitleSuffix;
        AppTitleText.Text = Title;
        ExtendsContentIntoTitleBar = true;
        // The Window-level property is only a WinUI-side flag; the actual window
        // chrome is owned by AppWindow. Keep both in sync.
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        ConfigureCaptionButtons();

        // Restore the pane state before the first layout pass: a user who
        // tucked it away last session must not see it flash open on launch.
        ApplyPaneMode(AppSettings.NavCollapsed);

        // Win11 material: the desktop wallpaper tints the window background.
        // Theme.xaml keeps "Bg" transparent so this is actually visible. The
        // saved choice also covers acrylic / solid, hence ApplyBackdrop.
        ApplyBackdrop(AppSettings.Backdrop);

        // WinUI windows have no XAML Width/Height; size via AppWindow.
        // AppWindow.Resize/MoveAndResize speak *physical* pixels, so the target
        // size has to be scaled by the monitor DPI — otherwise the shell comes up
        // at ~787 DIP on a 150% display and every card looks crammed.
        RestoreOrCentreWindow(1280, 860);

        // Minimising is leaving: the Management section locks on the way out.
        Activated += OnWindowActivated;

        try
        {
            var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "SevenEndpointLogo.ico");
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
        _timer.Tick += (s, e) => App.Guard("poll.tick", PollAsync);
        _timer.Start();

        // Central-control policy engine: enforces cloud policies and executes
        // remote commands even while this shell sits in the tray.
        App.GuardSync("fleet.policy.start", () => Services.FleetPolicy.Start(DispatcherQueue));

        App.Guard("poll.startup", PollAsync);

        // Quiet hours start on the clock, not on an action: without a standing
        // check, a console sitting in the tray would simply miss the window.
        // Ten seconds is close enough to "on time" and costs nothing.
        _lockWatch = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _lockWatch.Interval = TimeSpan.FromSeconds(10);
        _lockWatch.Tick += (s, e) => UiSafe.Run("lockWatch", Views.LockScreenHost.Sync);
        _lockWatch.Start();

        // Tray: created before the first paint so a startup launch has its icon
        // up even though the window never shows.
        SetupTray();

        // Host-side plugin capabilities: the auto-clean timer (silent, flag
        // gated) and the localhost Bridge for ClassIsland / scripts. Both are
        // guarded no-ops when their flags are off.
        App.GuardSync("autoclean.startup", () => Services.AutoCleanService.Start());
        App.GuardSync("bridge.startup", () => Services.PluginBridge.Start());

        // Pin the code-behind palette before any page builds its rows, and honour
        // the saved light/dark override.
        ApplyThemeMode(AppSettings.Theme);

        // Language repaints every binding in one frame as well. A shorter
        // pulse of the same veil keeps the switch instant but removes the
        // half-translated flash on cached pages.
        Localization.Changed += (_, _) =>
        {
            if (!RootGrid.IsLoaded || ThemeVeil is null || _themeSwitching) return;
            FadeVeil(0, 0.26, 90, () => FadeVeil(0.26, 0, 150, () => { }));
        };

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
        Localization.Changed += (s, e) => Queue(() =>
        {
            ApplyFlowDirection();
            ReloadChrome(animated: true);
        });
        ApplyFlowDirection();

        // Selecting the first item drives the initial navigation, so the Frame
        // and the NavigationView highlight can never disagree.
        // MenuItems[0] is the "monitoring" HEADER (group title), not a navigable
        // row — selecting a header fires no Tag navigation and leaves the
        // content frame empty. Pick the first real row instead.
        var firstNav = NavView.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(i => i.Tag is string);
        if (firstNav is not null) NavView.SelectedItem = firstNav;

        // Probe/diagnostic entry: "--goto:<tag>" lands the shell directly
        // on a page. Screenshot probes used to walk the sidebar through UIA,
        // whose tree on this XAML island resolves lazily and sometimes comes
        // back empty; a command line tag removes that flakiness.
        // Feature plugins contribute their own navigation rows. Build them
        // before any --goto: handling so a plugin tag can be selected too.
        // Modification-plugin "hidePages" overlays collapse rail rows here as
        // well — on first paint, not only after the next overlay refresh.
        RefreshPluginNav();
        ApplyPageHiding();
        // Fleet policy pushes arrive on the UI dispatcher (the policy engine's
        // timer lives there), so refreshing rail visibility from the event is
        // safe — disabled features appear/disappear without a restart.
        Services.FleetPolicy.PolicyChanged += ApplyPageHiding;
        // Master switch flips on either the settings page or the fleet page:
        // re-evaluate rail visibility on the UI thread so the fleet row appears
        // or disappears immediately, with no restart.
        AppSettings.FleetEnabledChanged += () =>
            DispatcherQueue.TryEnqueue(() => UiSafe.Run("MainWindow.xaml.cs:fleetSwitch", ApplyPageHiding));
        // Cloud no longer recognises this endpoint (team deleted / code dead /
        // member removed): the policy engine has already cleaned up locally.
        // Surface why, on the UI thread, without blocking the caller.
        Services.FleetPolicy.MembershipInvalidated += reason =>
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    var root = RootGrid.XamlRoot;
                    if (root is null) return;   // window tearing down
                    var dlg = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = Localization.T("Fleet_InvalidTitle"),
                        Content = Localization.T("Fleet_InvalidBody"),
                        CloseButtonText = Localization.T("Action_OK"),
                    };
                    ShellTheme.ApplyTo(dlg);
                    await dlg.ShowAsync();
                }
                catch (Exception ex) { App.DevLog("fleet invalid dialog: " + ex.Message); }
            });

        // Local engine (SevenEndpoint Security) stopped answering or was never
        // detected this session: tell the user what to check, once per episode.
        ViewModels.ConsoleViewModel.EngineConnectionLost += () =>
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    var root = RootGrid.XamlRoot;
                    if (root is null) return;   // window tearing down
                    var dlg = new ContentDialog
                    {
                        XamlRoot = root,
                        Title = Localization.T("Engine_OfflineTitle"),
                        Content = Localization.T("Engine_OfflineBody"),
                        PrimaryButtonText = Localization.T("Engine_OfflineOpen"),
                        CloseButtonText = Localization.T("Action_OK"),
                        DefaultButton = ContentDialogButton.Close,
                    };
                    ShellTheme.ApplyTo(dlg);
                    if (await dlg.ShowAsync() == ContentDialogResult.Primary)
                    {
                        await Windows.System.Launcher.LaunchUriAsync(
                            new Uri("https://sevenep.newera2625.top"));
                    }
                }
                catch (Exception ex) { App.DevLog("engine offline dialog: " + ex.Message); }
            });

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
        if (e.WindowActivationState != WindowActivationState.Deactivated)
        {
            // Back in front: the user is looking at live data again, so the
            // poll returns to the foreground rate right now — and one sweep
            // runs immediately so the screen is never up to
            // background-interval seconds stale on arrival.
            ExitBackgroundPoll();
            return;
        }

        EnterBackgroundPoll();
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

    // ===================== adaptive polling =====================
    //
    // The engine poll is telemetry for the person looking at the window.
    // Nobody is looking when the shell sits in the tray or behind other
    // windows, so there the 1.5 s foreground tick drops to a 5 s background
    // tick — a third of the JSON parses, socket opens and row-signature
    // rebuilds per minute. Coming back to the front restores the fast rate
    // and sweeps immediately, so the first frame the user sees is current.

    /// <summary>Poll period while the window is hidden, minimised or simply
    /// not the active window.</summary>
    private const int BackgroundPollMs = 5000;

    private bool _backgroundPolling;

    private int CurrentPollMs() => _backgroundPolling ? BackgroundPollMs : AppSettings.PollIntervalMs;

    private void SetPollTimer(int ms)
    {
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(ms);
        _timer.Start();
    }

    private void EnterBackgroundPoll()
    {
        if (_backgroundPolling || _exiting) return;
        _backgroundPolling = true;
        SetPollTimer(CurrentPollMs());
        App.DevLog("poll: background rate");
    }

    private void ExitBackgroundPoll()
    {
        if (!_backgroundPolling) return;
        _backgroundPolling = false;
        if (_exiting) return;
        SetPollTimer(CurrentPollMs());
        _ = PollAsync();
    }

    /// <summary>Background launch: the window is built but never shown.</summary>
    public void HideWindow()
    {
        // Closing/hiding counts as leaving: the Management section must not be
        // waiting unlocked when the window comes back.
        AccessControl.LockManagement();
        EnterBackgroundPoll();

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

        ExitBackgroundPoll();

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

    private void OnTrayMenuItem(string tag)
        => App.Guard("tray." + tag, () => TrayMenuCore(tag));

    private async Task TrayMenuCore(string tag)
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
               .TryEnqueue(() => UiSafe.Run("MainWindow.xaml.cs:784", () => action())); // TryEnqueue wants a DispatcherQueueHandler, not Action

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
        catch (Exception ex)
        {
            // sizing is cosmetic; never block startup on it — and the
            // fallback itself must be guarded, or a second failure here
            // escapes during startup and takes the whole console down.
            App.DevLog("main: sizing failed — " + ex.Message);
            try { AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 860)); }
            catch (Exception ex2) { App.DevLog("main: sizing fallback failed — " + ex2.Message); }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>
    /// Restores the window to where the user last left it, or centres the
    /// default size on first run. The saved rect is validated against the
    /// current work area so a monitor that went away (docked laptop, changed
    /// resolution) can never strand the shell off-screen: anything not at
    /// least mostly visible falls back to the centred default.
    /// </summary>
    private void RestoreOrCentreWindow(int dipWidth, int dipHeight)
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            double scale = GetDpiForWindow(hwnd) / 96.0;
            if (scale <= 0) scale = 1;

            // NOTE: deliberately no OverlappedPresenter.PreferredMinimumWidth
            // here. Setting it recreates the window handle, which silently
            // detaches the tray icon callback and any other hwnd-bound
            // registration from the shell. The layout survives narrow windows;
            // a dead tray icon does not.

            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
            var work = area.WorkArea;
            var minW = (int)Math.Round(940 * scale);
            var minH = (int)Math.Round(600 * scale);

            var parts = AppSettings.WindowRect?.Split(',');
            if (parts is { Length: 4 } &&
                parts.All(p => int.TryParse(p.Trim(), out _)))
            {
                var x = int.Parse(parts[0].Trim());
                var y = int.Parse(parts[1].Trim());
                var w = int.Parse(parts[2].Trim());
                var h = int.Parse(parts[3].Trim());
                // Big enough, fully inside the work area, and its title bar
                // still inside the work area with an 80px margin — the rough
                // width of the caption buttons. That keeps the window grabbable
                // even if most of it hangs off a monitor that no longer
                // exists. The w/h fit check matters because a rect saved on a
                // bigger monitor (docked laptop, changed resolution) is bigger
                // than this screen: MoveAndResize would let the DWM clamp it
                // into some arbitrary shell of the intended size, which reads
                // as "the app forgot my size".
                var onScreen = w >= minW && h >= minH &&
                    w <= work.Width && h <= work.Height &&
                    x + w > work.X + 80 && x < work.X + work.Width - 80 &&
                    y + 40 > work.Y && y < work.Y + work.Height - 80;
                if (onScreen)
                {
                    AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, w, h));
                    // Last closed maximized: maximize again on top of the
                    // restored normal bounds, so un-maximizing returns to the
                    // user's real last size instead of the default. Win32
                    // SW_MAXIMIZE — OverlappedPresenter.State is get-only, and
                    // presenter swaps recreate the hwnd (kills tray bindings).
                    if (AppSettings.WindowMaximized)
                    {
                        ShowWindow(hwnd, 3);   // SW_MAXIMIZE
                    }
                    SaveWindowRectOnClose();
                    return;
                }
            }

            SizeAndCentre(dipWidth, dipHeight);
        }
        catch (Exception ex)
        {
            // sizing is cosmetic; never block startup on it — and the
            // fallback itself must be guarded, or a second failure here
            // escapes during startup and takes the whole console down.
            App.DevLog("main: sizing failed — " + ex.Message);
            try { AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 860)); }
            catch (Exception ex2) { App.DevLog("main: sizing fallback failed — " + ex2.Message); }
        }
        SaveWindowRectOnClose();
    }

    /// <summary>Writes the bounds back once, when the window actually closes.
    /// A maximized window saves nothing: restoring a maximized-sized normal
    /// window reads as the app forgetting it was maximized at all.</summary>
    private void SaveWindowRectOnClose()
    {
        try
        {
            AppWindow.Closing += (s, e) =>
            {
                try
                {
                    var maximized =
                        AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p &&
                        p.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized;
                    // Remember the maximized state instead of the maximized
                    // bounds: restoring a maximized-sized normal window reads
                    // as the app forgetting it was maximized at all. The
                    // normal bounds stay whatever they were last time.
                    AppSettings.SetWindowMaximized(maximized);
                    if (!maximized)
                    {
                        var pos = AppWindow.Position;
                        var size = AppWindow.Size;
                        AppSettings.SetWindowRect($"{pos.X},{pos.Y},{size.Width},{size.Height}");
                    }
                }
                catch
                {
                    // a lost race with shutdown must not crash the close
                }
            };
        }
        catch (Exception ex)
        {
            App.DevLog("main: closing hook setup failed — " + ex.Message);
        }
    }

    private bool _themeSwitching;
    private ThemeMode? _queuedTheme;

    /// <summary>Language and region changes are written immediately, but
    /// cached pages and native popups keep their old resources until the next
    /// process start. Offer the restart from the shell so the dialog survives
    /// the settings page being rebuilt by Localization.Changed.</summary>
    public async System.Threading.Tasks.Task ShowRestartNoticeAsync()
    {
        var dialog = new ContentDialog
        {
            Title = Services.Localization.T("Restart_Title"),
            Content = Services.Localization.T("Restart_Message"),
            PrimaryButtonText = Services.Localization.T("Restart_Now"),
            CloseButtonText = Services.Localization.T("Restart_Later"),
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = ShellTheme.Resolve(AppSettings.Theme),
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary) App.Restart();
    }

    /// <summary>Applies the saved / chosen light-dark mode to the whole shell.
    /// Once the window is up, the palette swap is hidden behind a short
    /// crossfade: a hard theme flip otherwise repaints every ThemeResource in
    /// one frame and reads as a white flash.</summary>
    public void ApplyThemeMode(ThemeMode mode)
    {
        if (RootGrid.IsLoaded && ThemeVeil is not null && !_themeSwitching)
        {
            _themeSwitching = true;
            ThemeVeil.Background = new SolidColorBrush(
                ShellTheme.IsDark() ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White);
            FadeVeil(0, 0.42, 130, () =>
            {
                ApplyThemeImmediate(mode);
                FadeVeil(0.42, 0, 220, () =>
                {
                    _themeSwitching = false;
                    if (_queuedTheme is ThemeMode next)
                    {
                        _queuedTheme = null;
                        ApplyThemeMode(next);
                    }
                });
            });
            return;
        }

        if (_themeSwitching) { _queuedTheme = mode; return; }
        ApplyThemeImmediate(mode);
    }

    private void FadeVeil(double from, double to, int ms, Action done)
    {
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(anim, ThemeVeil);
        Storyboard.SetTargetProperty(anim, "Opacity");
        var board = new Storyboard();
        board.Children.Add(anim);
        board.Completed += (s, e) => done();
        board.Begin();
    }

    private void ApplyThemeImmediate(ThemeMode mode)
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

        // Code-assigned brushes (status dots, verdict rows, the USB card) are
        // shared dynamic brushes; re-pin their colours for the new palette.
        Palette.NotifyThemeChanged();
        ApplyOverlayMaterials();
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
        ApplyOverlayMaterials();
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
        ApplyOverlayMaterials();
    }

    /// <summary>
    /// Detail sheets live inside this Window rather than owning an HWND. They
    /// cannot take SystemBackdrop directly, so their surfaces follow the same
    /// material choice through ShellMaterial. Re-applied on material/theme
    /// changes and whenever a sheet opens.
    /// </summary>
    private void ApplyOverlayMaterials()
    {
        try
        {
            var surface = ShellMaterial.CreateSurfaceBrush();
            DetailCard.Background = surface;
            InterDetailCard.Background = surface;
            ChainCard.Background = surface;
        }
        catch
        {
            // The XAML solid fallback remains usable if composition is unavailable.
        }

        // Broadcast to pages holding their own shared surface brush (store
        // cards/detail sheet) so they re-tint live on material/theme flips.
        try { ShellMaterial.NotifyMaterialChanged(); } catch { }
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

            Palette.NotifyThemeChanged();
            ReloadChrome();
        };

        // ActualThemeChanged does not always fire on an OS-level switch, so keep
        // a direct eye on the system colour values as well.
        try
        {
            var uiSettings = new Windows.UI.ViewManagement.UISettings();
            // The callback arrives on a thread-pool thread with no DispatcherQueue:
            // GetForCurrentThread() returns null there and dereferencing it kills
            // the process on any OS theme change. Capture the UI queue now and
            // guard the hop.
            var uiQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            uiSettings.ColorValuesChanged += (s, e) =>
            {
                try
                {
                    if (uiQueue is null) return;
                    uiQueue.TryEnqueue(() =>
                    UiSafe.Run("MainWindow.xaml.cs:1044", () => {
                        try { ApplyCaptionTheme(); }
                        catch (Exception ex) { App.DevLog("main: caption theme repaint failed — " + ex.Message); }
                    }));
                }
                catch (Exception ex)
                {
                    App.DevLog("main: colour-change hop failed — " + ex.Message);
                }
            };
        }
        catch
        {
            // UISettings is a nicety; ActualThemeChanged is the primary path
        }

        ApplyCaptionTheme();
    }

    private void ApplyCaptionTheme()
    {
        // An OS-level colour change reaches us through UISettings before (or
        // sometimes without) ActualThemeChanged. Keep dynamic brushes in step.
        Palette.NotifyThemeChanged();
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
        ReloadChrome(animated: false);
    }

    private bool _chromeReloading;

    /// <summary>
    /// Rebuilds the shell after a theme / accent / language change.
    ///
    /// Every page is NavigationCacheMode=Required and assembles its rows in
    /// Loaded. Navigate(sameType) used to hand back the *cached* instance, so
    /// Loaded never fired and the page kept the previous language's strings.
    /// Dropping the frame cache first forces a new instance. With animated:true
    /// (language switch) the whole content column fades out, swaps, and fades
    /// back in — a visible transition instead of a jarring instant relabel.
    /// </summary>
    public void ReloadChrome(bool animated)
    {
        if (_chromeReloading) return;
        _chromeReloading = true;

        void Swap()
        {
            try
            {
                // A translated overlay would keep its old labels, so dismiss it.
                if (Overlay.Visibility == Visibility.Visible) CloseDetail();

                ApplyCaptionTheme();
                // Modification plugins may override the accent. Re-apply it on
                // every chrome rebuild so enabling/disabling one is visible
                // immediately instead of only after a restart. Rainbow mode
                // owns the palette, so leave it alone while it is running.
                if (!AppSettings.AccentRainbow) AccentPalette.Apply(AppSettings.Accent);
                Vm.Invalidate();
                _ = PollAsync(); // single guarded refresh entry point

                if (ContentFrame.Content?.GetType() is { } type)
                {
                    // CacheSize=0 evicts cached page instances; the following
                    // Navigate then constructs a fresh one and raises Loaded.
                    var previousCacheSize = ContentFrame.CacheSize;
                    ContentFrame.CacheSize = 0;
                    // Pass the current tag through: a feature-plugin page reads
                    // its id from the navigation parameter, so a null here would
                    // blank the page after a theme or language switch.
                    ContentFrame.Navigate(type, _currentTag, new SuppressNavigationTransitionInfo());
                    ContentFrame.CacheSize = previousCacheSize;
                    ContentFrame.BackStack.Clear();
                }

                UpdatePageTitle();
            }
            catch (Exception ex)
            {
                App.DevLog("chromereload: " + ex.Message);
            }
            finally
            {
                if (animated) Comp.Fade(ContentFrame, 0, 1, 180);
                _chromeReloading = false;
            }
        }

        if (animated)
        {
            Comp.Fade(ContentFrame, 1, 0, 110, Swap);
        }
        else
        {
            Swap();
        }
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

        var suffix = AppSettings.TitleSuffix;

        if (_currentTag.StartsWith("plugin:", System.StringComparison.Ordinal))
        {
            var plugin = PluginRuntime.Find(_currentTag["plugin:".Length..]);
            PageTitle.Text = (plugin?.Name ?? Localization.T("Nav_PluginStore")) + suffix;
            return;
        }

        PageTitle.Text = (TitleKeys.TryGetValue(_currentTag, out var key)
            ? Localization.T(key)
            : Localization.T("Nav_Dashboard")) + suffix;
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
    /// timer keeps its tick handler; only the period changes — and the
    /// background rate stays in effect until the window is active again.</summary>
    public void ApplyPollInterval()
    {
        SetPollTimer(CurrentPollMs());
        App.DevLog($"poll interval = {CurrentPollMs()} ms"
                   + (_backgroundPolling ? " (background override)" : ""));
    }

    private void OnNavSelectionChanged(NavigationView sender,
                                       NavigationViewSelectionChangedEventArgs e)
        => App.Guard("nav.change", () => NavSelectionChangedCore(e));

    private async Task NavSelectionChangedCore(NavigationViewSelectionChangedEventArgs e)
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

            ExpandAncestors(item);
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
        // Recursive: the security tools live inside a collapsible group, so a
        // plain first-level walk would miss them and OpenTag("--goto:scan")
        // would navigate without lighting the corresponding row.
        foreach (var item in NavView.MenuItems)
        {
            if (item is not NavigationViewItem nav) continue;
            yield return nav;
            foreach (var child in ChildNavItems(nav)) yield return child;
        }

        foreach (var item in NavView.FooterMenuItems)
        {
            if (item is NavigationViewItem nav) yield return nav;
        }
    }

    /// <summary>Expands any group that contains the given row, so a selection
    /// made from outside the rail (dashboard button, tray, --goto:) reveals
    /// its pill rather than leaving it under a collapsed chevron.</summary>
    /// <remarks>Runs only when the pane is OPEN. WinUI answers an
    /// <c>IsExpanded = true</c> on a collapsed (compact) pane by popping the
    /// group's child flyout over the content — the "menu opens by itself when
    /// I navigate to the plugin store / manager" bug. With the pane closed the
    /// expansion carries no visible benefit anyway, so it is simply skipped;
    /// <see cref="OnPaneOpened"/> re-runs it the moment the user opens the
    /// pane again.</remarks>
    private void ExpandAncestors(NavigationViewItem target)
    {
        if (!NavView.IsPaneOpen) return;
        foreach (var item in NavView.MenuItems)
        {
            if (item is not NavigationViewItem group) continue;
            if (ContainsChild(group, target))
            {
                group.IsExpanded = true;
                return;
            }
        }
    }

    private static bool ContainsChild(NavigationViewItem parent, NavigationViewItem target)
    {
        foreach (var item in parent.MenuItems)
        {
            if (item is not NavigationViewItem nav) continue;
            if (ReferenceEquals(nav, target)) return true;
            if (ContainsChild(nav, target)) return true;
        }
        return false;
    }

    private static IEnumerable<NavigationViewItem> ChildNavItems(NavigationViewItem parent)
    {
        foreach (var item in parent.MenuItems)
        {
            if (item is not NavigationViewItem nav) continue;
            yield return nav;
            foreach (var child in ChildNavItems(nav)) yield return child;
        }
    }

    /// <summary>
    /// Pages opened programmatically (dashboard scan/settings buttons, module
    /// tiles, the tray menu, --goto:) still have to own the sidebar pill:
    /// landing on Settings from a dashboard button must light the Settings
    /// row, not leave the pill on the page the user just left. Tags without a
    /// nav row of their own (the developer page, its tools) match nothing here
    /// and keep the current highlight — that is deliberate, the same rule
    /// <see cref="OpenTag"/> was written under.
    /// </summary>
    private void SyncNavSelection(string tag)
    {
        foreach (var item in NavItems())
        {
            if (item.Tag is string t && t == tag)
            {
                // A tool row lives inside the collapsible group — expanding its
                // ancestors keeps the selected pill visible instead of hiding
                // it behind a closed chevron.
                ExpandAncestors(item);
                if (!ReferenceEquals(NavView.SelectedItem, item))
                {
                    // Assigning SelectedItem raises OnNavSelectionChanged; the
                    // gate flag turns that pass into a no-op so the shell does
                    // not navigate twice for one click.
                    _navGating = true;
                    try
                    {
                        NavView.SelectedItem = item;
                    }
                    finally
                    {
                        _navGating = false;
                    }
                }
                return;
            }
        }
    }

    private bool _navGating;

    /// <summary>
    /// Opens a page that has no nav item of its own — the developer-mode tools
    /// are reached through the developer page, so the pane keeps highlighting
    /// the section the user came from instead of jumping to a row that does
    /// not exist.
    /// </summary>
    public void OpenTag(string tag)
        => App.Guard("openTag." + tag, () => OpenTagCore(tag));

    private async Task OpenTagCore(string tag)
    {
        // A tool page reached from the developer card still has to answer to
        // its own lock, otherwise the page-level policy is decoration.
        var action = Services.AccessControl.ActionForPage(tag);
        if (action is not null)
        {
            var root = RootGrid.XamlRoot;
            if (root is null)
            {
                return; // window is tearing down — never hand a null XamlRoot to a dialog
            }
            if (!await Views.AuthDialogs.RequireAsync(root, action))
            {
                return;
            }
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
                // Deep links into feature-plugin pages ("--goto:plugin:<id>")
                // are validated at navigation time — an unknown plugin id just
                // falls through to the dashboard, so no allowlist needed here.
                if (TitleKeys.ContainsKey(tag)
                    || tag.StartsWith("plugin:", System.StringComparison.Ordinal))
                {
                    return tag;
                }
            }
        }
        return null;
    }

    /// <summary>Rebuilds the feature-plugin rows inside the tools group.
    /// Called on startup and after every install / enable / disable / delete so
    /// the rail always matches what PluginRuntime actually loaded.</summary>
    public void RefreshPluginNav()
    {
        if (ToolsGroupItem is null) return;
        var items = ToolsGroupItem.MenuItems;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is NavigationViewItem { Tag: string existing }
                && existing.StartsWith("plugin:", System.StringComparison.Ordinal))
            {
                items.RemoveAt(i);
            }
        }

        foreach (var plugin in PluginRuntime.Features)
        {
            Microsoft.UI.Xaml.Controls.IconElement icon;
            // Author-defined glyph wins (any Segoe Fluent Icons character or
            // emoji), then the plugin's own icon.png, then the stock globe.
            if (!string.IsNullOrWhiteSpace(plugin.NavIcon))
            {
                icon = new Microsoft.UI.Xaml.Controls.FontIcon
                {
                    Glyph = plugin.NavIcon,
                    FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"),
                };
            }
            else
            {
                var iconFile = plugin.IconPath;
                if (iconFile.Length > 0)
                {
                    icon = new Microsoft.UI.Xaml.Controls.ImageIcon
                    {
                        Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new System.Uri(iconFile)),
                    };
                }
                else
                {
                    icon = new Microsoft.UI.Xaml.Controls.FontIcon
                    {
                        Glyph = "\uEA86",
                        FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"),
                    };
                }
            }
            var item = new NavigationViewItem
            {
                Content = plugin.Name,
                Tag = "plugin:" + plugin.Id,
                Icon = icon,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(
                item, "nav-plugin-" + plugin.Id);
            items.Add(item);
        }
    }

    /// <summary>Applies a plugin overlay without rebuilding the current page.
    /// ReloadChrome would construct a fresh store/manager instance and throw
    /// away the install result the user is looking at; this refreshes only the
    /// things an overlay can affect: accent, theme, backdrop, window title,
    /// language, page title, plugin rail rows and page hiding.</summary>
    public void ApplyPluginOverlays()
    {
        if (!AppSettings.AccentRainbow) AccentPalette.Apply(AppSettings.Accent);

        // Theme / backdrop overrides are live-applied with the same guarded
        // paths the Settings page uses, so disabling a modification plugin
        // visually restores the user's own choice immediately.
        try
        {
            if (RootGrid.ActualTheme != ShellTheme.Resolve(AppSettings.Theme))
                ApplyThemeMode(AppSettings.Theme);
        }
        catch (Exception) { /* theme veil not ready: next launch applies it */ }
        try
        {
            ApplyBackdrop(AppSettings.Backdrop);
        }
        catch (Exception) { /* backdrop pipeline busy: next launch applies it */ }

        // Language override: a plugin's "settings": { "language": "en-US" }
        // bends the shell language without touching settings.json. The setter
        // fires Localization.Changed, so every bound string re-translates.
        // On plugin disable the effective id falls back to the user's stored
        // one and this call re-applies it.
        try { Localization.SetLanguage(AppSettings.EffectiveLanguageId); }
        catch (Exception) { /* unknown id: keep the current language */ }

        // windowTitle override: re-stamp the caption each refresh so enabling
        // or disabling a plugin renames (and un-renames) the window live. The
        // extended title bar text is stamped too — it is the caption the user
        // actually sees; Window.Title only feeds the taskbar and Alt-Tab.
        Title = AppSettings.WindowTitle + AppSettings.TitleSuffix;
        if (AppTitleText is not null)
        {
            AppTitleText.Text = AppSettings.WindowTitle + AppSettings.TitleSuffix;
        }

        // Pending-restart badge text follows the effective language.
        UpdatePendingRestartUi();

        // Theme-resource colour overlay: re-stamped on every refresh, which is
        // also the revert path when a plugin is disabled or deleted.
        ApplyPluginResources();

        // Bridge: a plugin may have just flipped the "bridge" flag or the port
        // override; Restart is a no-op when nothing changed.
        try { Services.PluginBridge.Restart(); }
        catch (Exception) { /* bridge is optional; never break the refresh */ }

        UpdatePageTitle();
        RefreshPluginNav();
        ApplyPageHiding();
        ApplyPluginResources();
    }

    /// <summary>Stamps the modification plugins' theme-resource overlay onto
    /// the palette. Runs once the window is live (the App constructor must
    /// never touch the resource tree — see PluginRuntime.PendingResources)
    /// and again on every overlay refresh, which is what reverts the colours
    /// when a plugin is disabled or deleted.</summary>
    private void ApplyPluginResources()
    {
        try { Services.PluginResources.Apply(PluginRuntime.PendingResources); }
        catch (Exception) { /* cosmetic — never block the shell */ }
    }

    /// <summary>Collapses rail rows listed by an enabled modification plugin's
    /// "hidePages" overlay and restores everything else. Called on startup and
    /// with every overlay refresh. Nothing is protected any more — a plugin may
    /// hide any row, including the store and the manager; the recovery
    /// environment (a separate process that never reads these overlays) is the
    /// guaranteed way back, so hiding cannot brick the host.</summary>
    public void ApplyPageHiding()
    {
        // Two sources of hidden rows: modification-plugin "hidePages" overlays
        // (HiddenPages) and the fleet policy's disabled features — the cloud
        // disables a client feature and its rail entry disappears with it,
        // instead of lingering as a button that only ever shows a refusal.
        var hidden = new HashSet<string>(AppSettings.HiddenPages, StringComparer.Ordinal);
        foreach (var tag in Services.FleetPolicy.Disabled) hidden.Add(tag.Trim().ToLowerInvariant());
        // Fleet disabled: hide the rail entry entirely. The settings page keeps
        // the master switch, so the user can still re-enable it from there.
        if (!AppSettings.FleetEnabled) hidden.Add("fleet");
        foreach (var item in NavItems())
        {
            if (item is not NavigationViewItem nav || nav.Tag is not string tag) continue;
            nav.Visibility = hidden.Contains(tag) ? Visibility.Collapsed : Visibility.Visible;
        }
        // If the page on screen just got disabled by a policy change, leave it.
        // ("dash" itself exempt — if the cloud disables the dashboard too,
        // redirecting to it would just re-enter this same path.)
        if (_currentTag is not null && hidden.Contains(_currentTag)
            && !Services.FleetPolicy.IsFeatureDisabled("dash") && ContentFrame is not null)
        {
            NavigateTo("dash");
        }
    }

    private void NavigateTo(string tag)
    {
        // IsChecked="True" on the Dashboard button raises Checked while XAML is
        // still being parsed; ContentFrame/PageTitle don't exist yet.
        if (ContentFrame is null || PageTitle is null)
        {
            return;
        }

        // Central policy: the cloud can disable individual client features.
        // A blocked tag never reaches the frame; the shell stays where it is.
        if (Services.FleetPolicy.IsFeatureDisabled(tag))
        {
            ShowFeatureBlocked(tag);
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
            "fleet" => typeof(FleetPage),
            "about" => typeof(AboutPage),
            "scan" => typeof(ScanPage),
            "cloud" => typeof(CloudScanPage),
            "perm" => typeof(PermissionsPage),
            "quar" => typeof(QuarantinePage),
            "cleanup" => typeof(CleanupPage),
            "boost" => typeof(BoostPage),
            "tool-autorun" => typeof(AutorunToolPage),
            "tool-uninstall" => typeof(UninstallToolPage),
            "dev" => typeof(DevPage),
            "store" => typeof(PluginStorePage),
            "plugins" => typeof(PluginManagePage),
            _ => tag.StartsWith("plugin:", System.StringComparison.Ordinal)
                ? typeof(PluginPage)
                : typeof(DashboardPage),
        };

        var newTag = TitleKeys.ContainsKey(tag)
                     || tag.StartsWith("plugin:", System.StringComparison.Ordinal)
            ? tag
            : "dash";
        _currentTag = newTag;
        UpdatePageTitle();
        SyncNavSelection(newTag);

        if (ContentFrame.Content?.GetType() == page
            && !tag.StartsWith("plugin:", System.StringComparison.Ordinal))
        {
            return;
        }

        // Sliding in from the right reads as "deeper into the shell", the same
        // direction language the Windows 11 Settings app uses. The pages are
        // cached (NavigationCacheMode=Required), so this transition is the only
        // perceptible cost of a switch — and it is what makes switching feel
        // instant instead of a blank flash.
        ContentFrame.Navigate(page, tag, new Microsoft.UI.Xaml.Media.Animation.SlideNavigationTransitionInfo
        {
            Effect = Microsoft.UI.Xaml.Media.Animation.SlideNavigationTransitionEffect.FromRight,
        });
    }

    /// <summary>Cloud-disabled feature: keep the current page and tell the user
    /// why. Fire-and-forget so navigation itself never blocks on a dialog.</summary>
    private async void ShowFeatureBlocked(string tag)
    {
        try
        {
            var name = TagDisplayName(tag);
            var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog
            {
                Title = "功能已被限制",
                Content = new Microsoft.UI.Xaml.Controls.TextBlock
                {
                    Text = "「" + name + "」已被云管理策略禁用，如需使用请联系云管理所有者。",
                    TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
                },
                CloseButtonText = "知道了",
                XamlRoot = ContentFrame?.XamlRoot,
            };
            ShellTheme.ApplyTo(dialog);
            await dialog.ShowAsync();
        }
        catch { }
    }

    private static string TagDisplayName(string tag) => tag switch
    {
        "dash" => "概览仪表盘", "notis" => "通知中心", "events" => "事件记录",
        "inter" => "拦截记录", "quar" => "隔离区", "chains" => "攻击链",
        "logs" => "日志", "scan" => "病毒扫描", "cloud" => "云端扫描",
        "perm" => "权限管理", "cleanup" => "垃圾清理", "boost" => "性能优化",
        "store" => "插件商店", "plugins" => "插件管理", "set" => "设置",
        "about" => "关于", "fleet" => "集控", _ => tag,
    };

    /// <summary>Entry point for a cloud "scan" command. Brings the shell forward
    /// and navigates to the scan page with the operator's reason.</summary>
    public void RequestFleetScan(string reason)
    {
        try
        {
            RevealWithPolicy();
            NavigateTo("scan");
            if (!string.IsNullOrWhiteSpace(reason))
            {
                var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog
                {
                    Title = "远程扫描指令",
                    Content = new Microsoft.UI.Xaml.Controls.TextBlock
                    { Text = reason, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap },
                    CloseButtonText = "开始扫描",
                    XamlRoot = ContentFrame?.XamlRoot,
                };
                _ = dialog.ShowAsync();
            }
        }
        catch { }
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

        // Frame-level slide (NavigationThemeTransition) owns the page swap; the
        // shell-wide motion layer adds content cascades, row entrances and
        // button hover/press on top. Both are composition-driven, so they layer
        // without fighting the UI thread. No white flash by design.
        if (e.Content is Microsoft.UI.Xaml.Controls.Page page)
            Services.UiMotion.AttachPage(page);

        // The header title re-enters with the page — a short rise keeps the
        // whole content column moving as one instead of snapping the label.
        try { Services.Comp.RiseIn(PageTitle, 240, 8); } catch (Exception) { }

        // Re-arm the edge ramps for the page that just arrived. Large pages build
        // their scrolling host during Loaded, so hook once now (cheap, works for
        // pages that are already realised) and once when the page reports ready.
        HookPageFade();
        if (e.Content is FrameworkElement fresh && !fresh.IsLoaded)
        {
            void OnPageReadyForFade(object s, RoutedEventArgs args)
            {
                fresh.Loaded -= OnPageReadyForFade;
                HookPageFade();
            }
            fresh.Loaded += OnPageReadyForFade;
        }
    }

    // ===================== soft page edges =====================

    /// <summary>Scrolling host of the page currently in the frame. Held so the
    /// handlers can be detached on the next navigation instead of leaking one
    /// subscription per page visit.</summary>
    private ScrollViewer? _pageScroll;
    private bool _fadeTopShown;
    private bool _fadeBottomShown;

    /// <summary>Binds the two edge ramps to the page's scroll position. Without
    /// this the bottom ramp would permanently dim the last row of a page that
    /// already fits on screen — the fade has to mean "there is more under the
    /// edge", not "this is the bottom of the window".</summary>
    private void HookPageFade()
    {
        if (_pageScroll is not null)
        {
            _pageScroll.ViewChanged -= OnPageScrollChanged;
            _pageScroll.SizeChanged -= OnPageScrollResized;
            _pageScroll = null;
        }

        _pageScroll = FindScrollHost(ContentFrame.Content as DependencyObject);
        if (_pageScroll is not null)
        {
            _pageScroll.ViewChanged += OnPageScrollChanged;
            _pageScroll.SizeChanged += OnPageScrollResized;
        }

        UpdatePageFade();
    }

    private void OnPageScrollChanged(object? sender, ScrollViewerViewChangedEventArgs e)
        => UpdatePageFade();

    private void OnPageScrollResized(object sender, SizeChangedEventArgs e)
        => UpdatePageFade();

    private void UpdatePageFade()
    {
        if (PageFadeTop is null || PageFadeBottom is null) return;

        var scrollable = _pageScroll?.ScrollableHeight ?? 0;
        var offset = _pageScroll?.VerticalOffset ?? 0;
        var scrolls = scrollable > 4;

        // 2px of slack: sub-pixel offsets at rest must not flicker the ramp on.
        ShowStrip(PageFadeTop, scrolls && offset > 2, ref _fadeTopShown);
        ShowStrip(PageFadeBottom, scrolls && offset < scrollable - 2, ref _fadeBottomShown);

    }

    /// <summary>Only touches the property when the state actually changes:
    /// ViewChanged fires many times per wheel notch, and re-stamping the same
    /// value each tick would dirty layout for nothing.
    ///
    /// Deliberately NOT animated through Comp.Fade: that drives the composition
    /// visual's Opacity, while these strips also carry an XAML Opacity="0" from
    /// the template. Any later property pass re-applies the XAML value and wipes
    /// the animated one, so the strip stayed invisible while the log said it was
    /// on. Setting the XAML property is the only state that survives.</summary>
    private static void ShowStrip(UIElement strip, bool show, ref bool shown)
    {
        if (shown == show) return;
        shown = show;
        strip.Opacity = show ? 1d : 0d;
    }

    /// <summary>Breadth-first so the outermost scroll host wins: a ListView deep in
    /// the page carries its own ScrollViewer, and masking to that one would leave
    /// the surrounding rows un-faded.</summary>
    private static ScrollViewer? FindScrollHost(DependencyObject? root)
    {
        if (root is null) return null;

        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is ScrollViewer host) return host;

            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
                queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }
        return null;
    }

    // ===================== notification detail =====================

    public void ShowNotificationDetail(NotificationRow row)
    {
        _detailRow = row;
        _interRow = null;

        // Populate and reset everything before revealing the sheet. The old
        // implementation called ShowCard twice, flashing the previous row and
        // running the entrance animation a second time.
        DetailTitle.Text = row.Title;
        DetailTime.Text = row.Time;
        DetailBody.Text = row.Body;
        DetailName.Text = string.IsNullOrEmpty(row.Item.Name) ? "-" : row.Item.Name!;
        DetailPid.Text = row.Pid > 0 ? row.Pid.ToString() : "-";
        DetailPath.Text = string.IsNullOrEmpty(row.Item.Path) ? "-" : row.Item.Path!;
        // fresh Path per detail view: a Geometry cannot be shared by two Paths
        DetailIconHost.Content = Icons.Create(row.IconKey, row.IconStroke, 22);
        DetailChip.Background = row.ChipBackground;
        DetailCmd.Text = S("Detail_Loading");
        DetailCopyPathButton.Content = CopyLabel(DetailCopyPathButton);
        DetailCopyCmdButton.Content = CopyLabel(DetailCopyCmdButton);
        DetailCopyPathButton.IsEnabled = !string.IsNullOrWhiteSpace(row.Item.Path);
        DetailCopyCmdButton.IsEnabled = false;
        NetList.Children.Clear();
        NetEmpty.Visibility = Visibility.Visible;
        DetailScroll.ChangeView(null, 0, null);

        if (row.Pid <= 0)
        {
            SetStatus(S("Detail_NoPid"), "PillExitBg", "Muted");
            DetailCmd.Text = S("Detail_Unavailable");
            NetEmpty.Text = S("Detail_NoConnections");
        }
        else
        {
            SetStatus(S("Detail_Checking"), "PillOkBg", "Ok");
            NetEmpty.Text = S("Detail_Loading");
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
        ApplyOverlayMaterials();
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
    public void ShowChainReport(ChainRow row)
        => App.Guard("chain.report", () => ChainReportCore(row));

    private async Task ChainReportCore(ChainRow row)
    {
        // Re-entry guard: a second EnsureCoreWebView2Async on the same control
        // while one is still in flight is a documented stowed-exception crash
        // (0xC000027B in CoreMessagingXP) — the abandoned WinRT async op's
        // error is never retrieved and XAML fail-fasts the process.
        if (_chainOpening)
        {
            return;
        }
        _chainOpening = true;
        try
        {
            await ChainReportCoreInner(row);
        }
        finally
        {
            _chainOpening = false;
        }
    }

    private bool _chainOpening;

    /// <summary>
    /// The WinRT async op behind EnsureCoreWebView2Async must NEVER be left
    /// unobserved: when it completes late with an error, the unretrieved
    /// error becomes a stowed exception that CoreMessagingXP re-raises as a
    /// fail-fast (0xC000027B), bypassing every managed handler. Any task
    /// dropped on the floor here gets a catch-all continuation instead.
    /// </summary>
    private void ObserveWebViewTask(Task task)
    {
        task.ContinueWith(t => App.DevLog("chain viewer: late webview2 failure — "
            + (t.Exception?.GetBaseException().Message ?? "cancelled")),
            TaskScheduler.Default);
    }

    private async Task ChainReportCoreInner(ChainRow row)
    {
        _chainRow = row;
        _detailRow = null;
        _interRow = null;

        ChainTitle.Text = row.File;
        ChainSubtitle.Text = row.Mtime;
        ChainIconHost.Content = Icons.Create("IconLink", Palette.Brush("Accent"), 18);

        ChainSpin.Visibility = Visibility.Visible;
        ChainSpin.IsActive = true;
        ChainLoadText.Visibility = Visibility.Visible;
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
            // EnsureCoreWebView2Async can stall indefinitely (user-data-folder
            // lock, broken runtime install). Racing it with a timeout keeps the
            // shell alive and surfaces an error instead of a frozen popup.
            // WinUI 3 offers no CreateAsync overload carrying a user-data
            // folder, so the per-process folder goes through the documented
            // WEBVIEW2_USER_DATA_FOLDER variable (read once per environment
            // creation; process-scoped, never leaves this process). Without
            // it every console instance shares one folder, and with developer
            // mode running several instances the browser processes marshal
            // COM calls across the wrong instance — RPC_E_WRONG_THREAD and a
            // hard crash before the sheet even paints. (The variable itself is
            // set once in App startup.)
            var initTask = ChainView.EnsureCoreWebView2Async().AsTask();
            var winner = await Task.WhenAny(initTask, Task.Delay(TimeSpan.FromSeconds(8)))
                .ConfigureAwait(true);
            if (winner != initTask)
            {
                // Timeout — but the init task itself must stay observed: an
                // abandoned WinRT op that fails later is a stowed exception
                // and fail-fasts the process from CoreMessagingXP.
                App.DevLog("chain viewer: webview2 init timed out after 8 s");
                ObserveWebViewTask(initTask);
                ShowChainError(S("Chain_Error"));
                return;
            }
            await initTask; // propagate a real failure from the task itself
            ChainView.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            // No WebView2 runtime, or the control could not be hosted. Say so
            // and leave the browser button as the way out.
            App.DevLog("chain viewer: webview2 unavailable — "
                + $"{ex.GetType().Name} hr=0x{ex.HResult:X8} msg={ex.Message}\n{ex.StackTrace}");
            ShowChainError(S("Chain_Error"));
        }
    }

    private void OnChainNavigationCompleted(
        Microsoft.UI.Xaml.Controls.WebView2 sender,
        Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs args)
    {
        try
        {
            if (!args.IsSuccess)
            {
                ShowChainError(S("Chain_Error"));
                return;
            }

            ChainSpin.IsActive = false;
            ChainSpin.Visibility = Visibility.Collapsed;
            ChainLoadText.Visibility = Visibility.Collapsed;
            ChainState.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            // the card can be gone by the time navigation lands; a throw here
            // would surface as a stowed exception and fail-fast the shell
            App.DevLog("chain viewer: navigation completed after close — " + ex.Message);
        }
    }

    private void ShowChainError(string message)
    {
        ChainSpin.IsActive = false;
        ChainSpin.Visibility = Visibility.Collapsed;
        ChainLoadText.Visibility = Visibility.Collapsed;
        ChainError.Text = message;
        ChainError.Visibility = Visibility.Visible;
        ChainState.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// True while the shell borrowed acrylic because a WebView2 was on screen.
    /// </summary>
    private bool _backdropSwapped;

    /// <summary>Cached acrylic backdrop so the swap never mints new instances.</summary>
    private DesktopAcrylicBackdrop? _acrylicBackdrop;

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
                // Reuse one instance: minting a fresh DesktopAcrylicBackdrop on
                // every open churns the SystemBackdrop property while WebView2
                // surfaces are alive, which has shown up as XAML-side fail-fasts.
                _acrylicBackdrop ??= new DesktopAcrylicBackdrop();
                SystemBackdrop = _acrylicBackdrop;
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
            DetailCopyCmdButton.IsEnabled = false;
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
        DetailCopyPathButton.IsEnabled = !string.IsNullOrWhiteSpace(DetailPath.Text)
            && DetailPath.Text != "-";
        DetailCmd.Text = string.IsNullOrEmpty(proc.Cmdline)
            ? S("Detail_Unavailable")
            : proc.Cmdline!;
        DetailCopyCmdButton.IsEnabled = !string.IsNullOrWhiteSpace(proc.Cmdline);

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

    private async void OnCopyDetailPath(object sender, RoutedEventArgs e)
        => await CopyDetailTextAsync(DetailCopyPathButton, DetailPath.Text);

    private async void OnCopyDetailCmd(object sender, RoutedEventArgs e)
        => await CopyDetailTextAsync(DetailCopyCmdButton, DetailCmd.Text);

    private string CopyLabel(Button button)
        => S("Fleet_Copy") + " · " + (ReferenceEquals(button, DetailCopyPathButton)
            ? S("Detail_Path")
            : S("Detail_CommandLine"));

    private async Task CopyDetailTextAsync(Button button, string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text == "-") return;
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            button.Content = S("Plug_Copied");
            await Task.Delay(1200);
            button.Content = CopyLabel(button);
        }
        catch
        {
            // Clipboard ownership can be busy; leave the original action intact.
            button.Content = CopyLabel(button);
        }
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

    /// <summary>Guards the pane callbacks while we restore a saved state.</summary>
    private bool _restoringPane;

    private void ApplyPaneMode(bool collapsed)
    {
        if (NavView is null) return;
        // IsPaneOpen is the animated path: the platform slides the pane in and
        // out. PaneDisplayMode swaps the control template and snaps instantly,
        // which is why the old toggle had no transition at all.
        // Suppress the persistence callbacks while restoring the saved state
        // so a launch does not immediately rewrite the file.
        _restoringPane = true;
        try
        {
            NavView.IsPaneOpen = !collapsed;
        }
        finally
        {
            _restoringPane = false;
        }
    }

    /// <summary>The built-in toggle moved the pane — remember where the user
    /// left it for the next launch.</summary>
    private void OnPaneOpened(NavigationView sender, object args)
    {
        if (!_restoringPane) AppSettings.SetNavCollapsed(false);

        // The compact pane skips group expansion (see ExpandAncestors), so a
        // row selected while the pane was closed is still sitting under a
        // collapsed chevron. Now that the pane is open, reveal it.
        if (NavView.SelectedItem is NavigationViewItem selected)
        {
            ExpandAncestors(selected);
        }
    }

    private void OnPaneClosed(NavigationView sender, object args)
    {
        if (!_restoringPane) AppSettings.SetNavCollapsed(true);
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
        ScanStatusHub.GuardStart(fileName);
        DispatcherQueue.TryEnqueue(() =>
        UiSafe.Run("MainWindow.xaml.cs:2121", () => {
            try
            {
                _scanToast ??= new Views.CloudScanToast();
                _scanToast.ShowScan(fileName);
            }
            catch (Exception ex)
            {
                App.DevLog("scan toast failed: " + ex.Message);
            }
        }));
    }

    private void OnCloudScanProgress(string fileName, double fraction)
    {
        ScanStatusHub.GuardProgress(fileName, fraction);
        DispatcherQueue.TryEnqueue(() => UiSafe.Run("MainWindow.xaml.cs:2137", () => _scanToast?.UpdateProgress(fileName, fraction)));
    }

    private void OnCloudScanEnded(string verdict)
    {
        ScanStatusHub.GuardEnd(verdict);
        DispatcherQueue.TryEnqueue(() => UiSafe.Run("MainWindow.xaml.cs:2142", () => _scanToast?.EndScan(verdict)));
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _toastDemo;
    private bool _toastDemoBusy;

    // ===================== removable-drive float =====================

    private void StartUsbWatch()
    {
        Services.UsbWatcher.Arrived += OnUsbArrived;
        Services.UsbWatcher.Removed += OnUsbRemoved;
        Services.UsbWatcher.Start();
    }

    private void OnUsbArrived(Services.UsbDrive drive)
    {
        // Events are raised on the UI dispatcher by the watcher, but a settings
        // switch may have changed since it was started; re-check here.
        if (!AppSettings.UsbFloat) return;

        DispatcherQueue.TryEnqueue(() =>
        UiSafe.Run("MainWindow.xaml.cs:2163", () => {
            try
            {
                _usbFloat ??= new UsbFloatWindow();
                // Reuse one window: closing a WinUI window is too expensive for
                // something that can happen several times a session.
                if (_usbFloat is null) return;
                _usbFloat.Configure(drive);
                _usbFloat.ShowCard();
                if (AppSettings.UsbAutoScan) _usbFloat.BeginScan();
            }
            catch (Exception ex)
            {
                App.DevLog("usb float: failed to show — " + ex.Message);
            }
        }));
    }

    private void OnUsbRemoved(Services.UsbDrive drive)
    {
        DispatcherQueue.TryEnqueue(() =>
        UiSafe.Run("MainWindow.xaml.cs:2184", () => {
            try
            {
                _usbFloat?.NotifyRemoved();
            }
            catch (Exception ex)
            {
                App.DevLog("usb float: removal notice failed — " + ex.Message);
            }
        }));
    }

    /// <summary>Called by Settings when the whole feature is switched off.</summary>
    public void CloseUsbFloat() => DispatcherQueue.TryEnqueue(() => UiSafe.Run("MainWindow.xaml.cs:2198", () =>
    {
        Services.UsbWatcher.Stop();
        _usbFloat?.Dismiss();
    }));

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
        timer.Tick += (t, e) => UiSafe.Run("toastDemo", () =>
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
        });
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
        UiSafe.Run("MainWindow.xaml.cs:2282", () => {
            _cloudThreatQueue.Enqueue(record);
            _ = ShowNextCloudThreatAsync();
        }));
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
