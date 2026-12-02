using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;
using Windows.Storage.Pickers;

namespace SevenEndpoint.Console.Views;

public sealed partial class CloudScanPage : Page
{
    /// <summary>View-model row for the cloud's /api/history table. VerdictBrush
    /// is a shared dynamic brush, so a theme flip repaints every row.</summary>
    public sealed record CloudHistoryRow(string Name, string ScoreText, string Verdict, Brush VerdictBrush, string Time);

    // One client for the app's lifetime. The page used to construct a new
    // HttpClient on every visit and never dispose it, leaking a socket per
    // navigation; it also had no way to cancel an in-flight upload.
    private static readonly CloudScanClient Client = new();

    private readonly ConsoleViewModel _vm;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _uiQueue;
    private CloudEngineInfo? _health;
    private CancellationTokenSource? _cts;
    private string _lastThreatPath = "";
    private double? _lastScore;
    private bool _scanning;

    public CloudScanPage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;
        // Cache the UI queue: upload progress arrives on a worker thread and
        // reading a DependencyObject property there is not safe.
        _uiQueue = DispatcherQueue;

        DownloadGuard.Changed += OnGuardChanged;
        // Cached page: switching away must NOT cancel an in-flight upload —
        // only unsubscribe, so the guard callback cannot touch a detached tree.
        Unloaded += (_, _) => DownloadGuard.Changed -= OnGuardChanged;

