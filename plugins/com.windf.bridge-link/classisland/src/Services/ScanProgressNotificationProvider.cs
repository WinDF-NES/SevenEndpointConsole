using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services.NotificationProviders;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Models.Notification;
using SevenEndpoint.ClassIsland.Models;

namespace SevenEndpoint.ClassIsland.Services;

/// <summary>
/// Polls the SevenEndpoint localhost Bridge and raises ClassIsland
/// notifications for: live scan progress, final verdict, threats found,
/// console-side test notifications, and (optionally) Bridge offline.
/// Every category is gated by <see cref="ScanNotificationSettings"/> so users
/// choose exactly which reminders they want. Everything is best-effort — a
/// closed console or disabled Bridge simply keeps the provider quiet.
/// </summary>
[NotificationProviderInfo(
    "D7B4C1E2-9A53-4F6B-8C21-7E5D0A9B3F44",
    "SevenEndpoint 防护通知",
    "\uE9D9",
    "本机控制台扫描进度、威胁拦截与测试提醒（需开启 Bridge，可在设置中选择提醒类别）")]
public sealed class ScanProgressNotificationProvider : NotificationProviderBase<ScanNotificationSettings>
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly DispatcherTimer _timer;
    private bool _wasActive;
    private bool _wasOffline;
    private int _lastStep = -1;
    private string _lastPhase = "";
    private string _lastSource = "";
    private long _lastTestId;

    public ScanProgressNotificationProvider()
        : base(autoRegister: true)
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += async (_, _) => await PollAsync();
        // NotificationProviderBase implements IHostedService with non-virtual
        // StartAsync/StopAsync; starting the poll in the constructor keeps the
        // base registration lifecycle intact.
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
            // Console closed / Bridge off / port changed.
            _wasActive = false;
            _lastStep = -1;
            if (Settings?.NotifyBridgeOffline == true && !_wasOffline)
            {
                _wasOffline = true;
                Show("SevenEndpoint 未连接", "本机 Bridge 未响应 · 请确认控制台运行且已开启联动", TimeSpan.FromSeconds(4));
            }
            return;
        }

        if (status is null) return;
        _wasOffline = false;

        // Explicit test notification pushed from the console's plugin page.
        var test = status.TestNotification;
        if (test is not null && test.Id > 0 && test.Id != _lastTestId)
        {
            _lastTestId = test.Id;
            Show($"测试通知 · {test.Title}", string.IsNullOrEmpty(test.Body) ? "来自 SevenEndpoint 插件页的调试消息" : test.Body,
                TimeSpan.FromSeconds(6));
        }

        var scan = status.Scan;
        if (scan is null) return;

        if (scan.Active)
        {
            _wasActive = true;
            _lastSource = string.IsNullOrEmpty(scan.Source) ? _lastSource : scan.Source;

            // Threats found: one immediate alert, not repeated every tick.
            if (Settings?.NotifyThreat == true && scan.Threats > 0 && _lastThreats == 0)
                Show("SevenEndpoint 发现威胁", $"已发现 {scan.Threats} 项威胁 · 来源：{SourceName(_lastSource)}", TimeSpan.FromSeconds(5));
            _lastThreats = scan.Threats;

            if (Settings?.NotifyProgress == true)
            {
                var step = Math.Max(1, Settings.ProgressStepPercent);
                var bucket = scan.Percent / step;
                var phaseChanged = !string.Equals(_lastPhase, scan.Phase ?? "", StringComparison.Ordinal);
                if (bucket != _lastStep || phaseChanged)
                {
                    _lastStep = bucket;
                    _lastPhase = scan.Phase ?? "";
                    var detail = scan.Total > 0
                        ? $"{scan.Percent}% · {scan.Checked}/{scan.Total} 项 · 威胁 {scan.Threats}"
                        : $"{scan.Percent}% · 威胁 {scan.Threats}";
                    Show($"扫描中 · {SourceName(_lastSource)}", detail, TimeSpan.FromSeconds(3));
                }
            }
            return;
        }

        if (!_wasActive) return;
        _wasActive = false;
        _lastStep = -1;
        _lastPhase = "";
        _lastThreats = 0;

        if (Settings?.NotifyResult == true)
        {
            var verdict = string.IsNullOrEmpty(scan.Verdict) ? "完成" : VerdictName(scan.Verdict);
            Show($"扫描{verdict}", $"来源：{SourceName(_lastSource)} · 威胁 {scan.Threats}", TimeSpan.FromSeconds(5));
        }
    }

    private int _lastThreats;

    private void Show(string title, string body, TimeSpan duration)
    {
        try
        {
            ShowNotification(new NotificationRequest
            {
                MaskContent = NotificationContent.CreateSimpleTextContent(title, c => c.Duration = duration),
                OverlayContent = NotificationContent.CreateSimpleTextContent(body, c => c.Duration = duration),
            });
        }
        catch
        {
            // A malformed notification must never take down the polling loop.
        }
    }

    private static int BridgePort
    {
        get
        {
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

    private sealed class BridgeStatus
    {
        [JsonPropertyName("scan")] public ScanStatus? Scan { get; set; }
        [JsonPropertyName("testNotification")] public TestNotification? TestNotification { get; set; }
    }

    private sealed class TestNotification
    {
        [JsonPropertyName("id")] public long Id { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("body")] public string Body { get; set; } = "";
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
