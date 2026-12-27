using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

public sealed partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();

        RowVersion.Text = AppInfo.Version;
        RowPoweredBy.Text = "Karlmayer · WinDF";
        RowCopyright.Text = AppInfo.Copyright;

        // The version row follows the Release channel: the assembly version
        // answers until the channel itself responds, then its tag wins — so
        // publishing a new Release updates what users see without a rebuild.
        _ = FollowReleaseVersionAsync();

        // Show the human-readable name (简体中文) rather than the BCP-47 id.
        RowLanguage.Text = Localization.Languages
            .FirstOrDefault(l => l.Id == Localization.Current)?.Name
            ?? Localization.Current;

        BuildChannelCombo();
        // Cache mode is Required: without this, switching language leaves the
        // channel list in the old language everywhere else updates.
        Localization.Changed += OnLocalizationChanged;
        void OnLocalizationChanged(object? _, System.EventArgs __)
        {
            RowLanguage.Text = Localization.Languages
                .FirstOrDefault(l => l.Id == Localization.Current)?.Name
                ?? Localization.Current;
            BuildChannelCombo();
            ChannelCombo.RequestedTheme = ShellTheme.Resolve(AppSettings.Theme);
            UpdateCancelButton.Content = Localization.T("About_UpdateCancel");
        };
        UpdateCancelButton.Content = Localization.T("About_UpdateCancel");
        ChannelCombo.RequestedTheme = ShellTheme.Resolve(AppSettings.Theme);
        Unloaded += (_, _) => Localization.Changed -= OnLocalizationChanged;

        // the echo cave is opt-in: the Settings toggle controls the card
        CaveCard.Visibility = AppSettings.CaveVisible ? Visibility.Visible : Visibility.Collapsed;

        // hardware + system block: headings now, rows as soon as the probe
        // answers (a cold WMI query would stall the page if it ran inline)
        HwHeader.Text = HardwareStrings.T("Hw_Section");
        SysHeader.Text = HardwareStrings.T("Sys_Section");
        _ = LoadSpecsAsync();

        // refresh the echo-cave pool from the repo in the background; the seed
        // pool answers until (and unless) the fetch succeeds
        _ = LoadCavePoolAsync();
    }

    // ===================== hardware + system specs =====================

    /// <summary>Swaps the version row over to what the Release channel carries
    /// — but only when the channel is not older than this build. Publishing
    /// forward updates the row without a rebuild; a stale Release (like v1.0.0
    /// while the build is 1.2.0) must never drag the row backwards.</summary>
    private async Task FollowReleaseVersionAsync()
    {
        try
        {
            var (version, _) = await UpdateService.PeekLatestAsync(AppSettings.Channel);
            if (string.IsNullOrWhiteSpace(version)) return;

            // Accept only a channel version at least as new as the assembly's
            // own; unparseable tags are ignored for the same reason.
            if (!Version.TryParse(version.TrimStart('v', 'V'), out var release)) return;
            if (!Version.TryParse(AppInfo.Version.TrimStart('v', 'V'), out var build)) return;
            if (release >= build)
            {
                RowVersion.Text = version;
            }
        }
        catch (Exception ex)
        {
            App.DevLog("about: release version peek failed: " + ex.Message);
        }
    }

    private async Task LoadSpecsAsync()
    {
        try
        {
            var (hardware, system) = await SystemSpecs.CollectAsync();
            FillSpecs(HwRows, hardware);
            FillSpecs(SysRows, system);
        }
        catch (Exception ex)
        {
            App.DevLog("specs: collect failed: " + ex.Message);
        }
    }

    private static void FillSpecs(StackPanel host, IReadOnlyList<SpecRow> rows)
    {
        host.Children.Clear();
        for (var i = 0; i < rows.Count; i++)
        {
            if (i > 0)
            {
                host.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(18, 0, 18, 0),
                    Background = Palette.Brush("Border"),
                });
            }

            host.Children.Add(BuildSpecRow(rows[i]));
        }
    }

    private static UIElement BuildSpecRow(SpecRow row)
    {
        var grid = new Grid
        {
            Padding = new Thickness(18, 7, 18, 7),
            ColumnSpacing = 12,
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = Icons.Create(row.Icon, Palette.Brush("Muted"), 15, 1.5);
        icon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var label = new TextBlock
        {
            Text = row.Label,
            FontSize = 12.5,
            Foreground = Palette.Brush("Muted"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        var value = new TextBlock
        {
            Text = row.Value,
            FontSize = 12.5,
            Foreground = Palette.Brush("Text"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(value, 2);
        grid.Children.Add(value);

        return grid;
    }

    /// <summary>
    /// The Welcome card is now a factory reset: restore every locally-stored
    /// setting to its default and clear OobeDone so the wizard runs on the NEXT
    /// launch (not this one — the user asked for "next startup"). Guarded by
    /// the reset capability and an explicit confirmation because it wipes
    /// preferences, permissions, access control and the fleet link.
    /// </summary>
    private async void OnRerunOobe(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null) return;

        if (!await AuthDialogs.RequireAsync(XamlRoot, AccessControl.ActReset))
        {
            return;
        }

        var confirm = new ContentDialog
        {
            Title = Localization.T("Oobe_ResetTitle"),
            Content = Localization.T("Oobe_ResetConfirm"),
            PrimaryButtonText = Localization.T("Action_OK"),
            SecondaryButtonText = Localization.T("Action_Cancel"),
            DefaultButton = ContentDialogButton.Secondary,
            XamlRoot = XamlRoot,
        };
        ShellTheme.ApplyTo(confirm);
        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        AppSettings.FactoryReset();
        App.DevLog("factory reset requested from About welcome card; OOBE queued for next launch");

        var done = new ContentDialog
        {
            Title = Localization.T("Oobe_ResetTitle"),
            Content = Localization.T("Oobe_ResetDone"),
            CloseButtonText = Localization.T("Action_OK"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        ShellTheme.ApplyTo(done);
        await done.ShowAsync();
    }

    // ===================== developer mode easter egg =====================

    /// <summary>Logo clicks since the last unlock. Six spins the logo open.</summary>
    private int _devTaps;

    private void OnLogoClick(object sender, RoutedEventArgs e)
    {
        // The logo still spins — a dead click would look broken — but a region
        // that loses developer options never opens the page. Showing the reason
        // beats silently dropping the taps: otherwise six clicks appear to do
        // nothing at all.
        if (RegionPolicy.CurrentLacks(Capability.DeveloperOptions))
        {
            App.DevLog("developer options blocked by region policy");
            ShowRegionNotice();
            return;
        }

        _devTaps++;
        App.DevLog($"logo click {_devTaps}");
        SpinLogo();

        if (_devTaps < 6)
        {
            return;
        }

        _devTaps = 0;
        MainWindow.Shell?.ShowDevPage();
    }

    /// <summary>Says why a region-restricted action did nothing.</summary>
    private void ShowRegionNotice()
    {
        UpdateStatusText.Text = Localization.T("Dev_RegionBlocked");
        UpdateStatusText.Foreground = Palette.Brush("Muted");
        UpdateStatusText.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        UpdateStatusText.Visibility = Visibility.Visible;
    }

    /// <summary>One full, silky turn per tap. Restarting the storyboard from
    /// the transform's *current* angle means rapid taps simply stack turns
    /// without snapping back — the rotation always continues where it is.</summary>
    private void SpinLogo()
    {
        var turn = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = LogoRotate.Angle,
            To = LogoRotate.Angle + 360,
            Duration = new Duration(TimeSpan.FromMilliseconds(700)),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CircleEase
            {
                EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut,
            },
        };

        var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(turn, LogoRotate);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(turn, "Angle");
        story.Children.Add(turn);
        story.Begin();
    }

    // ===================== echo cave =====================
    //
    // Quotes live ONLY in WinDF-NES/echo-cave (main:cave.json) — fetched
    // live, no embedded seed pool, so the repo is the single source of truth.
    // People contribute there via PRs; merging = approved. Drawing walks a
    // shuffled order, so nothing repeats until every text has played once.

    private const string CaveUrl =
        "https://raw.githubusercontent.com/WinDF-NES/echo-cave/main/cave.json";

    private const int CaveRefreshMinutes = 5;

    private List<string> _cavePool = new();
    private List<int> _caveOrder = new();
    private int _caveOrderPos;
    private DateTime _caveFetchedAt = DateTime.MinValue;
    private bool _caveTyping;
    private string _caveFull = "";
    private int _cavePos;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _caveTimer;

    private async Task LoadCavePoolAsync()
    {
        try
        {
            using var http = new HttpClient();
            http.Timeout = TimeSpan.FromSeconds(5);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("SevenEndpoint-Console");

            var json = await http.GetStringAsync(CaveUrl);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("texts", out var arr)
                || arr.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            var fetched = arr.EnumerateArray()
                .Select(e => e.GetString())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s!)
                .ToList();
            if (fetched.Count > 0)
            {
                _cavePool = fetched;
                _caveFetchedAt = DateTime.UtcNow;
                ResetCaveOrder();
            }
        }
        catch
        {
            // offline — keep whatever pool we already have (possibly none)
        }
    }

    private void ResetCaveOrder()
    {
        _caveOrder = Enumerable.Range(0, _cavePool.Count).ToList();
        // Fisher–Yates
        for (int i = _caveOrder.Count - 1; i > 0; i--)
        {
            int j = Random.Shared.Next(i + 1);
            (_caveOrder[i], _caveOrder[j]) = (_caveOrder[j], _caveOrder[i]);
        }
        _caveOrderPos = 0;
    }

    private void OnCaveClick(object sender, RoutedEventArgs e)
        => App.Guard("about.cave", () => CaveClickCore());

    private async Task CaveClickCore()
    {
        // mid-type click lands the rest instantly instead of redrawing
        if (_caveTyping)
        {
            _caveTimer?.Stop();
            CaveText.Text = _caveFull;
            _caveTyping = false;
            return;
        }

        // live source: refresh when the pool is empty or going stale
        if (_cavePool.Count == 0
            || (DateTime.UtcNow - _caveFetchedAt).TotalMinutes >= CaveRefreshMinutes)
        {
            CaveText.Text = Localization.T("About_UpdateChecking");
            CaveText.Foreground = Palette.Brush("Muted");
            await LoadCavePoolAsync();
        }

        if (_cavePool.Count == 0)
        {
            CaveText.Text = Localization.T("Cave_Offline");
            CaveText.Foreground = Palette.Brush("Muted");
            return;
        }

        // every text plays once before any repeat: walk the shuffled order and
        // only reshuffle once the previous pass is exhausted
        if (_caveOrderPos >= _caveOrder.Count)
        {
            ResetCaveOrder();
        }

        var text = _cavePool[_caveOrder[_caveOrderPos++]];
        _caveFull = text;
        _cavePos = 0;
        CaveText.Text = "";
        CaveText.Foreground = Palette.Brush("Text");
        _caveTyping = true;

        var timer = Microsoft.UI.Dispatching.DispatcherQueue
            .GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(26);
        timer.Tick += (s, e2) =>
        {
            _cavePos++;
            if (_cavePos >= _caveFull.Length)
            {
                CaveText.Text = _caveFull;
                timer.Stop();
                _caveTyping = false;
                return;
            }

            CaveText.Text = _caveFull[.._cavePos] + "▌"; // typing cursor
        };
        timer.Start();
        _caveTimer = timer;
    }

    // ===================== maintenance =====================

    private bool _checking;
    private CancellationTokenSource? _updateCts;

    private void BuildChannelCombo()
    {
        ChannelCombo.Items.Clear();
        // index order must match the UpdateChannel enum: Ga, Preview, Experimental
        ChannelCombo.Items.Add(Localization.T("About_ChannelGA"));
        ChannelCombo.Items.Add(Localization.T("About_ChannelPreview"));
        ChannelCombo.Items.Add(Localization.T("About_ChannelExp"));
        ChannelCombo.SelectedIndex = (int)AppSettings.Channel;
    }

    private void OnChannelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedIndex: >= 0 } combo)
        {
            return;
        }

        AppSettings.SetUpdateChannel((UpdateChannel)combo.SelectedIndex);

        // the previous check result belonged to the old channel — drop it
        UpdateStatusText.Visibility = Visibility.Collapsed;
    }

    private void OnCheckUpdate(object sender, RoutedEventArgs e)
        => App.Guard("about.checkUpdate", CheckUpdateCore);

    private async Task CheckUpdateCore()
    {
        if (_checking)
        {
            return;
        }

        if (RegionPolicy.CurrentLacks(Capability.UpdateCheck))
        {
            // Same rule as the developer page: explain instead of doing nothing.
            UpdateButton.IsEnabled = false;
            UpdateStatusText.Text = Localization.T("About_UpdateBlocked");
            UpdateStatusText.Foreground = Palette.Brush("Muted");
            UpdateStatusText.Visibility = Visibility.Visible;
            return;
        }

        _checking = true;
        UpdateButton.IsEnabled = false;
        UpdateStatusText.Text = Localization.T("About_UpdateChecking");
        UpdateStatusText.Foreground = Palette.Brush("Muted");
        UpdateStatusText.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        UpdateStatusText.Visibility = Visibility.Visible;

        try
        {
            // One metadata race resolves both the version and the installer
            // assets, so the prompt and the download always target the same tag.
            var release = await UpdateService.FetchChannelReleaseAsync(AppSettings.Channel);
            var route = UpdateService.LastSource is { } src ? $" · {src}" : "";
            var available = release is not null
                            && UpdateService.IsNewer(release.Version, AppInfo.Version);

            UpdateStatusText.Text = (release is null
                ? Localization.T("About_UpdateFail")
                : available
                    ? $"{Localization.T("About_UpdateFound")}  v{release.Version}"
                    : Localization.T("About_UpdateLatest")) + route;
            if (available)
            {
                UpdateStatusText.Foreground = Palette.Brush("Accent");
                UpdateStatusText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;

                var ask = new ContentDialog
                {
                    Title = Localization.T("About_UpdateAskTitle"),
                    Content = Localization.T("About_UpdateAskBody").Replace("{0}", release!.Version),
                    PrimaryButtonText = Localization.T("About_UpdateInstall"),
                    SecondaryButtonText = Localization.T("About_UpdateLater"),
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = XamlRoot,
                };
                ShellTheme.ApplyTo(ask);
                if (await ask.ShowAsync() == ContentDialogResult.Primary)
                {
                    await InstallUpdateCoreAsync(release!);
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog("about: update check failed — " + ex.Message);
            UpdateStatusText.Text = Localization.T("About_UpdateFail");
            UpdateStatusText.Foreground = Palette.Brush("Muted");
        }
        finally
        {
            // A failed check must never leave the button disabled forever.
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateButton.IsEnabled = true;
            _checking = false;
        }
    }

    private void OnCancelUpdate(object sender, RoutedEventArgs e)
    {
        var cts = _updateCts;
        if (cts is null || cts.IsCancellationRequested) return;
        UpdateCancelButton.IsEnabled = false;
        UpdateStatusText.Text = Localization.T("About_UpdateCancelling");
        cts.Cancel();
    }

    private async Task InstallUpdateCoreAsync(UpdateRelease release)
    {
        UpdateButton.IsEnabled = false;
        UpdateCancelButton.Visibility = Visibility.Visible;
        UpdateCancelButton.IsEnabled = true;
        UpdateProgress.Value = 0;
        UpdateProgress.IsIndeterminate = false;
        UpdateProgress.Visibility = Visibility.Visible;
        using var cts = new CancellationTokenSource();
        _updateCts = cts;

        var progress = new Progress<string>(p => _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (p.StartsWith("downloading", StringComparison.Ordinal))
            {
                var pctText = p.Contains('%') ? p[(p.IndexOf(' ') + 1)..] : "";
                UpdateStatusText.Text = Localization.T("About_UpdateDownloading")
                    .Replace("{0}", pctText);
                if (int.TryParse(pctText.TrimEnd('%'), out var value))
                    UpdateProgress.Value = value;
            }
            else if (p == "verified")
            {
                UpdateStatusText.Text = Localization.T("About_UpdateVerifying");
                UpdateProgress.Value = 100;
            }
        }));

        try
        {
            var installer = await UpdateInstaller.PrepareAsync(release, progress, cts.Token);
            UpdateStatusText.Text = Localization.T("About_UpdateLaunching");
            UpdateInstaller.Launch(installer);
            Application.Current.Exit();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            App.DevLog("about: update download cancelled");
            UpdateStatusText.Text = Localization.T("About_UpdateCancelled");
            UpdateStatusText.Foreground = Palette.Brush("Muted");
            UpdateStatusText.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        }
        catch (Exception ex)
        {
            App.DevLog("about: update install failed — " + ex.Message);
            UpdateStatusText.Text = Localization.T("About_UpdateInstallFailed").Replace("{0}", ex.Message);
            UpdateStatusText.Foreground = Palette.Brush("Muted");
            UpdateStatusText.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        }
        finally
        {
            _updateCts = null;
            UpdateCancelButton.Visibility = Visibility.Collapsed;
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateButton.IsEnabled = true;
        }
    }

    private void OnRestoreDefaults(object sender, RoutedEventArgs e)
        => App.Guard("about.restore", () => RestoreDefaultsCore());

    /// <summary>Opens the plugin manager from the recovery section of About.</summary>
    private void OnOpenPluginManager(object sender, RoutedEventArgs e)
        => MainWindow.Shell?.OpenTag("plugins");

    private async Task RestoreDefaultsCore()
    {
        if (!await AuthDialogs.RequireAsync(XamlRoot, AccessControl.ActReset))
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = Localization.T("About_Restore"),
            Content = Localization.T("About_RestoreConfirm"),
            PrimaryButtonText = Localization.T("Action_OK"),
            SecondaryButtonText = Localization.T("Action_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        ShellTheme.ApplyTo(dialog);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        // Preference-level reset only: accent, theme, language. Protection
        // settings live on the endpoint service and are deliberately untouched.
        AppSettings.SetAccent(AccentPalette.Default);
        AccentPalette.Apply(AccentPalette.Default, animate: true);

        AppSettings.SetTheme(ThemeMode.Follow);
        MainWindow.Shell?.ApplyThemeMode(ThemeMode.Follow);

        AppSettings.SetLanguage(Localization.DefaultId);
        // SetLanguage fires Localization.Changed when the id actually changes,
        // which makes MainWindow rebuild the chrome and this page — so the reset
        // is visible at once. Do not call ReloadChrome() here: it runs before
        // the queued animated rebuild and its guard would swallow the transition.
        Localization.SetLanguage(Localization.DefaultId);
    }
}
