using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

/// <summary>Renders a feature plugin's body/page.json into the shell. No plugin
/// code is loaded into the process — only a declarative data file — so a broken
/// plugin can never take the console down with it.</summary>
public sealed partial class PluginPage : Page
{
    private readonly ConsoleViewModel _vm;
    private string _id = "";

    public PluginPage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var tag = e.Parameter as string ?? "";
        _id = tag.StartsWith("plugin:", StringComparison.Ordinal) ? tag["plugin:".Length..] : "";
        Build();
    }

    private static string T(string key) => Localization.T(key);

    private static Brush TextBrush() => ShellTheme.IsDark()
        ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF2))
        : new SolidColorBrush(Windows.UI.Color.FromArgb(0xE4, 0x00, 0x00, 0x00));

    private static Brush MutedBrush() => ShellTheme.IsDark()
        ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF))
        : new SolidColorBrush(Windows.UI.Color.FromArgb(0x9E, 0x00, 0x00, 0x00));

    private void Build()
    {
        Body.Children.Clear();
        var manifest = PluginRuntime.Find(_id);
        var model = PluginRuntime.PageModel(_id);
        EmptyText.Visibility = Visibility.Collapsed;

        if (model is null)
        {
            PageHeading.Text = manifest?.Name ?? T("Nav_PluginStore");
            PageSubtitle.Text = "";
            EmptyText.Visibility = Visibility.Visible;
            return;
        }

        PageHeading.Text = model.Title;
        PageSubtitle.Text = model.Subtitle;

        foreach (var section in model.Sections)
        {
            var card = new Border
            {
                Style = (Style)Application.Current.Resources["CardBorderStyle"],
                Padding = new Thickness(18, 14, 18, 14),
                Margin = new Thickness(0, 0, 0, 14),
            };
            var stack = new StackPanel { Spacing = 10 };

            // Section title, with the optional plugin-chosen glyph. An unknown
            // glyph string simply renders as tofu inside the plugin's own page —
            // never a shell problem.
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (!string.IsNullOrWhiteSpace(section.Icon))
            {
                head.Children.Add(new FontIcon
                {
                    Glyph = section.Icon,
                    FontSize = 16,
                    Foreground = MutedBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            head.Children.Add(new TextBlock
            {
                Text = section.Title,
                Style = (Style)Application.Current.Resources["CardHeaderText"],
                Margin = new Thickness(0),
            });
            stack.Children.Add(head);

            foreach (var row in section.Rows)
            {
                // "test-notify" widget: two free-text boxes + a send button that
                // queues a test notification on the Bridge snapshot. Used by the
                // ClassIsland bridge plugin's feature page to verify the whole
                // "Bridge → client poll → reminder" link end to end.
                if (string.Equals(row.Type, "test-notify", StringComparison.OrdinalIgnoreCase))
                {
                    stack.Children.Add(BuildTestNotifyWidget(row.Hint));
                    continue;
                }

                if (string.Equals(row.Type, "link", StringComparison.OrdinalIgnoreCase))
                {
                    // Link rows come in two flavours: an absolute http(s) URL
                    // becomes a real hyperlink; an "action" kind ("open:scan",
                    // "open-plugin:<id>", "refresh"…) becomes a button that
                    // runs the same action pipeline as the bottom bar. Plain
                    // link rows without either degrade to an inert caption.
                    if (!string.IsNullOrWhiteSpace(row.Action))
                    {
                        var captured = row;
                        var act = new Button
                        {
                            Content = row.Label,
                            VerticalAlignment = VerticalAlignment.Center,
                            HorizontalAlignment = HorizontalAlignment.Left,
                            Padding = new Thickness(14, 4, 14, 6),
                        };
                        act.Click += async (_, _) => await RunAction(
                            new PluginPageAction { Label = captured.Label, Kind = captured.Action },
                            model, manifest, new TextBlock());
                        stack.Children.Add(act);
                        continue;
                    }
                    if (Uri.TryCreate(Resolve(row.Url), UriKind.Absolute, out var rowUri))
                    {
                        var link = new HyperlinkButton
                        {
                            Content = row.Label,
                            NavigateUri = rowUri,
                            FontSize = 13,
                        };
                        stack.Children.Add(link);
                        continue;
                    }
                }

                var value = Resolve(row.Bind.Length > 0 ? row.Bind : row.Value, row.Value);
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });

                var label = new TextBlock
                {
                    Text = row.Label, FontSize = 13, Foreground = MutedBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var valueText = new TextBlock
                {
                    Text = value, FontSize = 17,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = TextBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var hint = new TextBlock
                {
                    Text = row.Hint, FontSize = 12, Foreground = MutedBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(label, 0);
                Grid.SetColumn(valueText, 1);
                Grid.SetColumn(hint, 2);
                grid.Children.Add(label);
                grid.Children.Add(valueText);
                grid.Children.Add(hint);
                stack.Children.Add(grid);
            }
            card.Child = stack;
            Body.Children.Add(card);
        }

        if (model.Actions.Count > 0)
        {
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 2, 0, 0) };
            var status = new TextBlock
            {
                FontSize = 12, Foreground = MutedBrush(), VerticalAlignment = VerticalAlignment.Center,
            };
            foreach (var action in model.Actions)
            {
                var button = new Button { Content = action.Label, VerticalAlignment = VerticalAlignment.Center };
                button.Click += async (_, _) => await RunAction(action, model, manifest, status);
                bar.Children.Add(button);
            }
            bar.Children.Add(status);
            Body.Children.Add(bar);
        }
    }

    // ============ data surface (bind keys) ============

    /// <summary>Builds the bridge "test notification" widget: title / body
    /// inputs plus a send button that pushes onto the Bridge snapshot. The
    /// ClassIsland client plugin polls /api/status and pops it within 1–2s.
    /// Declarative pages never execute plugin code — this widget is part of
    /// the shell, gated behind an explicit row type the plugin opts into.</summary>
    private UIElement BuildTestNotifyWidget(string hint)
    {
        var root = new StackPanel { Spacing = 10 };

        var fields = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var title = new TextBox { Width = 180, PlaceholderText = "标题（默认 SevenEndpoint 测试通知）" };
        var body = new TextBox { Width = 260, PlaceholderText = "正文（可选）" };
        // Level matters: Class Widgets 2 paints INFO and WARNING differently, so
        // a debug run has to be able to ask for both. The old widget always sent
        // INFO, which is why a broken warning style could not be reproduced here.
        var level = new ComboBox
        {
            Width = 110,
            ItemsSource = new[] { "信息级", "警告级" },
            SelectedIndex = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var send = new Button
        {
            Content = "发送测试通知",
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        var status = new TextBlock
        {
            FontSize = 12, Foreground = MutedBrush(), TextWrapping = TextWrapping.Wrap,
        };
        fields.Children.Add(title);
        fields.Children.Add(body);
        fields.Children.Add(level);
        fields.Children.Add(send);
        root.Children.Add(fields);
        root.Children.Add(status);

        send.Click += (_, _) =>
        {
            if (!Services.PluginBridge.Enabled)
            {
                status.Text = "Bridge 未开启：先在上方「Bridge 状态」里打开开关。";
                return;
            }
            var t = string.IsNullOrWhiteSpace(title.Text) ? "SevenEndpoint 测试通知" : title.Text.Trim();
            var b = (body.Text ?? "").Trim();
            var lv = level.SelectedIndex == 1 ? 2 : 0;
            var pushed = Services.PluginBridge.PushTestNotification(t, b, "test", lv);
            var tag = lv == 2 ? "警告级" : "信息级";
            status.Text = $"已推送 #{pushed.Id} · {tag}（端口 {Services.PluginBridge.Port}）"
                        + "· Class Widgets 2 / ClassIsland 端插件会在 1–2 秒内弹提醒；"
                        + "若没弹，去端插件设置页的「通知调试」看通道诊断。";
        };
        if (!string.IsNullOrWhiteSpace(hint))
        {
            root.Children.Add(new TextBlock
            {
                Text = hint, FontSize = 12, Foreground = MutedBrush(),
                TextWrapping = TextWrapping.Wrap,
            });
        }
        return root;
    }


    /// <summary>Resolves a plugin page value. Bind keys pull live console data;
    /// any other string passes through untouched. Unknown bind keys degrade to
    /// the row's own value instead of showing "unknown key" noise. The actual
    /// key table lives in <see cref="Services.PluginBindings"/> so widgets and
    /// the Bridge resolve the identical surface.</summary>
    private string Resolve(string key, string? fallback = null)
    {
        var value = PluginBindings.Raw(key, ActualTheme == ElementTheme.Dark)
                    ?? PluginBindings.Raw(key);
        return value ?? fallback ?? key;
    }

    private string? BindValue(string? key) => PluginBindings.Raw(key, ActualTheme == ElementTheme.Dark);

    private async System.Threading.Tasks.Task RunAction(
        PluginPageAction action, PluginPageModel model, PluginManifest? manifest, TextBlock status)
    {
        // "refresh" is page-local: rebuild the declarative body so bind keys
        // re-resolve. Every other action goes through the shared engine.
        if (string.Equals(action.Kind, "refresh", StringComparison.OrdinalIgnoreCase))
        {
            Build();
            return;
        }
        await PluginActions.RunAsync(action.Kind, manifest?.Id, status);
    }
}
