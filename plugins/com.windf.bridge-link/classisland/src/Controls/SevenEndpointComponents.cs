using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using SevenEndpoint.ClassIsland.Services;

namespace SevenEndpoint.ClassIsland.Controls;

/// <summary>
/// Shared base for the single-status SevenEndpoint components: each subclass
/// renders exactly ONE dashboard value (protection / engine / interceptions /
/// scan / port / url), polled from the local Bridge every 2s. Visual style
/// mirrors stock ClassIsland components — plain TextBlock, theme foreground,
/// vertically centered.
/// </summary>
public abstract class SevenEndpointStatusComponentBase : ComponentBase
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    private readonly TextBlock _label;
    private readonly TextBlock _value = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        FontSize = 14,
        Text = "…",
    };

    private readonly DispatcherTimer _timer;

    /// <summary>Muted label shown in front of the value, e.g. "防护".</summary>
    protected abstract string Label { get; }

    protected SevenEndpointStatusComponentBase()
    {
        _label = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14,
            Opacity = 0.55,
            Text = Label,
        };
        Content = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _label, _value },
        };
        _timer = new DispatcherTimer { Interval = Interval, IsEnabled = true };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var status = await BridgeClient.GetStatusAsync().ConfigureAwait(true);
        if (status is null)
        {
            SetValue("未连接", muted: true);
            return;
        }
        var (text, muted) = Render(status);
        SetValue(text, muted);
    }

    private void SetValue(string text, bool muted)
    {
        _value.Text = text;
        _value.Opacity = muted ? 0.5 : 1.0;
    }

    /// <summary>Map one Bridge snapshot to the single displayed value.</summary>
    protected abstract (string Text, bool Muted) Render(BridgeClient.BridgeStatus status);

    [ComponentInfo(
        "7A1C2E93-4B05-4D31-9C6A-8E2F51D0B7A4",
        "SevenEndpoint 安全状态",
        "\uEA18",
        "本机控制台的防护状态（需开启 Bridge）")]
    public sealed class Protection : SevenEndpointStatusComponentBase
    {
        protected override string Label => "防护";

        protected override (string, bool) Render(BridgeClient.BridgeStatus s) =>
            (string.IsNullOrWhiteSpace(s.ProtectionStatus) ? "未连接" : s.ProtectionStatus,
             string.Equals(s.ProtectionStatus, "未连接", StringComparison.Ordinal));
    }

    [ComponentInfo(
        "3E58D0F2-9A17-4C68-B5D2-4F0E96C3A5B1",
        "SevenEndpoint 引擎状态",
        "\uE945",
        "本机控制台实时扫描引擎的运行状态（需开启 Bridge）")]
    public sealed class Engine : SevenEndpointStatusComponentBase
    {
        protected override string Label => "引擎";

        protected override (string, bool) Render(BridgeClient.BridgeStatus s)
        {
            var raw = (s.Engine ?? "").Trim().ToLowerInvariant();
            return raw switch
            {
                "" or "off" or "false" => ("已关闭", true),
                "on" or "running" or "true" => ("运行中", false),
                _ => (raw, false),
            };
        }
    }

    [ComponentInfo(
        "C9B4A716-52D3-4E9F-8A70-1D63F0B8C2E5",
        "SevenEndpoint 拦截 / 隔离",
        "\uE733",
        "本机控制台的累计拦截数与隔离数（需开启 Bridge）")]
    public sealed class Interceptions : SevenEndpointStatusComponentBase
    {
        protected override string Label => "拦截";

        protected override (string, bool) Render(BridgeClient.BridgeStatus s) =>
            ($"{s.Interceptions} · 隔离 {s.Quarantine}", false);
    }

    [ComponentInfo(
        "5D82F3C4-1E96-4B7A-A0C3-9B47E2D15F08",
        "SevenEndpoint 实时扫描",
        "\uE721",
        "扫描进行时显示实时百分比与已查/总数，空闲显示「空闲」（需开启 Bridge）")]
    public sealed class LiveScan : SevenEndpointStatusComponentBase
    {
        protected override string Label => "扫描";

        protected override (string, bool) Render(BridgeClient.BridgeStatus s) =>
            s.Scan is { Active: true } scan
                ? ($"{scan.Percent}%（{scan.Checked}/{scan.Total}）", false)
                : ("空闲", true);
    }

    [ComponentInfo(
        "A1F7E6D2-3C48-4D95-9B26-7E50C4A1D3F9",
        "SevenEndpoint Bridge 端口",
        "\uE71B",
        "本机控制台 Bridge 正在使用的端口（需开启 Bridge）")]
    public sealed class Port : SevenEndpointStatusComponentBase
    {
        protected override string Label => "Bridge";

        protected override (string, bool) Render(BridgeClient.BridgeStatus s) =>
            (s.Port.ToString(), false);
    }

    [ComponentInfo(
        "4C26B8F5-7D19-4A3E-B6C1-2E95A0D74F3C",
        "SevenEndpoint 状态地址",
        "\uE774",
        "本机控制台 Bridge 状态接口的完整 URL（需开启 Bridge）")]
    public sealed class StatusUrl : SevenEndpointStatusComponentBase
    {
        protected override string Label => "地址";

        protected override (string, bool) Render(BridgeClient.BridgeStatus s) =>
            (BridgeClient.StatusUrl(s.Port), false);
    }
}
