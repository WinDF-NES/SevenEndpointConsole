using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Models;
using SevenEndpoint.Console.Services;

namespace SevenEndpoint.Console.ViewModels;

public static class Palette
{
    /// <summary>
    /// Set by MainWindow when the palette is forced rather than inherited from the
    /// OS (the SE_THEME dev switch). null = ask the OS.
    /// </summary>
    public static bool? ForceDark { get; set; }

    /// <summary>Whether the code-behind palette is currently resolving dark values.</summary>
    public static bool IsDarkNow => IsDark();

    /// <summary>Dark-mode decision made once per repaint batch. UISettings is a
    /// WinRT round trip; asking it per brush turned a theme flip into dozens.</summary>
    private static bool? _darkOverride;

    private static bool IsDark()
    {
        if (ForceDark is bool forced)
        {
            return forced;
        }

        try
        {
            var bg = new Windows.UI.ViewManagement.UISettings()
                .GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            return (bg.R + bg.G + bg.B) < 384;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Theme.xaml is pulled in via MergedDictionaries, so its ThemeDictionaries
    /// are NOT visible on Application.Resources.ThemeDictionaries (that stays
    /// empty). Code-behind lookups have to go through the merged dictionary that
    /// actually owns the palettes. Resolved once and cached — the merged
    /// dictionary list never changes after App start.
    /// </summary>
    private static ResourceDictionary? _paletteOwner;
    private static bool _ownerResolved;

    public static ResourceDictionary? FindPaletteOwner()
    {
        if (_ownerResolved) return _paletteOwner;
        _ownerResolved = true;

        var merged = Application.Current?.Resources?.MergedDictionaries;
        if (merged is null)
        {
            return null;
        }

        foreach (var dict in merged)
        {
            if (dict?.ThemeDictionaries is not { } themes ||
                !themes.TryGetValue("Light", out var lightObj) ||
                lightObj is not ResourceDictionary light)
            {
                continue;
            }

            // XamlControlsResources also exposes Light/Dark, so identify ours by a
            // key only it defines. Matching on "Light" alone picks the wrong one.
            if (light.ContainsKey("Bg"))
            {
                _paletteOwner = dict;
                break;
            }
        }

        return _paletteOwner;
    }

    /// <summary>
    /// Fetches a brush defined in Theme/Theme.xaml (single source of truth).
    /// <para>
    /// The returned brush is a SHARED, theme-tracking instance: when the shell
    /// flips light/dark, <see cref="NotifyThemeChanged"/> re-pins its colour, so
    /// every element holding it repaints without rebuilding. Handing out the raw
    /// dictionary brush here was the root cause of "colours stuck in the old
    /// theme" — a dictionary swap never mutates the object a page already
    /// assigned. Nothing in the app mutates or compares these brushes, so sharing
    /// is safe, and roughly a hundred call sites get correct theme behaviour
    /// without touching them.
    /// </para>
    /// </summary>
    public static Brush Brush(string key) => DynamicBrush(key);

    private static Brush Fallback =>
        new SolidColorBrush(Microsoft.UI.Colors.Magenta); // loud on purpose: never expected

    /// <summary>
    /// Brushes assigned from code do not follow a theme flip: a plain lookup
    /// hands out the raw SolidColorBrush from one of the ThemeDictionaries, and
    /// an element keeps that exact object after the dictionary in use changes.
    /// A dynamic brush is a single shared instance per key whose Color is
    /// re-pinned on <see cref="NotifyThemeChanged"/>. Sharing keeps lists cheap:
    /// a hundred verdict rows hold one brush, not a hundred subscriptions.
    /// </summary>
    private static readonly Dictionary<string, SolidColorBrush> DynamicBrushes = new();

    public static Brush DynamicBrush(string key)
    {
        lock (DynamicBrushes)
        {
            if (DynamicBrushes.TryGetValue(key, out var existing)) return existing;
            var brush = new SolidColorBrush();
            Repin(brush, key);
            DynamicBrushes[key] = brush;
            return brush;
        }
    }

    /// <summary>Re-pins every dynamic brush after a light/dark change. Called
    /// from the shell's theme hooks, on the UI thread.</summary>
    public static void NotifyThemeChanged()
    {
        lock (DynamicBrushes)
        {
            // One dark-decision for the whole batch: the OS colour query is not
            // free, and every brush in this pass must agree on the theme anyway.
            _darkOverride = IsDark();
            foreach (var pair in DynamicBrushes) Repin(pair.Value, pair.Key);
            _darkOverride = null;
        }
    }

    private static void Repin(SolidColorBrush brush, string key)
    {
        var owner = FindPaletteOwner();
        var dark = _darkOverride ?? IsDark();
        if (owner?.ThemeDictionaries is { } themes &&
            themes.TryGetValue(dark ? "Dark" : "Light", out var dictObj) &&
            dictObj is ResourceDictionary dict &&
            dict.TryGetValue(key, out var v) && v is Brush b)
        {
            if (b is SolidColorBrush s)
            {
                brush.Color = s.Color;
                return;
            }
        }

        // Anything defined outside the theme dictionaries (icons, fonts, styles).
        // Note: a plain lookup resolves theme dictionaries against the *app* theme,
        // not the element's, so it is only safe as a last resort.
        if (Application.Current?.Resources.TryGetValue(key, out var flat) == true && flat is Brush fb)
        {
            if (fb is SolidColorBrush fs) brush.Color = fs.Color;
            return;
        }

        brush.Color = Microsoft.UI.Colors.Magenta;
    }

    public static Geometry Geometry(string key)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var v) == true)
        {
            // icons are stored as Path holders (WinUI's PathGeometry.Figures takes no string)
            if (v is Geometry g)
            {
                return g;
            }
            if (v is Microsoft.UI.Xaml.Shapes.Path path && path.Data is Geometry pg)
            {
                return pg;
            }
        }
        return new RectangleGeometry();
    }
}

