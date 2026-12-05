using System.Net.Http;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using SevenEndpoint.ClassIsland.Models;
using SevenEndpoint.ClassIsland.Services;

namespace SevenEndpoint.ClassIsland.Controls;

/// <summary>
/// Desktop component mirroring the console dashboard's bridge rows: protection
/// status, engine, interceptions, live scan, bridge port and status URL.
/// Follows the stock component look (DateComponent/TextComponent): plain
/// theme-foreground TextBlocks, no custom card background or badge — the
/// component has to sit next to those without standing out.
/// Rows are toggled from the component's settings panel.
/// </summary>
[ComponentInfo(
    "2F1A9C83-5D47-4E2B-A6C8-9B0E1D7F4A62",
    "SevenEndpoint 安全状态",
    "\uE7F4",
    "显示本机 SevenEndpoint 控制台的仪表盘数据：防护状态、引擎、拦截/隔离、实时扫描、Bridge 端口与状态地址。可在组件设置中选择显示哪些数据（需控制台运行并开启 Bridge）。")]
public sealed class SecurityStatusComponent : ComponentBase<SecurityStatusSettings>
{
    private readonly DispatcherTimer _timer;

    private readonly Grid _grid = new();
    private readonly TextBlock _protection = ValueBlock();
    private readonly TextBlock _engine = ValueBlock();
    private readonly TextBlock _stats = ValueBlock();
    private readonly TextBlock _scan = ValueBlock();
    private readonly TextBlock _port = ValueBlock();
    private readonly TextBlock _url = ValueBlock();
    private readonly TextBlock _hint;
    private int _lastRow;

    public SecurityStatusComponent()
    {
        _grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        _grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        _grid.Margin = new Avalonia.Thickness(0);

        _hint = new TextBlock
        {
            Text = "SevenEndpoint Bridge 未连接 · 请在控制台开启联动",
            FontSize = 11, Opacity = 0.6, TextWrapping = TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 4, 0, 0),
        };

        // VerticalAlignment=Center like the stock components; no border, no
        // custom background — theme foreground only.
        var root = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        root.Children.Add(_grid);
        root.Children.Add(_hint);
        Content = root;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        _ = RefreshAsync();
    }

    private static TextBlock ValueBlock() => new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>Rebuilds the row set from the current settings. Called every
    /// refresh tick, so a settings flip applies within one poll without any
    /// collection-change plumbing.</summary>
    private void RebuildRows(BridgeClient.BridgeStatus? status)
    {
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        _lastRow = 0;

        if (Settings.ShowProtection) AddRow("安全状态", _protection);
        if (Settings.ShowEngine) AddRow("引擎状态", _engine);
        if (Settings.ShowInterceptions) AddRow("拦截 / 隔离", _stats);
        if (Settings.ShowScan) AddRow("实时扫描", _scan);
        if (Settings.ShowPort) AddRow("Bridge 端口", _port);
        if (Settings.ShowUrl) AddRow("状态地址", _url);
        _hint.IsVisible = _lastRow == 0 || status is null;
    }

    private void AddRow(string label, Control value)
    {
        _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var lb = new TextBlock { Text = label, FontSize = 12, Opacity = 0.7 };
        Grid.SetRow(lb, _lastRow);
        Grid.SetColumn(lb, 0);
        _grid.Children.Add(lb);
        Grid.SetRow(value, _lastRow);
        Grid.SetColumn(value, 1);
        _grid.Children.Add(value);
        _lastRow++;
    }

    private async Task RefreshAsync()
    {
        if (Settings is null) return;
        var status = await BridgeClient.GetStatusAsync().ConfigureAwait(true);

        RebuildRows(status);

        if (status is null)
        {
            _protection.Text = "未连接";
            _engine.Text = "—";
            _stats.Text = "—";
            _scan.Text = "—";
            _port.Text = "—";
            _url.Text = "—";
            return;
        }

        _protection.Text = string.IsNullOrEmpty(status.ProtectionStatus) ? "—" : status.ProtectionStatus;
        _engine.Text = status.Engine == "on" ? "运行中" : "未连接";
        _stats.Text = $"{status.Interceptions} / {status.Quarantine}";
        _port.Text = status.Port.ToString();
        _url.Text = BridgeClient.StatusUrl(status.Port);

        if (status.Scan is { Active: true })
        {
            _scan.Text = $"{status.Scan.Percent}%（{status.Scan.Checked}/{status.Scan.Total}）";
            _scan.IsVisible = true;
            _scan.Opacity = 1;
        }
        else
        {
            _scan.Text = "空闲";
            _scan.Opacity = 0.5;
        }
    }
}
