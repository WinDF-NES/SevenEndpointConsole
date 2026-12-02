using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// Storage cleanup. The page finds what can go, shows what it found grouped
/// by kind, and only removes what the user ticked.
/// <para>
/// The scan runs off the UI thread — a full walk of the temp folders, the
/// browser caches and the user's own folders takes seconds, not milliseconds —
/// and the progress line says which family is being worked on so the wait is
/// never a mystery. Cleaning happens only after a confirmation that spells
/// out how much is about to go.
/// </para>
/// </summary>
public sealed partial class CleanupPage : Page
{
    private CleanupScan? _scan;
    private CancellationTokenSource? _cts;
    private bool _running;

    // Installed programs live in the same page now; the registry read is
    // independent of the disk scan, so it starts alongside it rather than
    // making the user wait for one before seeing the other.
    private List<InstalledApp> _apps = new();
    private bool _appsLoading;

    public CleanupPage()
    {
        InitializeComponent();
        DataContext = MainWindow.Shell!.Vm;

        // The first visit scans; coming back to the page keeps whatever was
        // found, because a fresh scan of every cache is a lot of disk traffic
        // for a page the user only opened to look at the numbers.
        Loaded += async (_, _) =>
        {
            _ = LoadAppsAsync();
            if (_scan is null)
            {
                await ScanAsync();
            }
        };
    }

    // ===================== scan =====================

    private async void OnScanClick(object sender, RoutedEventArgs e) => await ScanAsync();

    private async Task ScanAsync()
    {
        if (_running) return;
        _running = true;

        ScanButton.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressText.Text = Localization.T("Clean_Scanning");

        _cts?.Cancel();
        _cts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<string>(key =>
                DispatcherQueue.TryEnqueue(() => UiSafe.Run("CleanupPage.xaml.cs:77", () => ProgressText.Text = Localization.T(key))));

            var started = DateTime.UtcNow;
            var scan = await CleanupScanner.ScanAsync(_cts.Token, progress);
            App.DevLog($"cleanup: scan took {(DateTime.UtcNow - started).TotalSeconds:0.0}s, " +
                       $"{scan.Categories.Count} categories, {scan.TotalCount} files, {scan.TotalLabel}");

            // The old scan's rows must stop reporting, or a tick on a stale
            // row would change the total of a scan that is already gone.
            Unsubscribe();

            _scan = scan;
            foreach (var cat in scan.Categories) cat.PropertyChanged += OnSelectionChanged;
            foreach (var file in scan.BigFiles) file.PropertyChanged += OnSelectionChanged;

            CatList.ItemsSource = scan.Categories;
            BigList.ItemsSource = scan.BigFiles;
            BigEmpty.Visibility = scan.BigFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            StatTotal.Text = scan.TotalLabel;
            StatCats.Text = scan.Categories.Count.ToString();
            StatItems.Text = scan.TotalCount.ToString();

            UpdateSelection();
        }
        catch (OperationCanceledException)
        {
            App.DevLog("cleanup: scan cancelled");
        }
        catch (Exception ex)
        {
            App.DevLog("cleanup: scan failed — " + ex.Message);
            ProgressText.Text = ex.Message;
        }
        finally
        {
            _running = false;
            ScanButton.IsEnabled = true;
            ProgressPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void Unsubscribe()
    {
        if (_scan is null) return;

        foreach (var cat in _scan.Categories) cat.PropertyChanged -= OnSelectionChanged;
        foreach (var file in _scan.BigFiles) file.PropertyChanged -= OnSelectionChanged;
    }

    // ===================== selection =====================

    private void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
        => DispatcherQueue.TryEnqueue(UpdateSelection);

    /// <summary>
    /// The running total of what is ticked. Categories carry their own size;
    /// the big files are counted one by one because each one is its own
    /// decision.
    /// </summary>
    private (long Bytes, int Count) Selected()
    {
        if (_scan is null) return (0, 0);

        long bytes = 0;
        int count = 0;

        foreach (var cat in _scan.Categories.Where(c => c.Selected))
        {
            bytes += cat.Size;
            count += cat.FileCount;
        }

        foreach (var file in _scan.BigFiles.Where(f => f.Selected))
        {
            bytes += file.Size;
            count++;
        }

        return (bytes, count);
    }

    private void UpdateSelection()
    {
        var (bytes, count) = Selected();

        CleanButton.IsEnabled = count > 0;
        ClearSelButton.IsEnabled = _scan is not null && _scan.Categories.Any(c => c.Selected) ||
                                   _scan is not null && _scan.BigFiles.Any(f => f.Selected);

        SelText.Text = count > 0
            ? string.Format(Localization.T("Clean_SelectedFmt"), count, FormatBytes(bytes))
            : Localization.T("Clean_SelectedNone");
        SelText.Foreground = Palette.Brush("Text");

        SelHint.Text = Localization.T("Clean_SelectedHint");
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1073741824) return $"{bytes / 1073741824.0:0.#} GB";
        if (bytes >= 1048576) return $"{bytes / 1048576.0:0.#} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0} KB";
        return $"{bytes} B";
    }

