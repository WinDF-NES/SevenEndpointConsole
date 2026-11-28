using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    /// <summary>View-model row for the cloud's /api/history table.</summary>
    public sealed record CloudHistoryRow(string Name, string ScoreText, string Verdict, Brush VerdictBrush, string Time);

    private readonly ConsoleViewModel _vm;
    private readonly CloudScanClient _client = new();
    private CloudEngineInfo? _health;

    public CloudScanPage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;

        DownloadGuard.Changed += OnGuardChanged;
        Unloaded += (_, _) => DownloadGuard.Changed -= OnGuardChanged;

        Loaded += async (_, _) =>
        {
            UpdateRecords();
            await RefreshHealthAsync();
            await RefreshHistoryAsync();
        };
    }

    private void OnGuardChanged()
    {
        DispatcherQueue?.TryEnqueue(UpdateRecords);
    }

    // ===================== engine status =====================

    private async void OnRefreshHealth(object sender, RoutedEventArgs e)
    {
        await RefreshHealthAsync();
        await RefreshHistoryAsync();
    }

    private async Task RefreshHealthAsync()
    {
        // The region rules sit above the engine switch: a place that loses
        // CloudScan has no cloud to talk to, whatever the switches say.
        if (RegionPolicy.CurrentLacks(Capability.CloudScan))
        {
            _health = null;
            HealthText.Text = Localization.T("Cloud_RegionBlock");
            HealthDot.Fill = Palette.Brush("Muted");
            EngineDetail.Text = "";
            return;
        }

        // The engine switch in Settings is the authority: with it off there is
        // no state to report and no point holding a socket open.
        if (!AppSettings.CloudEngine)
        {
            _health = null;
            HealthText.Text = Localization.T("Cloud_EngineOff");
            HealthDot.Fill = Palette.Brush("Muted");
            EngineDetail.Text = "";
            return;
        }

        HealthText.Text = Localization.T("Cloud_Checking");
        HealthDot.Fill = Palette.Brush("Muted");
        EngineDetail.Text = "";

        // Short timeout on purpose: the banner should fail fast to "offline"
        // instead of hanging the page while a cold start grinds.
        _health = await _client.GetHealthAsync(TimeSpan.FromSeconds(8));
        if (_health is null)
        {
            HealthText.Text = Localization.T("Cloud_Offline");
            HealthDot.Fill = Palette.Brush("Bad");
            return;
        }

        HealthText.Text = Localization.T("Cloud_Ready") + " · " + _health.Engine;
        HealthDot.Fill = Palette.Brush("Ok");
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
        // WinUI 3 desktop pickers need an owner window handle.
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.Shell);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        picker.FileTypeFilter.Add("*");
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        ScanResult.Text = Localization.T("Cloud_Scanning");
        CloudScanResult? result;
        try
        {
            await using var fs = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            result = await _client.ScanAsync(fs, file.Name, AppSettings.ScanMode);
        }
        catch
        {
            result = null;
        }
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
    }

    // ===================== download guard =====================
    //
    // The switch moved to Settings; DownloadGuard.Start() is idempotent, so
    // the page has nothing left to do here.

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

        var items = await _client.GetHistoryAsync(25);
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
                    "clean" => Palette.Brush("Ok"),
                    "malware" => Palette.Brush("Bad"),
                    _ => Palette.Brush("Warn"),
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
