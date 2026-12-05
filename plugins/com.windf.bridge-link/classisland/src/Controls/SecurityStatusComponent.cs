using Avalonia;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;

namespace SevenEndpoint.ClassIsland.Controls;

/// <summary>
/// Desktop component showing the live protection state read from the local
/// SevenEndpoint Bridge. Built entirely in code (no .axaml) so it needs no
/// Avalonia markup compiler at plugin build time. Polls every 2 seconds.
/// </summary>
[ComponentInfo(
    "2F1A9C83-5D47-4E2B-A6C8-9B0E1D7F4A62",
    "SevenEndpoint 安全状态",
    "\uE7F4",
    "显示本机 SevenEndpoint 控制台的防护状态、引擎与拦截统计（需控制台运行并开启 Bridge）")]
public sealed class SecurityStatusComponent : ComponentBase
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly TextBlock _protection;
    private readonly TextBlock _engine;
    private readonly TextBlock _stats;
    private readonly TextBlock _hint;
    private readonly DispatcherTimer _timer;

    public SecurityStatusComponent()
    {
        var brush = new SolidColorBrush(Color.FromArgb(0xFF, 0x1D, 0x8A, 0x4E));
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Avalonia.Thickness(0, 0, 0, 8),
        };
        header.Children.Add(new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(6),
            Background = brush, Margin = new Avalonia.Thickness(0, 0, 8, 0),
            Child = new TextBlock
            {
                Text = "✓", Foreground = Brushes.White, FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        });
        header.Children.Add(new TextBlock
        {
            Text = "SevenEndpoint 安全状态", FontSize = 14, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });

        _protection = ValueBlock();
        _engine = ValueBlock();
        _stats = ValueBlock();
        var grid = new Grid { Margin = new Avalonia.Thickness(0, 0, 0, 0) };
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        AddRow(grid, 0, "防护", _protection);
        AddRow(grid, 1, "引擎", _engine);
        AddRow(grid, 2, "拦截 / 威胁", _stats);

        _hint = new TextBlock
        {
            Text = "本机 Bridge 关闭 · 请在控制台开启联动",
            FontSize = 10, Opacity = 0.6, TextWrapping = TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 8, 0, 0),
        };

        var root = new StackPanel { Margin = new Avalonia.Thickness(14, 12, 14, 12) };
        root.Children.Add(header);
        root.Children.Add(grid);
        root.Children.Add(_hint);
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(8),
            Child = root,
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        _ = RefreshAsync();
    }

    private static TextBlock ValueBlock() => new()
    {
        FontSize = 12, FontWeight = FontWeight.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Right,
    };

    private static void AddRow(Grid grid, int row, string label, TextBlock value)
    {
        var lb = new TextBlock { Text = label, FontSize = 12, Opacity = 0.7 };
        Grid.SetRow(lb, row); Grid.SetColumn(lb, 0);
        grid.Children.Add(lb);
        Grid.SetRow(value, row); Grid.SetColumn(value, 1);
        grid.Children.Add(value);
    }

    private async Task RefreshAsync()
    {
        BridgeStatus? status;
        try
        {
            var port = Environment.GetEnvironmentVariable("SEVENENDPOINT_BRIDGE_PORT");
            var p = int.TryParse(port, out var v) && v is >= 1024 and <= 65535 ? v : 29527;
            var json = await Http.GetStringAsync($"http://127.0.0.1:{p}/api/status").ConfigureAwait(true);
            status = JsonSerializer.Deserialize<BridgeStatus>(json, JsonOpts);
        }
        catch
        {
            _protection.Text = "未连接";
            _engine.Text = "—";
            _stats.Text = "—";
            _hint.IsVisible = true;
            return;
        }

        if (status is null) return;
        _hint.IsVisible = false;
        _protection.Text = string.IsNullOrEmpty(status.ProtectionStatus) ? "—" : status.ProtectionStatus;
        _engine.Text = status.Engine == "on" ? "运行中" : "未连接";
        _stats.Text = $"{status.Interceptions} / {status.Quarantine}";
        if (status.Scan is { Active: true })
            _stats.Text = $"扫描 {status.Scan.Percent}%  ·  威胁 {status.Scan.Threats}";
    }

    private sealed class BridgeStatus
    {
        [JsonPropertyName("protectionStatus")] public string ProtectionStatus { get; set; } = "";
        [JsonPropertyName("engine")] public string Engine { get; set; } = "";
        [JsonPropertyName("interceptions")] public int Interceptions { get; set; }
        [JsonPropertyName("quarantine")] public int Quarantine { get; set; }
        [JsonPropertyName("scan")] public ScanStatus? Scan { get; set; }
    }

    private sealed class ScanStatus
    {
        [JsonPropertyName("active")] public bool Active { get; set; }
        [JsonPropertyName("percent")] public int Percent { get; set; }
        [JsonPropertyName("threats")] public int Threats { get; set; }
    }
}