public enum NotiKind { Info, Block, Quar }

public sealed class NotificationRow
{
    public NotificationRow(NotificationItem item)
    {
        Item = item;
        var t = (item.Title ?? "").ToLowerInvariant();
        // Engine titles can be localised; keep the common CJK tokens so a
        // translated quarantine never degrades into a generic info row.
        Kind = t.Contains("quarantin") || t.Contains("隔离") || t.Contains("隔離") ? NotiKind.Quar
            : t.Contains("block") || t.Contains("threat") || t.Contains("ransom") || t.Contains("intercept")
              || t.Contains("拦截") || t.Contains("攔截") || t.Contains("阻止") || t.Contains("威脅")
              || t.Contains("威胁") || t.Contains("木马") || t.Contains("病毒") ? NotiKind.Block
            : NotiKind.Info;
    }

    public NotificationItem Item { get; }
    public NotiKind Kind { get; }

    public string Title => Item.Title ?? "-";
    public string Body => Item.Body ?? "-";
    public string Time => Item.Time ?? "";
    public long Pid => Item.Pid ?? 0;

    public string ProcessLine
    {
        get
        {
            if (string.IsNullOrEmpty(Item.Name)) return "";
            var s = Localization.T("Noti_ProcessPrefix") + Item.Name;
            if (Item.Pid is > 0) s += " · " + Localization.T("Noti_PidPrefix") + Item.Pid;
            if (!string.IsNullOrEmpty(Item.Path)) s += " · " + Item.Path;
            return s;
        }
    }

    /// <summary>
    /// Process and time on one line. The dashboard used to stack them as two
    /// separate text blocks, which cost every notification row a whole extra
    /// line - five of those made the notification card ~300px taller than the
    /// interception card it sits next to, so the right-hand card ended up with
    /// a third of its height as empty panel.
    /// </summary>
    public string MetaLine
    {
        get
        {
            var p = ProcessLine;
            var t = Time;
            if (p.Length == 0) return t;
            if (t.Length == 0) return p;
            // Two spaces, not a middle dot: ProcessLine already uses dots
            // between name / pid / path, so a third separator would read as
            // another field rather than as a gap.
            return p + "  " + t;
        }
    }

