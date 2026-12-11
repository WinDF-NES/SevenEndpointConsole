using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;
using Windows.Storage.Pickers;

namespace SevenEndpoint.Console.Views;

public sealed partial class ScanPage : Page
{
    /// <summary>One selectable drive row for the full-scan card.</summary>
    public sealed class DriveRow : INotifyPropertyChanged
    {
        public DriveRow(string root, string label, string size, bool selected)
        {
            Root = root;
            var baseName = string.IsNullOrWhiteSpace(label) ? root : label;
            Label = baseName + " (" + root.TrimEnd('\\') + ") · " + size;
            _selected = selected;
        }

        public string Root { get; }
        public string Label { get; }

        private bool _selected;
        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>One malware finding with a per-row decision. The engine service
    /// already resolved the relative name to an absolute path, so no caller
    /// has to guess a root any more (that used to break multi-drive scans).</summary>
    public sealed class ThreatRow : INotifyPropertyChanged
    {
        public ThreatRow(EngineVerdict verdict)
        {
            Verdict = verdict;
            FullPath = verdict.File;
            Name = string.IsNullOrWhiteSpace(Path.GetFileName(verdict.File))
                ? verdict.File : Path.GetFileName(verdict.File);
            ScoreText = verdict.Score == "-" || verdict.Score == "None"
                ? "" : Localization.T("Cloud_Score") + " " + verdict.Score;
            _selected = true;
        }

        public EngineVerdict Verdict { get; }
        public string FullPath { get; }
        public string Name { get; }
        public string ScoreText { get; }

        private bool _selected;
        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>Everything one run produced, including partial results.</summary>
    private sealed record ScanRun(
        List<EngineVerdict> Findings, int Checked, int Threats, int Skipped,
        int Errors, bool TimedOut, bool Truncated, bool Canceled);

    // Navigation recreates the page, so the user's drive ticks and the system
    // directory switch live here rather than in instance state.
    private static readonly Dictionary<string, bool> DriveSelection = new();
    private static bool s_includeSystem;

    private CancellationTokenSource? _cts;
    private readonly List<DriveRow> _drives = new();
    private readonly List<ThreatRow> _threats = new();
    private bool _busy;
    private bool _picking;
    private bool _initialised;
    private double _lastPercent;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _uiQueue;

    public ScanPage()
    {
        InitializeComponent();
        DataContext = MainWindow.Shell!.Vm;
        // Every UI touch from the scan pipeline funnels through this queue.
        // The pipeline resumes on pool threads (Task.Run inside the engine
        // service), and one Progress<T> created off the UI thread is enough to
        // crash the process with a cross-thread COMException.
        _uiQueue = DispatcherQueue;

        // The page is cached, so Loaded fires on every visit. The first visit
        // warms the engine and builds everything; later visits only refresh the
        // parts that can change outside this page (engine availability, the
        // drive list) and leave a running scan's progress untouched.
        Loaded += async (_, _) =>
        {
            ApplyResponsiveColumns();
            if (!_initialised)
            {
                _initialised = true;
                // Extracting the embedded 31 MB model is disk I/O: warm it up
                // off the UI thread so the first click never hitches.
                try { await Task.Run(() => { _ = LocalEngineService.Available; }); }
                catch (Exception ex) { App.DevLog("scan: warmup — " + ex.Message); }
                Refresh();
                App.Guard("scan.headless", RunHeadlessProbeAsync);
            }
            else
            {
                RefreshEngineStatus();
                RefreshDrives();
            }
        };

        // Narrow viewports must stack the two-column cards instead of clipping
        // the right card off-screen (the shell sidebar eats ~200px, so even a
        // 1280px window leaves less than the 550px the full-scan row demanded).
        Root.SizeChanged += (_, _) => ApplyResponsiveColumns();

        // No Cancel on Unloaded: with the page cached, switching away must let
        // a running scan continue in the background; the process ending is what
        // stops it for real.

        // Dynamic brushes re-pin themselves on a theme flip; this just keeps
        // the status dot's semantic colour correct after a state change.
        Root.ActualThemeChanged += (_, _) => ApplyDynamicBrushes();
    }

