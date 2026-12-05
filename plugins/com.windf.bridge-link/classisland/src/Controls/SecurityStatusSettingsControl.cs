using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using ClassIsland.Core.Abstractions.Controls;
using SevenEndpoint.ClassIsland.Models;

namespace SevenEndpoint.ClassIsland.Controls;

/// <summary>
/// Settings panel for the security component: a checkbox list of which
/// dashboard rows to display. Code-built (no .axaml) — same approach as the
/// notification settings control. Bindings go through "Settings.X" with
/// DataContext=this; ClassIsland assigns SettingsInternal after construction.
/// </summary>
public sealed class SecurityStatusSettingsControl : ComponentBase<SecurityStatusSettings>
{
    public SecurityStatusSettingsControl()
    {
        var root = new StackPanel { Spacing = 6 };

        root.Children.Add(new TextBlock
        {
            Text = "显示的数据行（与控制台仪表盘一致）",
            FontSize = 12, FontWeight = FontWeight.SemiBold, Margin = new Avalonia.Thickness(0, 0, 0, 2),
        });

        root.Children.Add(Toggle("安全状态", nameof(SecurityStatusSettings.ShowProtection)));
        root.Children.Add(Toggle("引擎状态", nameof(SecurityStatusSettings.ShowEngine)));
        root.Children.Add(Toggle("拦截 / 隔离", nameof(SecurityStatusSettings.ShowInterceptions)));
        root.Children.Add(Toggle("实时扫描", nameof(SecurityStatusSettings.ShowScan)));
        root.Children.Add(Toggle("Bridge 端口", nameof(SecurityStatusSettings.ShowPort)));
        root.Children.Add(Toggle("状态地址", nameof(SecurityStatusSettings.ShowUrl)));

        root.Children.Add(new TextBlock
        {
            Text = "数据来自本机 SevenEndpoint 控制台的 Bridge 接口，每 2 秒刷新。",
            FontSize = 11, Opacity = 0.6, TextWrapping = TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 4, 0, 0),
        });

        Content = root;
    }

    private CheckBox Toggle(string label, string property)
    {
        var box = new CheckBox
        {
            Content = label,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        box.Bind(CheckBox.IsCheckedProperty, new Binding("Settings." + property)
        {
            Mode = BindingMode.TwoWay,
            Source = this,
        });
        return box;
    }
}
