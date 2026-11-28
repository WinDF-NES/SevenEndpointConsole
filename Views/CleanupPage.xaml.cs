using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.Services;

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

    public CleanupPage()
    {
        InitializeComponent();
        DataContext = MainWindow.Shell!.Vm;

        // The first visit scans; coming back to the page keeps whatever was
        // found, because a fresh scan of every cache is a lot of disk traffic
        // for a page the user only opened to look at the numbers.
        Loaded += async (_, _) =>
        {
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
                DispatcherQueue.TryEnqueue(() => ProgressText.Text = Localization.T(key)));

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

        SelText.Text = count > 0
            ? string.Format(Localization.T("Clean_SelectedFmt"), count, FormatBytes(bytes))
            : Localization.T("Clean_SelectedNone");

        SelHint.Text = Localization.T("Clean_SelectedHint");
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1073741824) return $"{bytes / 1073741824.0:0.#} GB";
        if (bytes >= 1048576) return $"{bytes / 1048576.0:0.#} MB";
        if (bytes >= 1024) return $"{bytes / 1024.0:0} KB";
        return $"{bytes} B";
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
                DispatcherQueue.TryEnqueue(() => ProgressText.Text = Localization.T(key)));

            var outcome = await CleanupScanner.CleanAsync(
                _scan.Categories, _scan.BigFiles, _cts?.Token ?? CancellationToken.None, progress);

            App.DevLog($"cleanup: freed {outcome.FreedBytes} bytes, removed {outcome.RemovedFiles} files, " +
                       $"{outcome.FailedFiles} failed");

            // The scan is stale the moment the first file goes, so the numbers
            // on screen are taken again rather than patched.
            await ScanAsync();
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
            UpdateSelection();
        }
    }
}