    /// <summary>Collapses the two-column card rows to stacked single columns
    /// when the viewport cannot fit both columns at their minimum widths.
    /// Idempotent: re-applying the same shape is a no-op.</summary>
    private void ApplyResponsiveColumns()
    {
        try
        {
            var narrow = Root.ActualWidth < 640;

            // ModeGrid: file + quick scan cards. The stacked shape needs row
            // definitions too — a single shared column with no rows would
            // draw both cards on top of each other.
            if (narrow)
            {
                if (ModeGrid.RowDefinitions.Count == 0)
                {
                    ModeGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
                    ModeGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
                }
                if (ModeGrid.ColumnDefinitions.Count != 1)
                {
                    ModeGrid.ColumnDefinitions.Clear();
                    ModeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    ModeGrid.ColumnSpacing = 0;
                }
                Grid.SetColumn(FileCard, 0);
                Grid.SetRow(FileCard, 0);
                Grid.SetColumn(QuickCard, 0);
                Grid.SetRow(QuickCard, 1);
                QuickCard.Margin = new Thickness(0, 14, 0, 0);
            }
            else
            {
                if (ModeGrid.RowDefinitions.Count != 0) ModeGrid.RowDefinitions.Clear();
                if (ModeGrid.ColumnDefinitions.Count != 2)
                {
                    ModeGrid.ColumnDefinitions.Clear();
                    ModeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 260 });
                    ModeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 260 });
                    ModeGrid.ColumnSpacing = 14;
                }
                Grid.SetColumn(FileCard, 0);
                Grid.SetRow(FileCard, 0);
                Grid.SetColumn(QuickCard, 1);
                Grid.SetRow(QuickCard, 0);
                QuickCard.Margin = new Thickness(0);
            }