    // ===================== card tap / clear / open location =====================

    /// <summary>
    /// The whole category card toggles its tick. A tap that started on the
    /// CheckBox itself is skipped — the box already flipped its own state and
    /// letting the event bubble would flip it right back.
    /// </summary>
    private void OnCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CleanupCategory cat })
        {
            return;
        }

        for (DependencyObject? d = e.OriginalSource as DependencyObject;
             d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is CheckBox)
            {
                return;
            }
        }

        cat.Selected = !cat.Selected;
    }

    /// <summary>Clears every tick — one click back to the safe state.</summary>
    private void OnClearSelClick(object sender, RoutedEventArgs e)
    {
        if (_scan is null) return;

        foreach (var cat in _scan.Categories.Where(c => c.Selected))
        {
            cat.Selected = false;
        }

        foreach (var file in _scan.BigFiles.Where(f => f.Selected))
        {
            file.Selected = false;
        }
    }

    /// <summary>
    /// Jumps to the big file in Explorer with it selected. Deleting is not the
    /// only thing a person wants to do with a 2 GB file they just discovered.
    /// </summary>
    private void OnOpenLocation(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CleanupItem row } ||
            string.IsNullOrWhiteSpace(row.Path))
        {
            return;
        }

        try
        {
            Process.Start("explorer.exe", $"/select,\"{row.Path}\"");
        }
        catch (Exception ex)
        {
            App.DevLog("cleanup: open location failed — " + ex.Message);
        }
    }

    // ===================== clean =====================

    private async void OnCleanClick(object sender, RoutedEventArgs e)
    {
        if (_scan is null) return;

        var (bytes, count) = Selected();
        if (count == 0) return;

        var dialog = new ContentDialog
        {
            Title = Localization.T("Clean_ConfirmTitle"),
            Content = string.Format(Localization.T("Clean_ConfirmText"), count, FormatBytes(bytes)),
            PrimaryButtonText = Localization.T("Clean_ConfirmGo"),
            SecondaryButtonText = Localization.T("Action_Cancel"),
            DefaultButton = ContentDialogButton.Secondary,
            XamlRoot = XamlRoot,
        };
        ShellTheme.ApplyTo(dialog);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        ScanButton.IsEnabled = false;
        CleanButton.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressText.Text = Localization.T("Clean_Cleaning");

        try
        {
            var progress = new Progress<string>(key =>
                DispatcherQueue.TryEnqueue(() => UiSafe.Run("CleanupPage.xaml.cs:279", () => ProgressText.Text = Localization.T(key))));

            var outcome = await CleanupScanner.CleanAsync(
                _scan.Categories, _scan.BigFiles, _cts?.Token ?? CancellationToken.None, progress);

            App.DevLog($"cleanup: freed {outcome.FreedBytes} bytes, removed {outcome.RemovedFiles} files, " +
                       $"{outcome.FailedFiles} failed");

            // The scan is stale the moment the first file goes, so the numbers
            // on screen are taken again rather than patched; afterwards the
            // pinned bar says what the clean actually did — a clean that
            // ends in a silent re-scan reads as "nothing happened".
            await ScanAsync();
            ShowCleanOutcome(outcome);
        }
        catch (Exception ex)
        {
            App.DevLog("cleanup: clean failed — " + ex.Message);
            ProgressText.Text = ex.Message;
            ProgressPanel.Visibility = Visibility.Visible;
        }
        finally
        {
            ScanButton.IsEnabled = true;
        }
    }

    /// <summary>Writes the result of the last clean into the pinned bar.</summary>
    private void ShowCleanOutcome(CleanupOutcome outcome)
    {
        SelText.Text = outcome.FailedFiles > 0
            ? string.Format(Localization.T("Clean_ResultFailFmt"),
                outcome.RemovedFiles, FormatBytes(outcome.FreedBytes), outcome.FailedFiles)
            : string.Format(Localization.T("Clean_ResultFmt"),
                outcome.RemovedFiles, FormatBytes(outcome.FreedBytes));
        SelText.Foreground = Palette.Brush("Accent");
    }

    // ===================== installed programs =====================

    private async Task LoadAppsAsync()
    {
        if (_appsLoading) return;
        _appsLoading = true;

        try
        {
            _apps = await Task.Run(InstalledApps.Read);
            ApplyAppFilter(AppSearchBox.Text);
        }
        catch (Exception ex)
        {
            App.DevLog("cleanup uninstall: reload failed — " + ex.Message);
            AppStatusText.Text = ex.Message;
            AppStatusText.Visibility = Visibility.Visible;
        }
        finally
        {
            _appsLoading = false;
        }
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _appSearchDebounce;

    private void OnAppSearchChanged(object sender, TextChangedEventArgs e)
    {
        // Debounce: one filter pass per typing pause, not per keystroke —
        // every pass swaps ItemsSource and re-realizes the visible rows.
        // Loading the list programmatically still filters immediately.
        _appSearchDebounce ??= CreateDebounce(200, () => ApplyAppFilter(AppSearchBox.Text));
        _appSearchDebounce.Stop();
        _appSearchDebounce.Start();
    }

    /// <summary>One-shot dispatcher timer used as a type-ahead debounce.</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateDebounce(
        int ms, Action action)
    {
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.IsRepeating = false;
        t.Tick += (s, e) => action();
        return t;
    }

    private void ApplyAppFilter(string? query)
    {
        var text = (query ?? "").Trim();

        var rows = text.Length == 0
            ? _apps
            : _apps.Where(a => a.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                            || a.Publisher.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();

        AppList.ItemsSource = rows;
        AppCountText.Text = string.Format(Localization.T("Un_Count"), rows.Count);

        AppStatusText.Text = rows.Count == 0 ? Localization.T("Un_Empty") : "";
        AppStatusText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnUninstallClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: InstalledApp app }) return;

        var error = InstalledApps.LaunchUninstall(app);
        if (error is null) return;

        App.DevLog($"cleanup uninstall: '{app.Name}' could not start — {error}");
        AppStatusText.Text = string.Format(Localization.T("Un_Failed"), error);
        AppStatusText.Visibility = Visibility.Visible;
    }

    private void OnForceClick(object sender, RoutedEventArgs e)
        => App.Guard("cleanup.force", () => ForceClickCore(sender));

    private async Task ForceClickCore(object sender)
    {
        if (sender is not FrameworkElement { DataContext: InstalledApp app }) return;

        if (!await ConfirmForceAsync(app)) return;

        AppStatusText.Text = Localization.T("Un_Scanning");
        AppStatusText.Visibility = Visibility.Visible;

        var error = await Task.Run(() => InstalledApps.ForceRemove(app));

        if (error is not null)
        {
            App.DevLog($"cleanup uninstall: force '{app.Name}' failed — {error}");
            AppStatusText.Text = string.Format(Localization.T("Un_Failed"), error);
            AppStatusText.Visibility = Visibility.Visible;
            return;
        }

        App.DevLog($"cleanup uninstall: force-removed '{app.Name}'");
        await LoadAppsAsync();
        AppStatusText.Text = string.Format(Localization.T("Un_Done"), app.Name);
        AppStatusText.Visibility = Visibility.Visible;
    }

    private async Task<bool> ConfirmForceAsync(InstalledApp app)
    {
        var body = string.Format(Localization.T("Un_ForceConfirm"), app.Name);
        if (app.InstallLocation.Length > 0)
        {
            body += "\n\n" + app.InstallLocation;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Localization.T("Un_Force"),
            Content = new TextBlock
            {
                Text = body,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                IsTextSelectionEnabled = true,
            },
            PrimaryButtonText = Localization.T("Un_Force"),
            CloseButtonText = Localization.T("Action_Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        ShellTheme.ApplyTo(dialog);

        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch
        {
            return false;
        }
    }
}
