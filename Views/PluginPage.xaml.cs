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
            stack.Children.Add(new TextBlock
            {
                Text = section.Title,
                Style = (Style)Application.Current.Resources["CardHeaderText"],
                Margin = new Thickness(0),
            });

            foreach (var row in section.Rows)
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });

                var label = new TextBlock
                {
                    Text = row.Label, FontSize = 13, Foreground = MutedBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var value = new TextBlock
                {
                    Text = row.Value, FontSize = 17,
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
                Grid.SetColumn(value, 1);
                Grid.SetColumn(hint, 2);
                grid.Children.Add(label);
                grid.Children.Add(value);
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

    private async System.Threading.Tasks.Task RunAction(
        PluginPageAction action, PluginPageModel model, PluginManifest? manifest, TextBlock status)
    {
        switch (action.Kind)
        {
            case "homepage":
                if (manifest is not null && Uri.TryCreate(manifest.Homepage, UriKind.Absolute, out var uri))
                {
                    try { await Windows.System.Launcher.LaunchUriAsync(uri); }
                    catch (Exception) { }
                }
                break;

            case "export-csv":
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("section,label,value,hint");
                    foreach (var section in model.Sections)
                        foreach (var row in section.Rows)
                            sb.AppendLine(string.Join(",",
                                Csv(section.Title), Csv(row.Label), Csv(row.Value), Csv(row.Hint)));
                    var dir = Path.GetDirectoryName(PluginStore.RootDir) ?? PluginStore.RootDir;
                    var file = Path.Combine(dir, "plugin-report-" + _id + ".csv");
                    File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
                    status.Text = T("Plug_Exported") + ": " + file;
                }
                catch (Exception) { status.Text = T("Plug_InstallFail"); }
                break;
        }
    }

    private static string Csv(string value)
        => "\"" + value.Replace("\"", "\"\"") + "\"";
}