    public string IconKey => Kind switch
    {
        NotiKind.Block => "IconBan",
        NotiKind.Quar => "IconBox",
        _ => "IconBell",
    };

    // Fresh Path per evaluation: a Geometry cannot be shared by two Paths.
    public UIElement IconElement => Icons.Create(IconKey, IconStroke, 16);

    public Brush IconStroke => Kind switch
    {
        NotiKind.Block => Palette.Brush("Bad"),
        NotiKind.Quar => Palette.Brush("Warn"),
        _ => Palette.Brush("Accent"),
    };

    public Brush ChipBackground => Kind switch
    {
        NotiKind.Block => Palette.Brush("PillTermBg"),
        NotiKind.Quar => Palette.Brush("PillQuarBg"),
        _ => Palette.Brush("AccentSoft"),
    };
}

public sealed class InterceptionRow
{
    public InterceptionRow(InterceptionItem item)
    {
        Item = item;
        var act = (item.Action ?? "").ToLowerInvariant();
        // Cloud-scan rows carry stable tokens ("cloud:removed"…) instead of
        // pre-localised text, so a language switch relabels them for free.
        CloudAction = act switch
        {
            "cloud:removed" => "Cloud_ActionRemoved",
            "cloud:kept" => "Cloud_ActionKept",
            "cloud:quarantined" => "Action_Quarantined",
            "cloud:clean" => "Cloud_ResultClean",
            "cloud:error" => "Cloud_ResultError",
            _ => null,
        };
        Quarantined = act.Contains("quar") || act == "cloud:removed";
        ActionLabel = CloudAction is not null ? Localization.T(CloudAction)
            : Localization.T(Quarantined ? "Action_Quarantined" : "Action_Terminated");
        ThreatLine = Resolve(item.ThreatType);
        if (!string.IsNullOrEmpty(item.Confidence) && item.Confidence != ThreatLine)
        {
            ThreatLine += " (" + Resolve(item.Confidence) + ")";
        }
    }

    public InterceptionItem Item { get; }
    public bool Quarantined { get; }

    /// <summary>Localisation key of a cloud action, null for engine rows.</summary>
    public string? CloudAction { get; }

    /// <summary>Uniform clock column: the engine and the download guard feed
    /// mixed stamps ("10:15", "09:41:07", full dates), which made the time
    /// column ragged. Today shows "HH:mm"; anything older gains its date.</summary>
    public string Time => FormatTime(Item.TimeStr);

    private static string FormatTime(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "-";
        var s = raw.Trim();
        var formats = new[]
        {
            "HH:mm:ss", "HH:mm",
            "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm:ss",
        };
        DateTime t;
        if (DateTime.TryParseExact(s, formats,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out t) ||
            DateTime.TryParse(s, out t))
        {
            return t.Date == DateTime.Today
                ? t.ToString("HH:mm")
                : t.ToString("MM-dd HH:mm");
        }
        return s;
    }
    public string Type => Resolve(Item.Type);
    public string Name => Item.Name ?? "-";
    public string Path => Item.Path ?? "-";

    public string ThreatLine { get; }
    public string ActionLabel { get; }

    /// <summary>Turns guard tokens into live strings; anything else passes
    /// through untouched (engine rows carry plain text).</summary>
    private static string Resolve(string? value) => value switch
    {
        "cloud:scan" => Localization.T("Cloud_TypeCloud"),
        "cloud:removed" => Localization.T("Cloud_ActionRemoved"),
        "cloud:kept" => Localization.T("Cloud_ActionKept"),
        "cloud:quarantined" => Localization.T("Action_Quarantined"),
        "cloud:clean" => Localization.T("Cloud_ResultClean"),
        "cloud:error" => Localization.T("Cloud_ResultError"),
        _ => value ?? "-",
    };

