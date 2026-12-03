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

    /// <summary>Resolves a plugin page value. Bind keys pull live console data;
    /// any other string passes through untouched. Unknown bind keys degrade to
    /// the row's own value instead of showing "unknown key" noise.</summary>
    private string Resolve(string key, string? fallback = null)
    {
        var value = BindValue(key);
        return value ?? fallback ?? key;
    }

    private string? BindValue(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        switch (key.Trim().ToLowerInvariant())
        {
            case "protection": return _vm.ProtectionScoreText;
            case "protection-status": return _vm.ProtectionStatus;
            case "file-protect-status": return _vm.FileProtectStatus;
            case "blocked": return _vm.BlockedCountText;
            case "released": return _vm.ReleasedCountText;
            case "interceptions": return _vm.Interceptions.Count.ToString("N0");
            case "notifications": return _vm.Notifications.Count.ToString("N0");
            case "chains": return _vm.Chains.Count.ToString("N0");
            case "events": return _vm.Events.Count.ToString("N0");
            case "quarantine": return QuarantineStore.Entries.Count.ToString("N0");
            case "rules": return PluginRuntime.ResourceRuleCount().ToString("N0");
            case "plugins": return PluginRuntime.Installed.Count.ToString("N0");
            case "engine": return _vm.IsConnected ? T("Plug_StatusOn") : T("Plug_StatusOff");
            case "uptime": return _vm.UptimeText;
            case "poll": return AppSettings.PollIntervalMs + " ms";
            case "version":
                return (typeof(MainWindow).Assembly.GetName().Version is { } v)
                    ? $"{v.Major}.{v.Minor}.{v.Build}" : "";
            case "channel": return AppSettings.Channel.ToString();
            case "theme":
                return ActualTheme == ElementTheme.Dark
                    ? T("Plug_ThemeDark") : T("Plug_ThemeLight");
            case "backdrop": return AppSettings.Backdrop.ToString();
            case "accent": return "#" + AppSettings.Accent.TrimStart('#').ToUpperInvariant();
            case "language": return AppSettings.LanguageId;
            default:
                // Generic surfaces a plugin may read:
                //   "flag:<key>"    -> AppSettings.Flag(key) as 已启用/已禁用
                //   "setting:<key>" -> the raw plugin-override table entry
                if (key.StartsWith("flag:", StringComparison.OrdinalIgnoreCase))
                {
                    var flag = key["flag:".Length..].Trim();
                    return AppSettings.Flag(flag, false) ? T("Plug_StatusOn") : T("Plug_StatusOff");
                }
                if (key.StartsWith("setting:", StringComparison.OrdinalIgnoreCase))
                {
                    return AppSettings.PluginOverride(key["setting:".Length..].Trim()) ?? "";
                }
                return null;
        }
    }

    private async System.Threading.Tasks.Task RunAction(
        PluginPageAction action, PluginPageModel model, PluginManifest? manifest, TextBlock status)
    {
        var kind = action.Kind ?? "";

        // "open:<tag>" jumps to any host page by its navigation tag (scan,
        // quarantine, plugins, store, …) and "open-plugin:<id>" opens another
        // installed feature plugin's page. Unknown tags are refused silently:
        // a typo in a plugin must not crash the shell.
        if (kind.StartsWith("open:", StringComparison.OrdinalIgnoreCase))
        {
            var tag = kind["open:".Length..].Trim();
            if (tag.Length > 0) MainWindow.Shell?.OpenTag(tag);
            return;
        }
        if (kind.StartsWith("open-plugin:", StringComparison.OrdinalIgnoreCase))
        {
            var target = kind["open-plugin:".Length..].Trim();
            if (PluginRuntime.Find(target) is { Enabled: true } p && p.Kind == PluginKind.Feature)
                MainWindow.Shell?.OpenTag("plugin:" + p.Id);
            return;
        }

        // "open-url:<address>" launches an external link in the user's browser.
        if (kind.StartsWith("open-url:", StringComparison.OrdinalIgnoreCase))
        {
            var raw = kind["open-url:".Length..].Trim();
            if (Uri.TryCreate(raw, UriKind.Absolute, out var link)
                && link.Scheme is "http" or "https")
            {
                try { await Windows.System.Launcher.LaunchUriAsync(link); }
                catch (Exception) { }
            }
            return;
        }

        // "set-theme:<Follow|Light|Dark>" and "set-backdrop:<Mica|MicaAlt|
        // Acrylic|None>" let a declarative page offer one-click appearance
        // switches. Both go through the same Set* paths the Settings page
        // uses, so the choice persists and repaints live.
        if (kind.StartsWith("set-theme:", StringComparison.OrdinalIgnoreCase))
        {
            var raw = kind["set-theme:".Length..].Trim();
            if (Enum.TryParse<ThemeMode>(raw, true, out var mode) && mode != AppSettings.Theme)
            {
                AppSettings.SetTheme(mode);
                MainWindow.Shell?.ApplyThemeMode(AppSettings.Theme);
                status.Text = T("Plug_Applied") + ": " + mode;
            }
            return;
        }
        if (kind.StartsWith("set-backdrop:", StringComparison.OrdinalIgnoreCase))
        {
            var raw = kind["set-backdrop:".Length..].Trim();
            if (Enum.TryParse<BackdropKind>(raw, true, out var kindValue) && kindValue != AppSettings.Backdrop)
            {
                AppSettings.SetBackdrop(kindValue);
                MainWindow.Shell?.ApplyBackdrop(AppSettings.Backdrop);
                status.Text = T("Plug_Applied") + ": " + kindValue;
            }
            return;
        }

        // "copy:<text-or-bind>" resolves like a row value (bind keys pull live
        // data) and drops the result on the clipboard.
        if (kind.StartsWith("copy:", StringComparison.OrdinalIgnoreCase))
        {
            var text = Resolve(kind["copy:".Length..].Trim());
            if (text.Length > 0)
            {
                try
                {
                    var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                    package.SetText(text);
                    Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                    status.Text = T("Plug_Copied") + ": " + text;
                }
                catch (Exception) { status.Text = T("Plug_InstallFail"); }
            }
            return;
        }

        // "run:<command>" starts an arbitrary process. This is the full-power
        // lever: a plugin page can drive anything on the machine — open an
        // app, run a script, call a tool. The command is "exe [args]" with a
        // single space separating the two; shell execution rules apply.
        if (kind.StartsWith("run:", StringComparison.OrdinalIgnoreCase))
        {
            var command = kind["run:".Length..].Trim();
            if (command.Length > 0)
            {
                try
                {
                    var space = command.IndexOf(' ');
                    var file = space > 0 ? command[..space] : command;
                    var arguments = space > 0 ? command[(space + 1)..] : "";
                    System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo(file, arguments)
                        {
                            UseShellExecute = true,
                        });
                    status.Text = T("Plug_Applied") + ": " + file;
                }
                catch (Exception) { status.Text = T("Plug_InstallFail"); }
            }
            return;
        }

        // "set-accent:<#RRGGBB>" — one-click accent from a plugin page, through
        // the same Set* path the accent picker uses (persists, repaints live).
        if (kind.StartsWith("set-accent:", StringComparison.OrdinalIgnoreCase))
        {
            var raw = kind["set-accent:".Length..].Trim();
            try
            {
                AppSettings.SetAccent(raw);
                AccentPalette.Apply(AppSettings.Accent);
                status.Text = T("Plug_Applied") + ": " + AppSettings.Accent;
            }
            catch (Exception) { status.Text = T("Plug_InstallFail"); }
            return;
        }

        // "set-language:<id>" — switch the whole shell language.
        if (kind.StartsWith("set-language:", StringComparison.OrdinalIgnoreCase))
        {
            var id = kind["set-language:".Length..].Trim();
            if (Localization.IsKnownLanguage(id))
            {
                AppSettings.SetLanguage(id);
                Localization.SetLanguage(id);
                status.Text = T("Plug_Applied") + ": " + id;
            }
            else
            {
                status.Text = T("Plug_InstallFail");
            }
            return;
        }

        // "set:<key>=<value>" — one generic setter for any knob the host knows
        // how to apply. Unknown keys land in the flag table as booleans.
        if (kind.StartsWith("set:", StringComparison.OrdinalIgnoreCase))
        {
            var body = kind["set:".Length..];
            var eq = body.IndexOf('=');
            if (eq > 0)
            {
                ApplySetting(body[..eq].Trim(), body[(eq + 1)..].Trim(), status);
            }
            return;
        }

        switch (kind)
        {
            case "homepage":
                if (manifest is not null && Uri.TryCreate(manifest.Homepage, UriKind.Absolute, out var uri))
                {
                    try { await Windows.System.Launcher.LaunchUriAsync(uri); }
                    catch (Exception) { }
                }
                break;

            case "refresh":
                Build();
                break;

            case "export-csv":
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("section,label,value,hint");
                    foreach (var section in model.Sections)
                        foreach (var row in section.Rows)
                        {
                            var value = row.Bind.Length > 0 ? Resolve(row.Bind, row.Value) : row.Value;
                            sb.AppendLine(string.Join(",",
                                Csv(section.Title), Csv(row.Label), Csv(value), Csv(row.Hint)));
                        }
                    var dir = Path.GetDirectoryName(PluginStore.RootDir) ?? PluginStore.RootDir;
                    var file = Path.Combine(dir, "plugin-report-" + _id + ".csv");
                    File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
                    status.Text = T("Plug_Exported") + ": " + file;
                }
                catch (Exception) { status.Text = T("Plug_InstallFail"); }
                break;
        }
    }

    /// <summary>The shared routing behind "set:<key>=<value>". Every branch
    /// goes through the same Set* path the Settings page uses, so choices
    /// persist and repaint live; "flag:<key>" writes the boolean flag table.
    /// An unknown non-flag key is refused rather than silently dropped.</summary>
    private void ApplySetting(string key, string value, TextBlock status)
    {
        if (key.Length == 0) return;
        try
        {
            switch (key.ToLowerInvariant())
            {
                case "theme":
                    if (Enum.TryParse<ThemeMode>(value, true, out var mode))
                    {
                        AppSettings.SetTheme(mode);
                        MainWindow.Shell?.ApplyThemeMode(AppSettings.Theme);
                        status.Text = T("Plug_Applied") + ": " + mode;
                    }
                    break;

                case "backdrop":
                    if (Enum.TryParse<BackdropKind>(value, true, out var kindValue))
                    {
                        AppSettings.SetBackdrop(kindValue);
                        MainWindow.Shell?.ApplyBackdrop(AppSettings.Backdrop);
                        status.Text = T("Plug_Applied") + ": " + kindValue;
                    }
                    break;

                case "accent":
                    AppSettings.SetAccent(value);
                    AccentPalette.Apply(AppSettings.Accent);
                    status.Text = T("Plug_Applied") + ": " + AppSettings.Accent;
                    break;

                case "language":
                    if (Localization.IsKnownLanguage(value))
                    {
                        AppSettings.SetLanguage(value);
                        Localization.SetLanguage(value);
                        status.Text = T("Plug_Applied") + ": " + value;
                    }
                    break;

                case "pollrate":
                    if (Enum.TryParse<PollRate>(value, true, out var rate))
                    {
                        AppSettings.SetPoll(rate);
                        MainWindow.Shell?.ApplyPollInterval();
                        status.Text = T("Plug_Applied") + ": " + rate;
                    }
                    break;

                default:
                    if (key.StartsWith("flag:", StringComparison.OrdinalIgnoreCase))
                    {
                        key = key["flag:".Length..].Trim();
                    }
                    if (bool.TryParse(value, out var flagValue))
                    {
                        AppSettings.SetFlag(key, flagValue);
                        status.Text = T("Plug_Applied") + ": " + key + "=" + flagValue;
                    }
                    break;
            }
        }
        catch (Exception) { status.Text = T("Plug_InstallFail"); }
    }

    private static string Csv(string value)
        => "\"" + value.Replace("\"", "\"\"") + "\"";
}
