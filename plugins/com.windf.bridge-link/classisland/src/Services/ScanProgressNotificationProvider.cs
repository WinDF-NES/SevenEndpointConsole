using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services.NotificationProviders;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Models.Notification;
using Microsoft.Extensions.Hosting;

namespace SevenEndpoint.ClassIsland.Services;

/// <summary>
/// Polls the SevenEndpoint localhost Bridge and raises a live notification
/// whenever a scan is running: the notification text carries the percentage,
/// checked/total counts and threat count, and a completion note lands when the
/// scan ends. Everything is best-effort — if the console is closed or the
/// Bridge is off, the provider simply stays quiet.
/// </summary>
[NotificationProviderInfo(
    "D7B4C1E2-9A53-4F6B-8C21-7E5D0A9B3F44",
    "SevenEndpoint 扫描进度",
    "本机 SevenEndpoint 控制台扫描时显示实时进度（需开启 Bridge）")]
public sealed class ScanProgressNotificationProvider : NotificationProviderBase
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    private readonly DispatcherTimer _timer;
    private bool _wasActive;
    private int _lastPercent = -1;
    private string _lastSource = "";
    public ScanProgressNotificationProvider()
        : base(autoRegister: true)
    {
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1500),
        };
        _timer.Tick += async (_, _) => await PollAsync();
        // NotificationProviderBase already implements IHostedService with
        // sealed StartAsync/StopAsync; starting the poll here avoids hiding
        // those and keeps the base registration lifecycle intact.
        _timer.Start();
    }

    private async Task PollAsync()
    {
        BridgeStatus? status;
        try
        {
            var json = await Http.GetStringAsync($"http://127.0.0.1:{BridgePort}/api/status").ConfigureAwait(true);
            status = JsonSerializer.Deserialize<BridgeStatus>(json, JsonOpts);
        }
        catch
        {
            // Console closed / Bridge off / port changed: go quiet.
            _wasActive = false;
            _lastPercent = -1;
            return;
        }

        var scan = status?.Scan;
        if (scan is null) return;

        if (scan.Active)
        {
            _wasActive = true;
            _lastSource = string.IsNullOrEmpty(scan.Source) ? _lastSource : scan.Source;
            // Throttle: only re-announce every 5% or on a source/phase change,
            // otherwise the 1.5s poll would flood the notification queue.
            var bucket = scan.Percent / 5;
            if (bucket == _lastPercent && string.IsNullOrEmpty(scan.Phase) is false && _lastPhase == scan.Phase)
                return;
            _lastPercent = bucket;
            _lastPhase = scan.Phase;

            var detail = scan.Total > 0
                ? $"{scan.Percent}%  ·  {scan.Checked}/{scan.Total} 项  ·  威胁 {scan.Threats}"
                : $"{scan.Percent}%  ·  威胁 {scan.Threats}";
            var title = $"SevenEndpoint 扫描中 · {SourceName(_lastSource)} · {detail}";
            ShowText(title, TimeSpan.FromSeconds(3));
            return;
        }

        if (_wasActive)
        {
            _wasActive = false;
            _lastPercent = -1;
            _lastPhase = "";
            var verdict = string.IsNullOrEmpty(scan.Verdict) ? "完成" : VerdictName(scan.Verdict);
            ShowText($"SevenEndpoint 扫描{verdict} · 威胁 {scan.Threats}", TimeSpan.FromSeconds(5));
        }
    }

    private string _lastPhase = "";

    private void ShowText(string text, TimeSpan duration)
    {
        try
        {
            ShowNotification(new NotificationRequest
            {
                MaskContent = NotificationContent.CreateSimpleTextContent(text, c => c.Duration = duration),
                OverlayContent = NotificationContent.CreateSimpleTextContent(text, c => c.Duration = duration),
            });
        }
        catch
        {
            // A bad notification must never take down the polling loop.
        }
    }

    private static int BridgePort
    {
        get
        {
            // Matches the console default (29527). Users who changed the port
            // can set SEVENENDPOINT_BRIDGE_PORT in the ClassIsland process.
            var raw = Environment.GetEnvironmentVariable("SEVENENDPOINT_BRIDGE_PORT");
            return int.TryParse(raw, out var p) && p is >= 1024 and <= 65535 ? p : 29527;
        }
    }

    private static string SourceName(string source) => source switch
    {
        "engine" => "本地引擎",
        "guard" => "下载防护",
        "usb" => "U 盘扫描",
        _ => "扫描",
    };

    private static string VerdictName(string v) => v switch
    {
        "clean" => "完成（安全）",
        "threats" => "完成（发现威胁）",
        "canceled" => "已取消",
        "error" => "出错",
        "blocked" => "已拦截",
        _ => "完成",
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed class BridgeStatus
    {
        [JsonPropertyName("scan")] public ScanStatus? Scan { get; set; }
    }

    private sealed class ScanStatus
    {
        [JsonPropertyName("active")] public bool Active { get; set; }
        [JsonPropertyName("source")] public string Source { get; set; } = "";
        [JsonPropertyName("percent")] public int Percent { get; set; }
        [JsonPropertyName("checked")] public int Checked { get; set; }
        [JsonPropertyName("total")] public int Total { get; set; }
        [JsonPropertyName("threats")] public int Threats { get; set; }
        [JsonPropertyName("phase")] public string Phase { get; set; } = "";
        [JsonPropertyName("verdict")] public string Verdict { get; set; } = "";
    }
}
