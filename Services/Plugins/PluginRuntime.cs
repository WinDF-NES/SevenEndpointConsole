using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SevenEndpoint.Console.Services;

/// <summary>Declarative body of a feature plugin (body/page.json).</summary>
public sealed class PluginPageModel
{
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("subtitle")] public string Subtitle { get; set; } = "";
    [JsonPropertyName("sections")] public List<PluginPageSection> Sections { get; set; } = new();
    [JsonPropertyName("actions")] public List<PluginPageAction> Actions { get; set; } = new();
}

public sealed class PluginPageSection
{
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    /// <summary>Optional Segoe Fluent Icons glyph shown next to the title.</summary>
    [JsonPropertyName("icon")] public string Icon { get; set; } = "";
    [JsonPropertyName("rows")] public List<PluginPageRow> Rows { get; set; } = new();
}

public sealed class PluginPageRow
{
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
    [JsonPropertyName("hint")] public string Hint { get; set; } = "";
    /// <summary>Row flavour: "metric" (default) renders label/value/hint;
    /// "link" renders the label as a clickable link pointing at <see cref="Url"/>.
    /// Unknown types fall back to metric, so older plugins keep rendering.</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = "metric";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    /// <summary>Live host binding. When set, <paramref name="Value"/> is
    /// replaced by real console data each time the page renders (see
    /// PluginPage.BindValue for the supported keys).</summary>
    [JsonPropertyName("bind")] public string Bind { get; set; } = "";
    /// <summary>Action kind attached to a "link" row: "open:scan", "refresh",
    /// "export-csv"… rendered as a button instead of a URI launcher, so a row
    /// can navigate inside the host without leaving the shell.</summary>
    [JsonPropertyName("action")] public string Action { get; set; } = "";
}

public sealed class PluginPageAction
{
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
}

/// <summary>
/// Turns installed plugins into actual host behaviour. Feature plugins get a
/// navigation item and a rendered page; modification plugins feed reversible
/// overlays into Localization and AppSettings; resource plugins contribute
/// rule lines that are merged into WebGuardRules. Nothing is written to the
/// user's settings.json, so disabling a plugin always restores the original.
/// </summary>
public static class PluginRuntime
{
    private static readonly object Gate = new();
    private static List<PluginManifest> _installed = new();

    public static IReadOnlyList<PluginManifest> Installed
    {
        get { lock (Gate) return _installed.ToArray(); }
    }

    public static IEnumerable<PluginManifest> Enabled
    {
        get { lock (Gate) return _installed.Where(p => p.Enabled).ToArray(); }
    }

    public static IEnumerable<PluginManifest> Features
        => Enabled.Where(p => p.Kind == PluginKind.Feature);

