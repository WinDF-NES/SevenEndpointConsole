using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using ClassIsland.Core.Abstractions.Controls;
using SevenEndpoint.ClassIsland.Models;

namespace SevenEndpoint.ClassIsland.Controls;

/// <summary>
/// Settings panel shown under the SevenEndpoint notification provider in
/// ClassIsland's "提醒" page. Built entirely in code — a plain Avalonia
/// UserControl would need the XAML compiler at plugin build time.
/// DataContext is the control itself so {Binding Settings.X} two-way binds to
/// the POCO ClassIsland injects into SettingsInternal.
/// </summary>
public sealed class ScanNotificationSettingsControl : NotificationProviderControlBase<ScanNotificationSettings>
{
    public ScanNotificationSettingsControl()
    {
        var root = new StackPanel { Spacing = 10, Margin = new Thickness(2, 4) };

        const string settings = "Settings.";
        root.Children.Add(Header("提醒类别"));
        root.Children.Add(Toggle("扫描进度", "在扫描进行中按间隔弹出实时进度", settings + nameof(ScanNotificationSettings.NotifyProgress)));
        root.Children.Add(Toggle("扫描结果", "扫描结束时提示结果（安全 / 发现威胁 / 取消）", settings + nameof(ScanNotificationSettings.NotifyResult)));
        root.Children.Add(Toggle("发现威胁", "扫描发现威胁时立即提醒", settings + nameof(ScanNotificationSettings.NotifyThreat)));
        root.Children.Add(Toggle("Bridge 离线", "本机控制台关闭或未开启联动时提醒（默认关闭）", settings + nameof(ScanNotificationSettings.NotifyBridgeOffline)));

        root.Children.Add(Header("进度提醒间隔"));
        var step = new ComboBox { Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        step.ItemsSource = new[] { 5, 10, 25, 50 };
        step.Bind(ComboBox.SelectedItemProperty,
            new Binding(settings + nameof(ScanNotificationSettings.ProgressStepPercent)) { Mode = BindingMode.TwoWay });
        var stepRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        stepRow.Children.Add(step);
        stepRow.Children.Add(new TextBlock { Text = "%（越小越频繁）", VerticalAlignment = VerticalAlignment.Center });
        root.Children.Add(stepRow);

        root.Children.Add(new TextBlock
        {
            Text = "提示：提醒仅在 SevenEndpoint 控制台开启本机 Bridge 后生效。",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Opacity = 0.65,
        });

        DataContext = this;
        Content = root;
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        FontSize = 13,
        Margin = new Thickness(0, 2, 0, 0),
    };

    private static Control Toggle(string title, string hint, string property)
    {
        var cb = new CheckBox { Content = title, VerticalAlignment = VerticalAlignment.Center };
        cb.Bind(ToggleButton.IsCheckedProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(cb);
        panel.Children.Add(new TextBlock { Text = hint, FontSize = 11, Opacity = 0.6, Margin = new Thickness(30, 0, 0, 0) });
        return panel;
    }
}