            // FullGrid: drive list + action column, same row treatment.
            if (narrow)
            {
                if (FullGrid.RowDefinitions.Count == 0)
                {
                    FullGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
                    FullGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
                }
                if (FullGrid.ColumnDefinitions.Count != 1)
                {
                    FullGrid.ColumnDefinitions.Clear();
                    FullGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    FullGrid.ColumnSpacing = 0;
                }
                Grid.SetColumn(FullDrivesPanel, 0);
                Grid.SetRow(FullDrivesPanel, 0);
                Grid.SetColumn(FullActionsPanel, 0);
                Grid.SetRow(FullActionsPanel, 1);
                FullActionsPanel.Margin = new Thickness(0, 12, 0, 0);
            }
            else
            {
                if (FullGrid.RowDefinitions.Count != 0) FullGrid.RowDefinitions.Clear();
                if (FullGrid.ColumnDefinitions.Count != 2)
                {
                    FullGrid.ColumnDefinitions.Clear();
                    FullGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });
                    FullGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
                    FullGrid.ColumnSpacing = 20;
                }
                Grid.SetColumn(FullDrivesPanel, 0);
                Grid.SetRow(FullDrivesPanel, 0);
                Grid.SetColumn(FullActionsPanel, 1);
                Grid.SetRow(FullActionsPanel, 0);
                FullActionsPanel.Margin = new Thickness(0);
            }
        }
        catch (Exception ex)
        {
            // A layout helper must never take the page down; the XAML defaults
            // remain usable.
            App.DevLog("scan: responsive layout — " + ex.Message);
        }
    }

    private async Task RunHeadlessProbeAsync()
    {
        // Headless probe: drive one bounded scan so the determinate bar,
        // result text and threat card can be inspected in a screenshot
        // without clicking through UIA.
        var probe = Environment.GetEnvironmentVariable("SEVENENDPOINT_SCAN_PAGE_PROBE");
        if (!string.IsNullOrEmpty(probe))
        {
            _drives.Clear();
            _drives.Add(new DriveRow(probe!, "Probe volume", "scan target", true));
            DriveList.ItemsSource = _drives.ToList();
            await RunTargetsAsync(new List<string> { probe! });
        }
    }

    private void Refresh()
    {
        RefreshEngineStatus();
        ResetResultArea();
        RefreshDrives();
    }

    /// <summary>Engine status only — safe to re-run on every visit because it
    /// never touches scan progress or results.</summary>
    private void RefreshEngineStatus()
    {
        var ready = LocalEngineService.Available;
        EngineTitle.Text = Localization.T(ready ? "Scan_EngineReady" : "Scan_EngineMissing");
        EngineDetail.Text = LocalEngineService.StatusText();
        ApplyDynamicBrushes();
    }

    /// <summary>Clears the progress/result/threat area. Only for a fresh start,
    /// never when a scan may still be running.</summary>
    private void ResetResultArea()
    {
        ScanBar.Value = 0;
        ProgressText.Text = "";
        ResultText.Text = "";
        ActionText.Text = "";
        ThreatCard.Visibility = Visibility.Collapsed;
        _threats.Clear();
        ThreatList.ItemsSource = null;
    }

    private void RefreshDrives()
    {
        _drives.Clear();
        foreach (var info in DriveInfo.GetDrives())
        {
            try
            {
                if (!info.IsReady) continue;
                if (info.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                var root = info.RootDirectory.FullName;
                var label = string.IsNullOrWhiteSpace(info.VolumeLabel) ? info.Name : info.VolumeLabel;
                var selected = DriveSelection.TryGetValue(root, out var saved)
                    ? saved
                    : info.DriveType == DriveType.Fixed;
                DriveSelection[root] = selected;
                _drives.Add(new DriveRow(root, label, FormatBytes(info.TotalSize), selected));
            }
            catch (Exception ex)
            {
                // One unreadable/removable drive must not blank the whole list.
                App.DevLog("scan: drive enumerate skip — " + ex.Message);
            }
        }
        foreach (var row in _drives)
            row.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(DriveRow.Selected)) DriveSelection[row.Root] = row.Selected;
            };
        DriveList.ItemsSource = _drives.ToList();

        IncludeSystem.IsChecked = s_includeSystem;
    }

    private void ApplyDynamicBrushes()
    {
        EngineDot.Fill = Palette.DynamicBrush(LocalEngineService.Available ? "Ok" : "Warn");
    }

    private static string FormatBytes(long bytes) =>
        bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024.0 * 1024 * 1024):0.0} GB" :
        bytes >= 1024L * 1024 ? $"{bytes / (1024.0 * 1024):0} MB" : $"{bytes / 1024.0:0} KB";

    private void OnIncludeSystemChanged(object sender, RoutedEventArgs e) =>
        s_includeSystem = IncludeSystem.IsChecked == true;

    private void OnCloudClick(object sender, RoutedEventArgs e) => MainWindow.Shell?.OpenTag("cloud");

    // ===================== scan entry points =====================

    private void OnPickFile(object sender, RoutedEventArgs e)
        => App.Guard("scan.pick", OnPickFileCore);

    private async Task OnPickFileCore()
    {
        if (!EnsureEngine() || _busy || _picking) return;

        // Hold the busy state across the picker: while the file dialog was
        // open the old code left every entry point enabled, so "pick a file"
        // plus "quick scan" could run two engines concurrently.
        _picking = true;
        SetRunning(true, showStop: false);
        Windows.Storage.StorageFile? file = null;
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,
                WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.Shell));
            picker.FileTypeFilter.Add("*");
            file = await picker.PickSingleFileAsync();
        }
        finally
        {
            _picking = false;
            if (file is null) SetRunning(false); // user cancelled the dialog
        }
        if (file is null) return;

        await RunAsync(async ct =>
        {
            Prepare();
            ProgressText.Text = Localization.T("Scan_Preparing");
            EngineVerdict v;
            try
            {
                v = await LocalEngineService.ScanFileAsync(file.Path, ct);
            }
            catch (TimeoutException)
            {
                // A hung engine on a huge image must end in words, not an
                // indeterminate bar that never resolves.
                return new ScanRun(new List<EngineVerdict>(), 0, 0, 0, 0,
                    TimedOut: true, Truncated: false, Canceled: false);
            }
            var found = v.Malware ? new List<EngineVerdict> { v } : new List<EngineVerdict>();
            return new ScanRun(found, 1, found.Count, 0, v.Error ? 1 : 0, false, false, false);
        }, Path.GetFileName(file.Path));
    }

    private void OnQuick(object sender, RoutedEventArgs e)
        => App.Guard("scan.quick", OnQuickCore);

    private async Task OnQuickCore()
    {
        if (!EnsureEngine() || _busy || _picking) return;
        var targets = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads",
            Path.GetTempPath(),
        }.Where(Directory.Exists).ToList();
        if (targets.Count == 0)
        {
            ResultCard.Visibility = Visibility.Visible;
            ResultText.Text = Localization.T("Scan_NoTargets");
            return;
        }
        await RunTargetsAsync(targets);
    }

    private void OnFull(object sender, RoutedEventArgs e)
        => App.Guard("scan.full", OnFullCore);

    private async Task OnFullCore()
    {
        if (!EnsureEngine() || _busy || _picking) return;
        var selected = _drives.Where(d => d.Selected).Select(d => d.Root).ToList();
        if (selected.Count == 0)
        {
            ResultCard.Visibility = Visibility.Visible;
            ResultText.Text = Localization.T("Scan_NoDrives");
            return;
        }
        await RunTargetsAsync(selected);
    }

    private Task RunTargetsAsync(List<string> targets) => RunAsync(async ct =>
    {
        Prepare();
        var all = new List<EngineVerdict>();
        var checkedCount = 0;
        var threats = 0;
        var skipped = 0;
        var errors = 0;
        var timedOut = false;
        var truncated = false;
        var canceled = false;

        for (var i = 0; i < targets.Count; i++)
        {
            if (ct.IsCancellationRequested) { canceled = true; break; }
            var index = i;
            // Created on the UI thread every iteration: RunTargetsAsync stays
            // on the caller's context (no ConfigureAwait below), and a bridge
            // built off-thread would invoke its callback on the pool, which
            // crashes the moment it touches a control.
            var bridge = new Progress<EngineScanProgress>(p =>
                _uiQueue.TryEnqueue(() => UiSafe.Run("ScanPage.xaml.cs:319", () => OnEngineProgress(p, index, targets.Count, targets[index]))));

            var options = new EngineScanOptions
            {
                IncludeSystemDirs = s_includeSystem,
                MaxCandidates = 20000,
                BatchSize = 2000,
                BatchTimeout = TimeSpan.FromMinutes(4),
                // The walk runs on a pool thread with live progress reports, so
                // it no longer needs the tiny budget that once protected the UI
                // thread. 12s truncated a big volume after a corner of it and
                // read as "the scan stopped by itself"; 2 minutes still bounds
                // the phase while covering real disks.
                EnumerationBudget = TimeSpan.FromSeconds(120),
            };
            var outcome = await LocalEngineService
                .ScanTreeAsync(targets[i], options, bridge, ct);

            all.AddRange(outcome.Findings);
            checkedCount += outcome.Checked;
            threats += outcome.Threats;
            skipped += outcome.Skipped;
            errors += outcome.Errors;
            timedOut |= outcome.TimedOut;
            truncated |= outcome.Truncated;
            if (outcome.Canceled || ct.IsCancellationRequested) { canceled = true; break; }
        }

        // The model false-positives on our own bundle (measured: cloud score 100
        // vs threshold 99). Drop self-detections so a full-disk scan never ends
        // with the console reporting — or quarantining — itself.
        all.RemoveAll(f => DownloadGuard.IsOwnBuild(f.File));
        threats = all.Count;

        return new ScanRun(all, checkedCount, threats, skipped, errors,
            timedOut, truncated, canceled);
    }, string.Join(", ", targets));

    private void Prepare()
    {
        ResultCard.Visibility = Visibility.Visible;
        _lastPercent = 0;
        // Preparation (enumeration + staging) has no honest percentage, so the
        // bar runs indeterminate until the first real checked/total arrives —
        // a static 0% for fifteen seconds is what users read as a hang.
        ScanBar.IsIndeterminate = true;
        ScanBar.Value = 0;
        ProgressText.Text = Localization.T("Scan_Preparing");
        ResultText.Text = "";
        ActionText.Text = "";
        ThreatCard.Visibility = Visibility.Collapsed;
        _threats.Clear();
        ThreatList.ItemsSource = null;
    }

    /// <summary>Real percentage across all selected targets. Each target
    /// contributes one equal slice; inside a slice the engine's own
    /// checked/total ratio drives the bar. The preparation phases (walking
    /// the volume, staging links) run the bar indeterminate instead.</summary>
    private void OnEngineProgress(EngineScanProgress p, int index, int count, string target)
    {
        // Feed the process-wide hub so the localhost Bridge can hand the same
        // progress to ClassIsland (or any other local client) via /api/status.
        ScanStatusHub.EngineProgress(p, index, count, target);

        if (p.Phase != "scan" || p.Total <= 0)
        {
            ScanBar.IsIndeterminate = true;
            ProgressText.Text = p.Phase == "stage"
                ? string.Format(Localization.T("Scan_Staging"), p.Current, target)
                : Localization.T("Scan_Preparing");
            return;
        }

        var slice = 100.0 / Math.Max(count, 1);
        var inside = Math.Min(1.0, (double)p.Checked / p.Total);
        var percent = Math.Min(99, slice * (index + inside));
        // Verdicts arrive on pool threads; posts can interleave. Never let the
        // bar walk backwards while the count is still climbing.
        _lastPercent = Math.Max(_lastPercent, percent);
        ScanBar.IsIndeterminate = false;
        ScanBar.Value = _lastPercent;
        ProgressText.Text = string.Format(Localization.T("Scan_Percent"),
            p.Checked, p.Total, (int)_lastPercent, p.Threats, target);
    }

    private async Task RunAsync(Func<CancellationToken, Task<ScanRun>> work, string target)
    {
        if (_busy) return;
        _busy = true;

        Cancel(); // cancel a stale run without touching the new one below
        var cts = new CancellationTokenSource();
        _cts = cts;
        var ct = cts.Token;
        SetRunning(true);
        ScanStatusHub.EngineStart(target);
        ResultText.Text = string.Format(Localization.T("Scan_Running"), target);

        ScanRun? run = null;
        Exception? error = null;
        try
        {
            run = await work(ct);
        }
        catch (OperationCanceledException)
        {
            run = new ScanRun(new List<EngineVerdict>(), 0, 0, 0, 0, false, false, true);
        }
        catch (Exception ex)
        {
            error = ex;
            App.DevLog("scan: " + ex.Message);
        }
        finally
        {
            // Token bookkeeping is thread-agnostic. Everything that touches a
            // control is posted to the UI queue: the pipeline resumes on pool
            // threads and a direct assignment here is a cross-thread crash.
            if (ReferenceEquals(_cts, cts)) _cts = null;
            cts.Dispose();
            _busy = false;
        }

        _uiQueue.TryEnqueue(() =>
        UiSafe.Run("ScanPage.xaml.cs:427", () => {
            SetRunning(false);
            var verdict = error is not null ? "error"
                : run is { Canceled: true } ? "canceled"
                : run is { Threats: > 0 } ? "threats" : "clean";
            ScanStatusHub.EngineEnd(run?.Threats ?? 0, verdict);
            ScanBar.IsIndeterminate = false;
            // 100% belongs to a completed run only. Jumping the bar to full on
            // a cancel or an error read as "the scan finished successfully".
            if (error is null && run is { Canceled: false }) ScanBar.Value = 100;
            if (error is not null)
            {
                ResultText.Text = string.Format(Localization.T("Scan_Error"), error.Message);
                return;
            }
            if (run is not null) ShowResult(run);
        }));
    }

    private void SetRunning(bool on, bool showStop = true)
    {
        // While the file picker owns the screen there is no scan to stop, so
        // the stop button stays hidden even though the entries are locked.
        StopButton.Visibility = on && showStop ? Visibility.Visible : Visibility.Collapsed;
        FileButton.IsEnabled = !on;
        QuickButton.IsEnabled = !on;
        FullButton.IsEnabled = !on;
        CloudLink.IsEnabled = !on;
        IncludeSystem.IsEnabled = !on;
    }

    private void ShowResult(ScanRun run)
    {
        if (run.Canceled)
        {
            ProgressText.Text = "";
            ResultText.Text = Localization.T("Scan_Stopped");
            return;
        }

        ProgressText.Text = string.Format(Localization.T("Scan_Progress"), run.Checked);
        var notes = new List<string>
        {
            string.Format(Localization.T("Scan_Done"), run.Checked, run.Threats),
        };
        if (run.Checked == 0 && run.Threats == 0)
            notes.Add(Localization.T("Scan_NoCandidates"));
        // Errors (read failures) used to be counted but never shown — the user
        // had no way to know part of the volume could not be read. The
        // "inaccessible files" label already covers both categories.
        if (run.Skipped + run.Errors > 0)
            notes.Add(string.Format(Localization.T("Scan_Skipped"), run.Skipped + run.Errors));
        if (run.Truncated)
            notes.Add(Localization.T("Scan_Truncated"));
        if (run.TimedOut)
            notes.Add(Localization.T("Scan_Timeout"));
        ResultText.Text = string.Join(" · ", notes);

        _threats.Clear();
        foreach (var v in run.Findings) _threats.Add(new ThreatRow(v));
        ThreatList.ItemsSource = _threats.ToList();
        ThreatCard.Visibility = _threats.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActionText.Text = "";
    }

    private bool EnsureEngine()
    {
        if (LocalEngineService.Available) return true;
        ResultCard.Visibility = Visibility.Visible;
        ResultText.Text = Localization.T("Scan_EngineMissingHint");
        return false;
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        Cancel();
        ResultText.Text = Localization.T("Scan_Stopped");
    }

    private void Cancel()
    {
        try { _cts?.Cancel(); } catch { }
    }

    // ===================== threat decisions =====================

    private void OnQuarantineSelected(object sender, RoutedEventArgs e)
    {
        var rows = _threats.Where(r => r.Selected).ToList();
        var n = 0;
        var failed = 0;
        foreach (var row in rows)
        {
            try
            {
                if (QuarantineStore.Add(row.FullPath, row.FullPath, ParseScore(row.Verdict.Score)) is not null)
                {
                    n++;
                    Remove(row);
                }
                else failed++;
            }
            catch (Exception ex) { failed++; App.DevLog("scan quarantine: " + ex.Message); }
        }
        ReportAction(Localization.T("Scan_Quarantined"), n, failed);
    }

    private void OnDeleteSelected(object sender, RoutedEventArgs e)
    {
        var rows = _threats.Where(r => r.Selected).ToList();
        var n = 0;
        var failed = 0;
        foreach (var row in rows)
        {
            try
            {
                if (DownloadGuard.RecycleToBin(row.FullPath))
                {
                    n++;
                    Remove(row);
                }
                else failed++;
            }
            catch (Exception ex) { failed++; App.DevLog("scan delete: " + ex.Message); }
        }
        ReportAction(Localization.T("Scan_Deleted"), n, failed);
    }

    private void OnKeepSelected(object sender, RoutedEventArgs e)
    {
        var rows = _threats.Where(r => r.Selected).ToList();
        foreach (var row in rows) Remove(row);
        ReportAction(Localization.T("Scan_Kept"), rows.Count, 0);
    }

    private void ReportAction(string template, int n, int failed)
    {
        ResultText.Text = string.Format(template, n);
        ActionText.Text = failed > 0
            ? string.Format(Localization.T("Scan_ActionFailed"), failed)
            : "";
    }

    private void Remove(ThreatRow row)
    {
        _threats.Remove(row);
        ThreatList.ItemsSource = _threats.ToList();
        if (_threats.Count == 0) ThreatCard.Visibility = Visibility.Collapsed;
    }

    private static double? ParseScore(string text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
}