    /// <summary>
    /// Colour pair for the action pill, by what actually happened. A clean
    /// cloud scan used to fall through to the "terminated" red, so a "安全"
    /// verdict was painted as an alarm.
    /// </summary>
    private (string Bg, string Fg) Tone => CloudAction switch
    {
        "Cloud_ResultClean" => ("PillOkBg", "Ok"),
        "Cloud_ResultError" => ("PillExitBg", "Muted"),
        "Cloud_ActionKept" => ("PillExitBg", "Muted"),
        "Cloud_ActionRemoved" => ("PillQuarBg", "Warn"),
        _ => Quarantined ? ("PillQuarBg", "Warn") : ("PillTermBg", "Bad"),
    };

    public Brush ActionBackground => Palette.Brush(Tone.Bg);
    public Brush ActionForeground => Palette.Brush(Tone.Fg);

    /// <summary>Icon key for the detail sheet's chip. A clean cloud verdict gets
    /// the shield, not the "blocked" ban: nothing was blocked.</summary>
    public string IconKey => CloudAction switch
    {
        "Cloud_ResultClean" => "IconShield",
        _ => Quarantined ? "IconBox" : "IconBan",
    };

    public UIElement IconElement => Icons.Create(IconKey, ActionForeground, 18);
}

public sealed class ChainRow
{
    public ChainRow(ChainItem item)
    {
        Item = item;
    }

    public ChainItem Item { get; }
    public string File => Item.File ?? "-";
    public string Mtime => Item.Mtime ?? "-";

    /// <summary>Row-local strings. A DataTemplate's DataContext is the row itself,
    /// so <c>{Binding Strings.X}</c> only resolves when the row exposes this; the
    /// singleton also raises a null-name PropertyChanged on language switch, which
    /// keeps the pill label live.</summary>
    public StringsViewModel Strings => StringsViewModel.Instance;
}

/// <summary>
/// One SevenAgent ETA event. The engine hands over the whole ring buffer with
/// every refresh, newest first; the page shows the first <c>EventsLimit</c>.
/// </summary>
public sealed class AgentEventRow
{
    public AgentEventRow(AgentEventItem item)
    {
        Item = item;
    }

    public AgentEventItem Item { get; }

    public string Time => string.IsNullOrEmpty(Item.Time) ? "-" : Item.Time!;
    public string Event => string.IsNullOrEmpty(Item.Event) ? "-" : Item.Event!;
    public string Detail => string.IsNullOrEmpty(Item.Detail) ? "-" : Item.Detail!;
    public string Pid => Item.Pid > 0 ? Item.Pid.ToString() : "-";
    public string Score => Item.Score > 0 ? Item.Score.ToString() : "-";

    /// <summary>Blocking events are the ones that stopped something; the rest
    /// were observed and released.</summary>
    public bool Blocked => Item.Blocked;

    public string StatusLabel => Localization.T(Item.Blocked ? "Event_Blocked" : "Event_Released");

    /// <summary>Released = seen and let through (green), blocked = stopped
    /// (red). Same pill pair the interception rows use, so the two tables
    /// read as one system.</summary>
    private (string Bg, string Fg) Tone => Item.Blocked
        ? ("PillTermBg", "Bad")
        : ("PillOkBg", "Ok");

    public Brush StatusBackground => Palette.Brush(Tone.Bg);
    public Brush StatusForeground => Palette.Brush(Tone.Fg);

    /// <summary>Row-local strings. A DataTemplate's DataContext is the row itself,
    /// so <c>{Binding Strings.X}</c> only resolves when the row exposes this; the
    /// singleton also raises a null-name PropertyChanged on language switch, which
    /// keeps the pill label live.</summary>
    public StringsViewModel Strings => StringsViewModel.Instance;
}

public sealed class SettingRow : INotifyPropertyChanged
{    private bool _value;

    public SettingRow(string key, string label, string desc, bool value, bool forced,
        string group = SettingsMeta.UnsortedGroup)
    {
        Key = key;
        Label = label;
        Desc = desc;
        _value = value;
        Forced = forced;
        Group = group;
    }

    public string Key { get; }
    public string Label { get; }
    public string Desc { get; }
    public bool Forced { get; }

