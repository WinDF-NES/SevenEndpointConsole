using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace SevenEndpoint.Console.Services;

/// <summary>One entry of a feature plugin's <c>body/widgets.json</c> — a card
/// the plugin contributes to the console's home dashboard.</summary>
public sealed class PluginWidgetDef
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("subtitle")] public string Subtitle { get; set; } = "";
    /// <summary>Optional Segoe Fluent Icons glyph in the card header.</summary>
    [JsonPropertyName("icon")] public string Icon { get; set; } = "";
    /// <summary>Card kind: "stat" (big value), "progress" (percentage bar),
    /// "list" (label/value rows), "buttons" (action row), "xaml" (free XAML).
    /// Unknown kinds are skipped with a DevLog line.</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = "stat";
    /// <summary>Live bind key for stat/progress values ("cpu", "ram", "recycle",
    /// any page bind key, "flag:<key>", "setting:<key>").</summary>
    [JsonPropertyName("bind")] public string Bind { get; set; } = "";
    /// <summary>Static fallback shown when the bind key resolves to nothing.</summary>
    [JsonPropertyName("value")] public string Value { get; set; } = "";
    /// <summary>Percent cap for progress widgets. Defaults to 100.</summary>
    [JsonPropertyName("max")] public double Max { get; set; } = 100;
    /// <summary>List rows: label + live value + optional action button.</summary>
    [JsonPropertyName("rows")] public List<PluginWidgetRow> Rows { get; set; } = new();
    /// <summary>Button widgets: label + action kind (same engine as pages).</summary>
    [JsonPropertyName("buttons")] public List<PluginWidgetButton> Buttons { get; set; } = new();
    /// <summary>XAML widgets: plugin-relative path to a .xaml file. Loaded with
    /// XamlReader.Load; any Button inside whose Tag starts with a known action
    /// prefix ("open:…", "clean-now", "notify:…") is wired to the action engine.</summary>
    [JsonPropertyName("xaml")] public string Xaml { get; set; } = "";
    /// <summary>Row span in the dashboard flow grid: 1 = quarter width
    /// (default), 2 = half, 4 = full width. Clamped to 1..4.</summary>
    [JsonPropertyName("span")] public int Span { get; set; } = 1;
    /// <summary>Sort key across every enabled plugin; lower comes first.</summary>
    [JsonPropertyName("order")] public int Order { get; set; } = 100;
    [JsonPropertyName("plugin")] public string Plugin { get; set; } = "";

    [JsonIgnore] public string PluginName { get; set; } = "";
}

public sealed class PluginWidgetRow
{
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("bind")] public string Bind { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
    [JsonPropertyName("action")] public string Action { get; set; } = "";
}

public sealed class PluginWidgetButton
{
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("action")] public string Action { get; set; } = "";
}

/// <summary>
/// Builds the plugin-contributed widget cards for the home dashboard. Every
/// enabled feature plugin may ship <c>body/widgets.json</c> plus optional free
/// XAML files; this class turns them into real WinUI cards that sit under the
/// stat row. Nothing is persisted: disable the plugin and its widgets vanish,
/// which is exactly how the rest of the plugin system behaves.
/// <para>
/// A broken widget (bad JSON, invalid XAML, unknown type) is skipped with one
/// DevLog line — a plugin can never take the dashboard down with it.
/// </para>
/// </summary>
public static class PluginWidgets
{
    private static readonly object Gate = new();
    private static List<PluginWidgetDef>? _defs;

    /// <summary>Called after every PluginRuntime.Refresh so the dashboard
    /// rebuilds on install / enable / disable / delete.</summary>
    public static event Action? Changed;

    public static void Invalidate()
    {
        lock (Gate) _defs = null;
        try { Changed?.Invoke(); }
        catch (Exception) { /* a dead subscriber must not break the refresh */ }
    }