        Loaded += async (_, _) =>
        {
            UpdateRecords();
            // Health and history are independent: waiting for one cold Render
            // endpoint used to hold the other (and the whole page) hostage.
            try
            {
                await Task.WhenAll(RefreshHealthAsync(), RefreshHistoryAsync());
            }
            catch (Exception ex)
            {
                App.DevLog("cloud page: load — " + ex.Message);
            }
        };
    }

    private void OnGuardChanged() => _uiQueue.TryEnqueue(UpdateRecords);

    // ===================== engine status =====================

    private async void OnRefreshHealth(object sender, RoutedEventArgs e)
    {
        try
        {
            await Task.WhenAll(RefreshHealthAsync(), RefreshHistoryAsync());
        }
        catch (Exception ex)
        {
            App.DevLog("cloud page: refresh — " + ex.Message);
        }
    }

    private async Task RefreshHealthAsync()
    {
        // The region rules sit above the engine switch: a place that loses
        // CloudScan has no cloud to talk to, whatever the switches say.
        if (RegionPolicy.CurrentLacks(Capability.CloudScan))
        {
            _health = null;
            HealthText.Text = Localization.T("Cloud_RegionBlock");
            HealthDot.Fill = Palette.DynamicBrush("Muted");
            EngineDetail.Text = "";
            return;
        }

        if (!AppSettings.CloudEngine)
        {
            _health = null;
            HealthText.Text = Localization.T("Cloud_EngineOff");
            HealthDot.Fill = Palette.DynamicBrush("Muted");
            EngineDetail.Text = "";
            return;
        }

        HealthText.Text = Localization.T("Cloud_Checking");
        HealthDot.Fill = Palette.DynamicBrush("Muted");
        EngineDetail.Text = "";

        // Fail fast to "offline" instead of hanging the page on a cold start.
        _health = await Client.GetHealthAsync(TimeSpan.FromSeconds(8));
        if (_health is null)
        {
            HealthText.Text = Localization.T("Cloud_Offline");
            HealthDot.Fill = Palette.DynamicBrush("Bad");
            EngineDetail.Text = "";
            return;
        }

        HealthText.Text = Localization.T("Cloud_Ready") + " · " + _health.Engine;
        HealthDot.Fill = Palette.DynamicBrush("Ok");
        EngineDetail.Text =
            Localization.T("Cloud_Dims") + ": " + _health.FeatureDim + "   " +
            Localization.T("Cloud_Threshold") + ": " + _health.Threshold + "   " +
            Localization.T("Cloud_Uptime") + ": " + FmtUptime(_health.UptimeSec);
    }

    private static string FmtUptime(long seconds) =>
        seconds < 3600
            ? $"{seconds / 60}m"
            : $"{seconds / 3600}h {(seconds % 3600) / 60}m";

    // ===================== manual scan =====================

    private async void OnPickFile(object sender, RoutedEventArgs e)
    {
        if (_scanning)
        {
            ScanResult.Text = Localization.T("Cloud_Busy");
            return;
        }
        if (RegionPolicy.CurrentLacks(Capability.CloudScan))
        {
            ScanResult.Text = Localization.T("Cloud_RegionBlock");
            return;
        }
        if (!AppSettings.CloudEngine)
        {
            ScanResult.Text = Localization.T("Cloud_EngineOff");
            return;
        }

        var picker = new FileOpenPicker();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.Shell);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeFilter.Add("*");
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        // Pre-checks that used to be missing: a 2 GB file was pushed through
        // the upload pipeline and rejected by the server after a long wait,
        // and non-PE files produced a meaningless "error" verdict.
        try
        {
            var size = new FileInfo(file.Path).Length;
            if (size > CloudScanClient.MaxUploadBytes)
            {
                ScanResult.Text = Localization.T("Cloud_TooBig");
                return;
            }
        }
        catch (Exception ex)
        {
            ScanResult.Text = string.Format(Localization.T("Cloud_ScanFailed"), ex.Message);
            return;
        }

        if (!CloudScanClient.LooksLikeExecutable(file.Path))
        {
            ScanResult.Text = Localization.T("Cloud_NotPe");
            return;
        }

        BeginScan();
        var ct = _cts!.Token;
        try
        {
            await using var fs = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var result = await Client.ScanAsync(fs, file.Name, AppSettings.ScanMode,
                p => SetUploadProgress(p), ct);

            if (result is null)
            {
                ScanResult.Text = Localization.T("Cloud_CloudFail");
                return;
            }

            var verdict = result.Verdict switch
            {
                CloudVerdict.Clean => Localization.T("Cloud_ResultClean"),
                CloudVerdict.Malware => Localization.T("Cloud_ResultMalware"),
                CloudVerdict.Unknown => Localization.T("Cloud_Unknown"),
                _ => Localization.T("Cloud_ResultError"),
            };
            var score = result.Score is null ? "-" : Math.Round(result.Score.Value).ToString("0");
            ScanResult.Text =
                result.Name + " — " + verdict +
                " · " + Localization.T("Cloud_Score") + " " + score +
                " · " + Localization.T("Cloud_Ms") + " " + result.Ms +
                (result.Cached ? " · " + Localization.T("Cloud_Cached") : "") +
                "\nsha256: " + result.Sha256;

            if (result.Verdict == CloudVerdict.Malware)
            {
                _lastThreatPath = file.Path;
                _lastScore = result.Score;
                ThreatActions.Visibility = Visibility.Visible;
                ActionText.Text = "";
            }
        }
        catch (OperationCanceledException)
        {
            ScanResult.Text = Localization.T("Cloud_Canceled");
        }
        catch (Exception ex)
        {
            ScanResult.Text = string.Format(Localization.T("Cloud_ScanFailed"), ex.Message);
            App.DevLog("cloud scan: " + ex.Message);
        }
        finally
        {
            EndScan();
        }
    }

    private void BeginScan()
    {
        _scanning = true;
        CancelScan();
        _cts = new CancellationTokenSource();
        PickButton.IsEnabled = false;
        CancelButton.Visibility = Visibility.Visible;
        UploadBar.Visibility = Visibility.Visible;
        _lastUploadPct = -1;
        UploadBar.IsIndeterminate = false;
        UploadBar.Value = 0;
        UploadText.Visibility = Visibility.Visible;
        UploadText.Text = Localization.T("Cloud_Scanning");
        ThreatActions.Visibility = Visibility.Collapsed;
        _lastThreatPath = "";
        ScanResult.Text = "";
    }

    private void EndScan()
    {
        PickButton.IsEnabled = true;
        CancelButton.Visibility = Visibility.Collapsed;
        UploadBar.Visibility = Visibility.Collapsed;
        UploadText.Visibility = Visibility.Collapsed;
        _cts?.Dispose();
        _cts = null;
        _scanning = false;
    }

    private int _lastUploadPct = -1;

    private void SetUploadProgress(double fraction)
    {
        var pct = (int)Math.Clamp(fraction * 100, 0, 100);
        // A few hundred MB upload emits thousands of 64 KB chunk callbacks.
        // Posting one dispatcher message per chunk floods the UI queue and
        // reads as "not responding". Post only when the visible percent moves.
        if (pct == _lastUploadPct) return;
        _lastUploadPct = pct;
        _uiQueue.TryEnqueue(() =>
        UiSafe.Run("CloudScanPage.xaml.cs:272", () => {
            UploadBar.Value = pct;
            UploadText.Text = string.Format(Localization.T("Cloud_UploadProgress"), pct);
        }));
    }

    private void OnCancelScan(object sender, RoutedEventArgs e)
    {
        CancelScan();
        ScanResult.Text = Localization.T("Cloud_Canceled");
    }

    private void CancelScan()
    {
        try { _cts?.Cancel(); } catch { }
    }

    // ===================== threat decision =====================

    private void OnQuarantine(object sender, RoutedEventArgs e)
    {
        if (_lastThreatPath.Length == 0) return;
        string text;
        try
        {
            text = QuarantineStore.Add(_lastThreatPath, _lastThreatPath, _lastScore) is not null
                ? Localization.T("Cloud_ActionQuarantined")
                : Localization.T("Cloud_ActionFailed");
        }
        catch (Exception ex)
        {
            text = Localization.T("Cloud_ActionFailed");
            App.DevLog("cloud quarantine: " + ex.Message);
        }
        FinishDecision(text);
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_lastThreatPath.Length == 0) return;
        string text;
        try
        {
            text = DownloadGuard.RecycleToBin(_lastThreatPath)
                ? Localization.T("Cloud_ActionDeleted")
                : Localization.T("Cloud_ActionFailed");
        }
        catch (Exception ex)
        {
            text = Localization.T("Cloud_ActionFailed");
            App.DevLog("cloud delete: " + ex.Message);
        }
        FinishDecision(text);
    }

    private void OnKeep(object sender, RoutedEventArgs e) =>
        FinishDecision(Localization.T("Cloud_ActionKept"));

    private void FinishDecision(string text)
    {
        _lastThreatPath = "";
        ThreatActions.Visibility = Visibility.Collapsed;
        ScanResult.Text += "\n" + text;
    }

    // ===================== records & history =====================

    private void UpdateRecords()
    {
        var rows = DownloadGuard.Records.Select(r => new CloudRecordRow(r)).ToList();
        RecordList.ItemsSource = rows;
        RecordEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RefreshHistoryAsync()
    {
        if (RegionPolicy.CurrentLacks(Capability.CloudScan))
        {
            HistoryList.ItemsSource = new List<CloudHistoryRow>();
            HistoryEmpty.Text = Localization.T("Cloud_RegionBlock");
            HistoryEmpty.Visibility = Visibility.Visible;
            return;
        }

        if (!AppSettings.CloudEngine)
        {
            HistoryList.ItemsSource = new List<CloudHistoryRow>();
            HistoryEmpty.Text = Localization.T("Cloud_EngineOff");
            HistoryEmpty.Visibility = Visibility.Visible;
            return;
        }

        // Short timeout: a cold cloud must not stall the page load.
        var items = await Client.GetHistoryAsync(25, TimeSpan.FromSeconds(8));
        var rows = new List<CloudHistoryRow>();
        if (items is not null)
        {
            foreach (var it in items)
            {
                var verdict = it.Status switch
                {
                    "clean" => Localization.T("Cloud_ResultClean"),
                    "malware" => Localization.T("Cloud_ResultMalware"),
                    _ => Localization.T("Cloud_ResultError"),
                };
                var brush = it.Status switch
                {
                    "clean" => Palette.DynamicBrush("Ok"),
                    "malware" => Palette.DynamicBrush("Bad"),
                    _ => Palette.DynamicBrush("Warn"),
                };
                var score = it.Score is null ? "-" : Math.Round(it.Score.Value).ToString("0");
                rows.Add(new CloudHistoryRow(it.Name, score, verdict, brush, it.Time));
            }
        }

        HistoryList.ItemsSource = rows;
        HistoryEmpty.Text = items is null
            ? Localization.T("Cloud_CloudFail")
            : Localization.T("Cloud_HistoryEmpty");
        HistoryEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