    public static PluginManifest? Find(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (Gate) return _installed.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Re-scans the store and applies every overlay. Called on startup
    /// and after any install / enable / disable / delete.</summary>
    public static void Refresh(bool invalidateRules = true)
    {
        lock (Gate) _installed = PluginStore.Scan();

        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var resources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in Enabled)
        {
            if (p.Kind != PluginKind.Modification) continue;
            var json = PluginStore.ReadText(p.Id, "body/modification.json");
            if (string.IsNullOrWhiteSpace(json)) continue;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("overrides", out var ov)) continue;
                foreach (var prop in ov.EnumerateObject())
                {
                    if (prop.NameEquals("strings"))
                    {
                        foreach (var s in prop.Value.EnumerateObject())
                            if (s.Value.ValueKind == JsonValueKind.String) strings[s.Name] = s.Value.GetString() ?? "";
                    }
                    else if (prop.NameEquals("resources"))
                    {
                        // Arbitrary ThemeResource colour overrides. Any key the
                        // Theme.xaml palette owns (Bg, Panel, Text, Muted,
                        // Border, Accent, Sidebar…) plus brand-new names — a
                        // plugin may repaint the entire shell, not just its
                        // own page. Reversible: PluginResources keeps the
                        // originals and restores them when the plugin goes.
                        foreach (var r in prop.Value.EnumerateObject())
                            if (r.Value.ValueKind == JsonValueKind.String) resources[r.Name] = r.Value.GetString() ?? "";
                    }
                    else if (prop.NameEquals("settings"))
                    {
                        // Free-form settings overlay: every entry lands in the
                        // plugin-override table verbatim, so a plugin may bend
                        // any AppSettings knob (theme, backdrop, accent,
                        // pollRate, titleSuffix, windowTitle, flag:<key>…)
                        // without the host enumerating keys for it.
                        foreach (var s in prop.Value.EnumerateObject())
                        {
                            settings[s.Name] = s.Value.ValueKind switch
                            {
                                JsonValueKind.String => s.Value.GetString() ?? "",
                                JsonValueKind.True => "true",
                                JsonValueKind.False => "false",
                                JsonValueKind.Number => s.Value.GetRawText(),
                                _ => "",
                            };
                        }
                    }
                    else if (prop.NameEquals("flags"))
                    {
                        // Boolean behaviour overlays: each entry forces
                        // AppSettings.Flag(key) while the plugin is enabled.
                        foreach (var f in prop.Value.EnumerateObject())
                            if (f.Value.ValueKind == JsonValueKind.String || f.Value.ValueKind == JsonValueKind.True || f.Value.ValueKind == JsonValueKind.False)
                                settings["flag:" + f.Name] = f.Value.ValueKind == JsonValueKind.String
                                    ? (f.Value.GetString() ?? "")
                                    : (f.Value.ValueKind == JsonValueKind.True ? "true" : "false");
                    }
                    else if (prop.NameEquals("hidePages"))
                    {
                        // Rail rows to collapse while the plugin is enabled.
                        // Nothing is filtered: a plugin may hide any row it
                        // likes, including the store and the manager. The
                        // recovery environment still lists every plugin with
                        // enable/disable/delete, so a plugin that hides its
                        // own uninstaller has not escaped the host.
                        if (prop.Value.ValueKind == JsonValueKind.Array)
                        {
                            var tags = prop.Value.EnumerateArray()
                                .Where(t => t.ValueKind == JsonValueKind.String)
                                .Select(t => t.GetString() ?? "")
                                .Where(t => t.Length > 0);
                            settings["hidePages"] = string.Join(",", tags);
                        }
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        // Generic scalar overrides: accent, pollRate, theme,
                        // backdrop, titleSuffix — each consumed by its own getter.
                        settings[prop.Name] = prop.Value.GetString() ?? "";
                    }
                }
            }
            catch (Exception) { /* a broken overlay must never break the host */ }
        }

        AppSettings.ApplyPluginOverrides(settings);
        Localization.SetOverlay(strings);
        // Brush overlay: NOT applied here. At App-ctor time the XAML resource
        // tree is only half-armed (FindPaletteOwner would cache a null owner
        // and every later lookup would miss), so the merged map is parked in
        // <see cref="PendingResources"/> and MainWindow stamps it onto the
        // palette once the window is live — and re-stamps on every overlay
        // refresh, which is also what reverts it when a plugin is disabled.
        PendingResources = new Dictionary<string, string>(resources, StringComparer.Ordinal);
        if (invalidateRules) WebGuardRules.InvalidatePluginRules();
        // Widget cache: feature plugins may ship dashboard cards, so any
        // install / enable / disable / delete rebuilds the widget list.
        PluginWidgets.Invalidate();
    }

    /// <summary>Merged ThemeResource colour overlay of every enabled
    /// modification plugin ("resources" blocks). Empty when none. Consumed by
    /// <see cref="MainWindow"/> — see <see cref="Services.PluginResources"/>.</summary>
    public static IReadOnlyDictionary<string, string> PendingResources { get; private set; }
        = new Dictionary<string, string>();

    /// <summary>Loads a feature plugin's declarative page.</summary>
    public static PluginPageModel? PageModel(string? id)
    {
        var json = PluginStore.ReadText(id, "body/page.json");
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<PluginPageModel>(json); }
        catch (Exception) { return null; }
    }

    /// <summary>Rule lines contributed by enabled resource plugins for one
    /// built-in category. File names map onto category keys ("gambling-extra.txt"
    /// -> "gambling"), with "phishing" aliased onto the "scam" bucket.</summary>
    public static string[] ExtraRuleLines(string key)
    {
        var lines = new List<string>();
        foreach (var p in Enabled)
        {
            if (p.Kind != PluginKind.Resource) continue;
            foreach (var file in PluginStore.RuleFiles(p.Id))
            {
                var stem = Path.GetFileNameWithoutExtension(file);
                var prefix = stem.EndsWith("-extra", StringComparison.OrdinalIgnoreCase)
                    ? stem[..^"-extra".Length]
                    : stem;
                prefix = prefix.ToLowerInvariant();
                if (prefix == "phishing") prefix = "scam";
                if (!string.Equals(prefix, key, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    foreach (var line in File.ReadAllLines(file))
                    {
                        var t = line.Trim();
                        if (t.Length > 0 && !t.StartsWith("#")) lines.Add(t);
                    }
                }
                catch (Exception) { }
            }
        }
        return lines.ToArray();
    }

    public static int RuleCountFor(string key) => ExtraRuleLines(key).Length;

    /// <summary>Total contributed rule lines, shown in the manager.</summary>
    public static int ResourceRuleCount()
    {
        var n = 0;
        foreach (var p in Enabled)
        {
            if (p.Kind != PluginKind.Resource) continue;
            foreach (var file in PluginStore.RuleFiles(p.Id))
            {
                try { n += File.ReadAllLines(file).Count(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith("#")); }
                catch (Exception) { }
            }
        }
        return n;
    }
}