    /// <summary>Aggregated widget list, ordered by (order, plugin, id).</summary>
    public static IReadOnlyList<PluginWidgetDef> Widgets()
    {
        lock (Gate)
        {
            if (_defs is not null) return _defs;
            var defs = new List<PluginWidgetDef>();
            foreach (var p in PluginRuntime.Features)
            {
                var json = PluginStore.ReadText(p.Id, "body/widgets.json");
                if (string.IsNullOrWhiteSpace(json)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        try
                        {
                            var def = JsonSerializer.Deserialize<PluginWidgetDef>(el.GetRawText());
                            if (def is null) continue;
                            def.Plugin = p.Id;
                            def.PluginName = p.Name;
                            defs.Add(def);
                        }
                        catch (Exception) { /* one bad widget, not the plugin */ }
                    }
                }
                catch (Exception) { /* broken file: no widgets from this plugin */ }
            }
            _defs = defs.OrderBy(d => d.Order)
                        .ThenBy(d => d.Plugin, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(d => d.Id, StringComparer.OrdinalIgnoreCase)
                        .ToList();
            return _defs;
        }
    }

    // ===================== rendering =====================

    private static Brush TextBrush() => ShellTheme.IsDark()
        ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF2))
        : new SolidColorBrush(Windows.UI.Color.FromArgb(0xE4, 0x00, 0x00, 0x00));

    private static Brush MutedBrush() => ShellTheme.IsDark()
        ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x9E, 0xFF, 0xFF, 0xFF))
        : new SolidColorBrush(Windows.UI.Color.FromArgb(0x9E, 0x00, 0x00, 0x00));

    /// <summary>
    /// Packs the widgets into rows of at most 4 span units and returns the
    /// host StackPanel content. Callers append the result into the dashboard.
    /// </summary>
    public static void Populate(StackPanel host)
    {
        host.Children.Clear();
        var widgets = Widgets();
        if (widgets.Count == 0)
        {
            host.Visibility = Visibility.Collapsed;
            return;
        }
        host.Visibility = Visibility.Visible;

        var row = new List<PluginWidgetDef>();
        var rowSpan = 0;
        void Flush()
        {
            if (row.Count == 0) return;
            host.Children.Add(BuildRow(row, rowSpan));
            row.Clear();
            rowSpan = 0;
        }
        foreach (var def in widgets)
        {
            var span = Math.Clamp(def.Span, 1, 4);
            if (rowSpan + span > 4) Flush();
            row.Add(def);
            rowSpan += span;
        }
        Flush();
    }

    /// <summary>One flow row: a Grid with a proportional column per widget, so
    /// a span-2 card really is twice as wide as a span-1 card.</summary>
    private static FrameworkElement BuildRow(List<PluginWidgetDef> defs, int spanTotal)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        for (var i = 0; i < defs.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(defs[i].Span, GridUnitType.Star),
            });
            if (i < defs.Count - 1)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            }
        }
        var col = 0;
        foreach (var def in defs)
        {
            var card = BuildCard(def);
            Grid.SetColumn(card, col);
            grid.Children.Add(card);
            col += def.Span;
            if (col < grid.ColumnDefinitions.Count) col += 1; // gap column
        }
        _ = spanTotal;
        return grid;
    }

    /// <summary>Card chrome shared by every widget kind: CardBorderStyle, a
    /// header line (glyph + title + optional subtitle) then the kind body.</summary>
    private static FrameworkElement BuildCard(PluginWidgetDef def)
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["CardBorderStyle"],
            Padding = new Thickness(18, 14, 18, 14),
        };
        var stack = new StackPanel { Spacing = 10 };

        // Header: icon + title (+ subtitle right-aligned). Same weight as the
        // dashboard's own card headers so plugin cards never look cheaper.
        if (def.Title.Length > 0)
        {
            var head = new Grid();
            var headStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (def.Icon.Length > 0)
            {
                headStack.Children.Add(new FontIcon
                {
                    Glyph = def.Icon,
                    FontSize = 16,
                    FontFamily = new FontFamily("Segoe Fluent Icons"),
                    Foreground = MutedBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            headStack.Children.Add(new TextBlock
            {
                Text = def.Title,
                Style = (Style)Application.Current.Resources["CardHeaderText"],
                Margin = new Thickness(0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            head.Children.Add(headStack);
            if (def.Subtitle.Length > 0)
            {
                var sub = new TextBlock
                {
                    Text = def.Subtitle,
                    FontSize = 12,
                    Foreground = MutedBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(sub, 1);
                head.Children.Add(sub);
                Grid.SetColumn(headStack, 0);
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            }
            stack.Children.Add(head);
        }

        var body = BuildBody(def);
        if (body is not null) stack.Children.Add(body);

        card.Child = stack;
        return card;
    }

    private static FrameworkElement? BuildBody(PluginWidgetDef def)
    {
        try
        {
            return def.Type.Trim().ToLowerInvariant() switch
            {
                "stat" => BuildStat(def),
                "progress" => BuildProgress(def),
                "list" => BuildList(def),
                "buttons" => BuildButtons(def),
                "xaml" => BuildXaml(def),
                _ => null,
            };
        }
        catch (Exception ex)
        {
            App.DevLog($"widget {def.Plugin}/{def.Id} render failed: {ex.GetType().Name} {ex.Message}");
            return new TextBlock
            {
                Text = def.Id,
                FontSize = 12,
                Foreground = MutedBrush(),
            };
        }
    }

    /// <summary>"stat": one loud value, one quiet caption. The value rebinds on
    /// every dashboard visit (Loaded) — cheap string lookups only.</summary>
    private static FrameworkElement BuildStat(PluginWidgetDef def)
    {
        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(new TextBlock
        {
            Text = ResolveNow(def.Bind, def.Value),
            FontSize = 26,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = TextBrush(),
        });
        if (def.Subtitle.Length == 0 && def.PluginName.Length > 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = def.PluginName,
                FontSize = 12,
                Foreground = MutedBrush(),
            });
        }
        return stack;
    }

    /// <summary>"progress": numeric bind ("cpu", "ram-percent", …) as a
    /// percentage bar with the numeric readout beside it. The bar is two
    /// Borders in star-weighted grid columns, not a ProgressBar: the stock
    /// control's default style is not in this app's resource context and
    /// instantiating it throws COMException 0x80263000 — pure primitives
    /// always render.</summary>
    private static FrameworkElement BuildProgress(PluginWidgetDef def)
    {
        var stack = new StackPanel { Spacing = 6 };
        var value = ResolveNow(def.Bind, def.Value);
        var percent = ParsePercent(value, def.Max);
        var cap = def.Max <= 0 ? 100 : def.Max;

        var accent = (Brush)Application.Current.Resources["Accent"];
        var track = (Brush)Application.Current.Resources["ThBg"];

        var grid = new Grid { Height = 6, CornerRadius = new CornerRadius(3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(Math.Max(0.5, percent), GridUnitType.Star),
        });
        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(Math.Max(0.5, cap - percent), GridUnitType.Star),
        });
        var fill = new Border { Background = accent, CornerRadius = new CornerRadius(3, 0, 0, 3) };
        Grid.SetColumn(fill, 0);
        grid.Children.Add(fill);
        var rest = new Border { Background = track, CornerRadius = new CornerRadius(0, 3, 3, 0) };
        Grid.SetColumn(rest, 1);
        grid.Children.Add(rest);

        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = TextBrush(),
        });
        stack.Children.Add(grid);
        return stack;
    }

    /// <summary>"list": compact label/value rows, optionally one with a real
    /// action button — the dashboard's front door for plugin shortcuts.</summary>
    private static FrameworkElement BuildList(PluginWidgetDef def)
    {
        var stack = new StackPanel { Spacing = 2 };
        foreach (var row in def.Rows.Take(8))
        {
            var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = row.Label,
                FontSize = 13,
                Foreground = MutedBrush(),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0),
            };
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);

            if (row.Action.Length > 0)
            {
                var btn = new Button
                {
                    Content = row.Label,
                    Padding = new Thickness(12, 3, 12, 5),
                    FontSize = 12,
                };
                btn.Click += async (_, _) => await PluginActions.RunAsync(row.Action, def.Plugin, null);
                Grid.SetColumn(btn, 1);
                grid.Children.Add(btn);
            }
            else
            {
                var value = new TextBlock
                {
                    Text = ResolveNow(row.Bind.Length > 0 ? row.Bind : row.Value, row.Value),
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = TextBrush(),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(value, 1);
                grid.Children.Add(value);
            }
            stack.Children.Add(grid);
        }
        return stack;
    }

    /// <summary>"buttons": a horizontal action bar, wired to the shared engine.</summary>
    private static FrameworkElement BuildButtons(PluginWidgetDef def)
    {
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
        };
        foreach (var btnDef in def.Buttons.Take(6))
        {
            var btn = new Button
            {
                Content = btnDef.Label,
                Padding = new Thickness(14, 4, 14, 6),
            };
            btn.Click += async (_, _) => await PluginActions.RunAsync(btnDef.Action, def.Plugin, null);
            bar.Children.Add(btn);
        }
        return bar;
    }

    /// <summary>
    /// "xaml": the full-freedom card. The plugin ships a real XAML file and the
    /// host loads it with XamlReader.Load — any layout, any control, theme
    /// brushes included, no code-behind. Buttons get wired by Tag convention:
    /// any FrameworkElement whose Tag starts with an action prefix ("open:…",
    /// "run:…", "set:…", "clean-now", "notify:…" …) is hooked to
    /// <see cref="PluginActions"/> on Tapped/Click.
    /// </summary>
    private static FrameworkElement? BuildXaml(PluginWidgetDef def)
    {
        if (def.Xaml.Length == 0) return null;
        var raw = PluginStore.ReadText(def.Plugin, def.Xaml);
        if (string.IsNullOrWhiteSpace(raw)) return null;

        object? tree;
        try
        {
            tree = Microsoft.UI.Xaml.Markup.XamlReader.Load(raw);
        }
        catch (Exception ex)
        {
            App.DevLog($"widget xaml {def.Plugin}/{def.Id} failed: {ex.Message}");
            return new TextBlock
            {
                Text = def.Id,
                FontSize = 12,
                Foreground = MutedBrush(),
            };
        }
        if (tree is not FrameworkElement root) return null;

        // Wire every action-tagged element in the loaded tree. Depth-limited
        // walk with a hard cap: a pathological XAML cannot stall the dashboard.
        WireActions(root, def.Plugin);
        return root;
    }

    private static void WireActions(DependencyObject root, string pluginId)
    {
        var pending = new Stack<(DependencyObject Node, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count > 0)
        {
            var (node, depth) = pending.Pop();
            if (depth > 12) continue;

            if (node is FrameworkElement fe && fe.Tag is string tag && tag.Length > 0
                && LooksLikeAction(tag))
            {
                var captured = tag;
                if (fe is Button btn) btn.Click += async (_, _) => await PluginActions.RunAsync(captured, pluginId, null);
                else if (fe is HyperlinkButton link) link.Click += async (_, _) => await PluginActions.RunAsync(captured, pluginId, null);
                else if (fe is ToggleSwitch ts)
                {
                    // Tag convention for switches: "set:<key>" without a value —
                    // the toggle state becomes the value on every flip.
                    var key = captured.StartsWith("set:", StringComparison.OrdinalIgnoreCase)
                        ? captured["set:".Length..].Trim() : captured;
                    ts.Toggled += (s, e) => _ = PluginActions.RunAsync(
                        "set:" + key + "=" + (ts.IsOn ? "true" : "false"), pluginId, null);
                }
                else fe.Tapped += async (_, _) => await PluginActions.RunAsync(captured, pluginId, null);
            }

            var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
            {
                if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i) is { } child)
                    pending.Push((child, depth + 1));
            }
        }
    }

    private static bool LooksLikeAction(string tag)
        => tag.StartsWith("open:", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("open-plugin:", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("open-url:", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("set-theme:", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("set-backdrop:", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("set-accent:", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("set-language:", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("set:", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("copy:", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("run:", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("notify:", StringComparison.OrdinalIgnoreCase)
           || tag.StartsWith("export-csv", StringComparison.OrdinalIgnoreCase)
           || tag.Equals("clean-now", StringComparison.OrdinalIgnoreCase)
           || tag.Equals("boost-now", StringComparison.OrdinalIgnoreCase)
           || tag.Equals("homepage", StringComparison.OrdinalIgnoreCase)
           || tag.Equals("refresh", StringComparison.OrdinalIgnoreCase);

    // ===================== helpers =====================

    /// <summary>Resolves a bind key right now (dashboard rebuilds on every
    /// visit, so live lookups beat a binding pipeline here).</summary>
    private static string ResolveNow(string bind, string fallback)
    {
        if (bind.Length == 0) return fallback;
        return PluginBindings.Raw(bind) ?? fallback;
    }

    private static double ParsePercent(string raw, double max)
    {
        var t = raw.Trim().TrimEnd('%');
        if (double.TryParse(t, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var v))
        {
            return v;
        }
        return 0;
    }
}