    /// <summary>Which heading this row is drawn under. A plain string rather
    /// than an enum: rows can also arrive from the engine's payload, and those
    /// have no compile-time group at all.</summary>
    public string Group { get; }

    public bool Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Metadata mirroring the web client's LABELS table. LabelKey/DescKey are
/// Localization keys rather than literal text: rows are rebuilt on every language
/// switch, so resolving them late keeps the whole page translated.
/// <para>
/// <c>Default</c> is the shipped state of a switch nobody has touched yet. The
/// list is the settings page's own: the rows are drawn from here whether or not
/// an engine is answering, so a missing default would mean a switch that starts
/// out lying about the protection it is supposed to describe.
/// </para>
/// </summary>
public static class SettingsMeta
{
    /// <summary>
    /// The security switches, in page order, each tagged with the group heading
    /// it belongs under. The tag is what lets the page draw four short lists
    /// instead of one long one: "cloud" reads as one feature, and a reader
    /// looking for "does this thing upload my files" goes to "privacy".
    /// <para>
    /// <c>Group</c> values match <see cref="Groups"/>. A row whose group has no
    /// heading falls into <see cref="UnsortedGroup"/>, which the page draws last
    /// without a title — that is where an engine's unknown new switch lands.
    /// </para>
    /// </summary>
    public static readonly (string Key, string LabelKey, string DescKey, bool Forced, bool Default, string Group)[] Flags =
    {
        ("DefenseMode", "Flag_DefenseMode_Label", "Flag_DefenseMode_Desc", false, false, "realtime"),
        ("high_sensitivity", "Flag_high_sensitivity_Label", "Flag_high_sensitivity_Desc", false, true, "detect"),
        ("auto_handle", "Flag_auto_handle_Label", "Flag_auto_handle_Desc", false, true, "detect"),
        ("enhanced_mode", "Flag_enhanced_mode_Label", "Flag_enhanced_mode_Desc", false, true, "realtime"),
        ("realtime_protect", "Flag_realtime_protect_Label", "Flag_realtime_protect_Desc", true, true, "realtime"),
        ("process_protect", "Flag_process_protect_Label", "Flag_process_protect_Desc", false, true, "realtime"),
        ("file_protect", "Flag_file_protect_Label", "Flag_file_protect_Desc", false, true, "realtime"),
        ("file_modify_monitor", "Flag_file_modify_monitor_Label", "Flag_file_modify_monitor_Desc", false, true, "realtime"),
        ("cloud_scan", "Flag_cloud_scan_Label", "Flag_cloud_scan_Desc", false, true, "cloud"),
        ("menu_scan", "Flag_menu_scan_Label", "Flag_menu_scan_Desc", false, false, "cloud"),
        ("etw_telemetry", "Flag_etw_telemetry_Label", "Flag_etw_telemetry_Desc", false, false, "privacy"),
        ("privacy_enabled", "Flag_privacy_enabled_Label", "Flag_privacy_enabled_Desc", false, false, "privacy"),
        ("edr_protect", "Flag_edr_protect_Label", "Flag_edr_protect_Desc", false, true, "detect"),
        ("dll_sideload_protect", "Flag_dll_sideload_protect_Label", "Flag_dll_sideload_protect_Desc", false, true, "detect"),
        // Unlocks CMD / Task Manager / registry tools and repairs the security
        // policy keys. The engine backs the registry up on first use and checks
        // it with MD5, so the switch is safe to flip and safe to leave on.
        ("policy_autorepair", "Flag_policy_autorepair_Label", "Flag_policy_autorepair_Desc", false, true, "realtime"),
    };

    /// <summary>Group headings, top to bottom. The label keys are reused where a
    /// switch of the same name already exists — "云查杀" is a heading and the
    /// name of the switch the engine used to draw as its own row, so one
    /// translation serves both.</summary>
    public static readonly (string Key, string LabelKey)[] Groups =
    {
        ("cloud", "Flag_cloud_scan_Label"),
        ("realtime", "Flag_realtime_protect_Label"),
        ("detect", "SecGroup_Detect"),
        ("privacy", "SecGroup_Privacy"),
    };

    /// <summary>Rows drawn by hand rather than as a generic toggle. The cloud
    /// engine switch and the Explorer entry are the real controls for
    /// <c>cloud_scan</c> and <c>menu_scan</c>: two switches for one policy meant
    /// one of them could sit in the "off" position while the other said "on", so
    /// only the real one is left on screen. The flags are still stored and still
    /// follow their switch.</summary>
    public static readonly string[] Folded = { "cloud_scan", "menu_scan" };

    /// <summary>Where a switch lands when no heading claims it — an engine this
    /// build has never met, reporting a flag it invented.</summary>
    public const string UnsortedGroup = "";

    public static bool IsFolded(string key) => Array.IndexOf(Folded, key) >= 0;

    public static string GroupOf(string key)
    {
        foreach (var meta in Flags)
        {
            if (meta.Key == key) return meta.Group;
        }
        return UnsortedGroup;
    }

    public static readonly (string Key, string Label)[] ModelOptions =
    {
        // The engine's own default since the V3 Flash worker landed: it runs
        // two concurrent scans with no window. Listed first so the combo box
        // opens on the engine's default instead of on an option that has to be
        // picked by hand.
        ("seven-v3-flash", "SevenEngine V3 Flash (2 concurrent, default)"),
        ("xdows-flash", "Xdows Model — Flash"),
        ("xdows-standard", "Xdows Model — Standard"),
        ("xdows-pro", "Xdows Model — Pro"),
        ("xdows-adaptive", "Xdows Model — Adaptive"),
        ("tanka2", "Tanka2-Agent (DEF Project)"),
        ("seven", "SevenEngine (legacy worker)"),
    };
}

/// <summary>
/// One row of the cloud-scan page's local record table. Reads live strings at
/// property access time, so a language switch relabels rows on rebuild.
/// </summary>
public sealed class CloudRecordRow
{
    public CloudRecordRow(CloudScanRecord rec) => Rec = rec;

    public CloudScanRecord Rec { get; }

    public string Name => Rec.Name;
    public string Time => Rec.Time;
    public string ScoreText => Rec.Score is null ? "-" : Math.Round(Rec.Score.Value).ToString("0");

    public string Verdict => Rec.Verdict switch
    {
        "clean" => Localization.T("Cloud_ResultClean"),
        "malware" => Localization.T("Cloud_ResultMalware"),
        "error" => Localization.T("Cloud_ResultError"),
        _ => Localization.T("Cloud_Scanning"),
    };

    // Dynamic: the record table is built once per page visit and must still
    // repaint when the shell flips light/dark underneath it.
    public Brush VerdictBrush => Rec.Verdict switch
    {
        "clean" => Palette.DynamicBrush("Ok"),
        "malware" => Palette.DynamicBrush("Bad"),
        "error" => Palette.DynamicBrush("Warn"),
        _ => Palette.DynamicBrush("Muted"),
    };

    public string ActionText => Rec.Action switch
    {
        "restored" => Rec.Verdict == "clean" ? Localization.T("Cloud_NotiClean") : "",
        "removed" => Localization.T("Cloud_ActionRemoved"),
        "kept" => Localization.T("Cloud_ActionKept"),
        "quarantined" => Localization.T("Action_Quarantined"),
        _ => "",
    };

    public StringsViewModel Strings => StringsViewModel.Instance;
}

/// <summary>
/// One selectable row of the quarantine page. Keeps its own checked state so
/// select-all / delete / restore act on exactly what the user sees.
/// </summary>
public sealed class QuarantineRow : INotifyPropertyChanged
{
    private bool _isSelected;

    public QuarantineRow(QuarantineEntry entry) => Entry = entry;

    public QuarantineEntry Entry { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public string Name => Entry.Name;
    public string Time => Entry.Time;
    public string ScoreText => Entry.Score is null ? "-" : Math.Round(Entry.Score.Value).ToString("0");
    public string Path => Entry.OriginalPath;

    public StringsViewModel Strings => StringsViewModel.Instance;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name ?? ""));
}
