using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SevenEndpoint.Console.Services;

/// <summary>How the shell resolves light vs dark.</summary>
public enum ThemeMode
{
    Follow,
    Light,
    Dark,
}

/// <summary>Window background material. Mica is the Windows 11 default; acrylic
/// is the blur material, None paints a plain solid.</summary>
public enum BackdropKind
{
    Mica,
    MicaAlt,
    Acrylic,
    None,
}

/// <summary>How often the shell polls the endpoint engine. Experimental: the
/// interval used to be hard-coded at 1500 ms.</summary>
public enum PollRate
{
    /// <summary>1000 ms — snappier tiles, more engine traffic.</summary>
    Fast,
    /// <summary>1500 ms — the previous fixed behaviour.</summary>
    Normal,
    /// <summary>3000 ms — for laptops on battery.</summary>
    Eco,
}

/// <summary>
/// Very small JSON store under %LOCALAPPDATA%. Only the three shell-level
/// preferences live here (language, theme, accent) — everything else is owned by
/// the endpoint service and arrives over /api/settings, so it must not be
/// duplicated locally.
/// </summary>
public static class AppSettings
{
    public const string DefaultAccent = AccentPalette.Default;

    public static string LanguageId { get; private set; } = Localization.DefaultId;  // en-US

    /// <summary>The window caption a modification plugin may rename
    /// ("settings": { "windowTitle": "…" }). Empty override = the product
    /// name. Reversible: lives only in the plugin-override table.</summary>
    public static string WindowTitle =>
        PluginOverride("windowTitle") is { Length: > 0 } title
            ? title
            : "SevenEndpoint Security Console";
    // The getter applies a reversible modification-plugin override on top
    // ("theme": "Follow"|"Light"|"Dark"). Save() writes the backing field, so
    // a plugin can never contaminate settings.json — disabling the plugin
    // restores the user's own mode immediately.
    private static ThemeMode _theme = ThemeMode.Follow;
    public static ThemeMode Theme
    {
        get => PluginOverride("theme") is { Length: > 0 } t
               && Enum.TryParse<ThemeMode>(t, true, out var mode)
            ? mode
            : _theme;
        private set => _theme = value;
    }
    // Backing fields hold the *user's* choice; the public getters apply a
    // reversible plugin overlay on top. Save() writes the backing fields, so a
    // modification plugin can never contaminate settings.json.
    private static string _accent = DefaultAccent;
    private static PollRate _poll = PollRate.Normal;
    // Once the user picks a swatch by hand their choice outranks any
    // modification-plugin accent override: without the pin, a plugin that
    // overrides the accent kept the picker from ticking any swatch (the pinned
    // colour is rarely one of the 49 tiles) and quietly reverted every pick on
    // the next launch. Follow-system still owns the live brushes while on.
    private static bool _accentPinned;
    private static readonly Dictionary<string, string> PluginOverrides =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Canonical #RRGGBB. Legacy keys ("red"…) are normalised on load.</summary>
    public static string Accent => _accentPinned
        ? _accent
        : PluginOverride("accent") is { Length: > 0 } a ? a : _accent;
    /// <summary>
    /// True when the accent tracks the Windows personalisation colour instead of
    /// the stored swatch. <see cref="Accent"/> keeps the last manually picked
    /// colour, so turning following off hands that swatch back.
    /// </summary>
    public static bool AccentFollowSystem { get; private set; }
    /// <summary>Release channel the update checker consults. Defaults to GA.</summary>
    public static UpdateChannel Channel { get; private set; } = UpdateChannel.Ga;
    /// <summary>Window background material. Defaults to Mica. A modification
    /// plugin can override it ("backdrop": "Mica"|"MicaAlt"|"Acrylic"|"None")
    /// the same reversible way as the theme.</summary>
    private static BackdropKind _backdrop = BackdropKind.Mica;
    public static BackdropKind Backdrop
    {
        get => PluginOverride("backdrop") is { Length: > 0 } b
               && Enum.TryParse<BackdropKind>(b, true, out var kind)
            ? kind
            : _backdrop;
        private set => _backdrop = value;
    }
    /// <summary>Whether the About page shows the echo-cave card. Off by default.</summary>
    public static bool CaveVisible { get; private set; }

    /// <summary>
    /// Country / region, as an ISO 3166-1 alpha-2 code. Empty until the
    /// first-run flow asks; capability rules in <see cref="RegionPolicy"/> key
    /// off this, so it must never be guessed from the system locale — a wrong
    /// guess would silently switch features off.
    /// </summary>
    public static string Region { get; private set; } = "";

    /// <summary>
    /// True once the user has ticked the acknowledgement on the restricted-region
    /// warning. Kept separate from <see cref="Region"/> on purpose: changing
    /// region later must re-ask, and a fresh install must never inherit a
    /// previous "I accept" from a different place.
    /// </summary>
    public static bool RiskAccepted { get; private set; }

    /// <summary>Developer mode: verbose lifecycle logging to debug-log.txt.</summary>
    public static bool DebugMode { get; private set; }

    /// <summary>
    /// Whether the developer-only rows are drawn in Settings (today that is the
    /// dynamic rainbow and its speed). Deliberately separate from
    /// <see cref="DebugMode"/>: verbose logging is a diagnostic, this is a
    /// display choice, and the hidden page needs a way to put the extra rows
    /// away again without giving up the log. A file written before the field
    /// existed inherits its debug-mode value, so upgrading changes nothing that
    /// is already on screen.
    /// </summary>
    public static bool ShowDevOptions { get; private set; }

    public static void SetShowDevOptions(bool on)
    {
        if (ShowDevOptions == on) return;
        ShowDevOptions = on;
        Save();
    }

    /// <summary>Developer mode: enforce the one-instance-per-machine limit. On by
    /// default; developers turn it off to run several consoles side by side.</summary>
    public static bool SingleInstance { get; private set; } = true;

    /// <summary>Developer mode: automatically open the crash diagnostics window
    /// after an unhandled exception. On by default.</summary>
    public static bool Diagnostics { get; private set; } = true;

    /// <summary>Last shell-window bounds "x,y,w,h" in physical pixels, saved on
    /// close and restored on launch. null = first run, centre the default size.
    /// A maximized window saves nothing: restoring into a maximized-sized
    /// normal window is worse than the default.</summary>
    public static string? WindowRect { get; private set; }

    /// <summary>The window was maximized when it last closed. Restored on
    /// launch after the normal bounds are applied, so "restore down" still
    /// lands on the user's last non-maximized size.</summary>
    public static bool WindowMaximized { get; private set; }

    public static void SetWindowMaximized(bool maximized)
    {
        if (WindowMaximized == maximized) return;
        WindowMaximized = maximized;
        Save();
    }

    /// <summary>Navigation pane collapsed to icon-only mode. Remembered across
    /// launches: a user who tucked the pane away does not want it springing
    /// open again on every restart.</summary>
    public static bool NavCollapsed { get; private set; }

    public static void SetNavCollapsed(bool collapsed)
    {
        if (NavCollapsed == collapsed) return;
        NavCollapsed = collapsed;
        Save();
    }

    /// <summary>Whether the plugin store also lists AI-authored plugins
    /// (index entries flagged "ai": true). Off by default: the front page of
    /// the store stays human-curated, the toggle next to the search box
    /// reveals the AI shelf.</summary>
    public static bool ShowAiPlugins { get; private set; }

    public static void SetShowAiPlugins(bool on)
    {
        if (ShowAiPlugins == on) return;
        ShowAiPlugins = on;
        Save();
    }

    // ---- plugin store: local stars, install counters, sort mode ----
    // These are per-machine values, not a global registry: the store index is
    // a static file on raw.githubusercontent, so there is nowhere server-side
    // to aggregate counts yet. Stars persist so the "by stars" sort has data;
    // install counts increment on every successful install/upgrade/import.

    private static readonly HashSet<string> _stars = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, int> _installs = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>0 = default (index order), 1 = stars, 2 = install count.</summary>
    private static int _storeSort;

    public static bool IsStarred(string id) => _stars.Contains(id);

    public static void ToggleStar(string id)
    {
        if (!_stars.Remove(id)) _stars.Add(id);
        Save();
    }

    public static int InstallCount(string id)
        => _installs.TryGetValue(id, out var n) ? n : 0;

    public static void IncInstall(string id)
    {
        _installs[id] = InstallCount(id) + 1;
        Save();
    }

    public static int StoreSort => _storeSort;

    public static void SetStoreSort(int mode)
    {
        if (_storeSort == mode) return;
        _storeSort = Math.Clamp(mode, 0, 2);
        Save();
    }

    // ---- fleet / central control ----
    // One machine has one device identity and at most one team membership.
    // The device id is generated once so a join request stays identifiable
    // across restarts; the token is issued by the (local) cloud on verify.
    public static string FleetDeviceId { get; private set; } = "";
    public static string FleetDeviceName { get; private set; } = "";
    public static string FleetTeamCode { get; private set; } = "";
    public static string FleetTeamName { get; private set; } = "";
    public static string FleetToken { get; private set; } = "";
    public static string FleetRequestId { get; private set; } = "";
    public static string FleetStatus { get; private set; } = "";

    /// <summary>Deployment endpoint — the ONLY place this address exists in the
    /// whole product. It is a compile-time const: there is no setter, no UI field,
    /// no settings.json key and no plugin override that can change it.</summary>
    public const string DefaultFleetServerUrl = "https://sevenep.newera2625.top";
    /// <summary>Read-only alias of the locked const. Kept so existing call sites
    /// keep compiling while the address itself can never be reassigned.</summary>
    public static string FleetServerUrl => DefaultFleetServerUrl;
    /// <summary>Last policy snapshot received from the cloud (JSON), applied at
    /// startup so restrictions survive a restart even before the first poll.</summary>
    public static string FleetPolicyJson { get; private set; } = "";
    public static void SetFleetPolicyJson(string json)
    {
        if (FleetPolicyJson == json) return;
        FleetPolicyJson = json; Save();
    }

    /// <summary>Master switch for the fleet client. Off by default: joining a
    /// team arms heartbeat, policy enforcement (process sweeps, feature locks)
    /// and remote desktop. While off the client sends nothing and executes
    /// nothing, even if a cached team join still exists on disk.</summary>
    public static bool FleetEnabled { get; private set; }
    /// <summary>Raised whenever the fleet master switch flips, so the shell can
    /// show/hide the fleet rail entry without a restart.</summary>
    public static event Action? FleetEnabledChanged;
    public static void SetFleetEnabled(bool on)
    {
        if (FleetEnabled == on) return;
        FleetEnabled = on; Save();
        FleetEnabledChanged?.Invoke();
    }

    /// <summary>Anti-kill self-guard. This is ONE setting shared by the local
    /// Settings page and the fleet console's "Enable anti-kill" switch: when a
    /// hard kill hits the client it comes straight back (headless `--guard`
    /// relaunch) instead of dropping into the crash-diagnostics recovery
    /// environment. Persisted here so a local toggle survives restart and the
    /// cloud can drive the exact same field via FleetPolicy. Off by default —
    /// arming a resurrection guard is an explicit decision.</summary>
    public static bool AntiKill { get; private set; }
    /// <summary>Raised when the anti-kill switch flips (local or remote), so an
    /// open Settings page can repaint its toggle without a restart.</summary>
    public static event Action<bool>? AntiKillChanged;
    public static void SetAntiKill(bool on)
    {
        if (AntiKill == on) return;
        AntiKill = on; Save();
        AntiKillChanged?.Invoke(on);
    }

    /// <summary>Pending leave request id. Leaving a team — whether via the
    /// fleet page or by turning the master switch off — needs the admin's
    /// verification code, so the request survives a restart until it is
    /// verified or rejected.</summary>
    public static string FleetLeaveRequestId { get; private set; } = "";
    public static void SetFleetLeaveRequestId(string id)
    {
        if (FleetLeaveRequestId == id) return;
        FleetLeaveRequestId = id ?? ""; Save();
    }

    public static string EnsureFleetDeviceId()
    {
        if (!string.IsNullOrEmpty(FleetDeviceId)) return FleetDeviceId;
        var id = Guid.NewGuid().ToString("N");
        SetFleetDeviceId(id);
        return id;
    }

    public static void SetFleetDeviceId(string id)
    {
        if (FleetDeviceId == id) return;
        FleetDeviceId = id; Save();
    }

    public static void SetFleetDeviceName(string name)
    {
        if (FleetDeviceName == name) return;
        FleetDeviceName = name; Save();
    }

    /// <summary>Stores the whole join state in one save, so a mid-flight crash
    /// cannot leave a code with no token or a token with no code.</summary>
    public static void SetFleetState(string code, string teamName, string token,
                                     string requestId, string status)
    {
        FleetTeamCode = code; FleetTeamName = teamName; FleetToken = token;
        FleetRequestId = requestId; FleetStatus = status; Save();
    }

    public static void ClearFleetState()
        => SetFleetState("", "", "", "", "");

    public static void SetWindowRect(string? rect)
    {
        if (WindowRect == rect) return;
        WindowRect = rect;
        Save();
    }

    // ---- behaviour-consent watchers (permission chain page) ----

    /// <summary>The five behaviour watchers are on by default; the permission
    /// chain page carries the switches and each one maps to a real Windows
    /// mechanism (ConsentStore / Run keys / TCP table / hosts+IFEO).</summary>
    public static bool PermCam { get; private set; } = true;
    public static bool PermMic { get; private set; } = true;
    public static bool PermAutoRun { get; private set; } = true;
    public static bool PermNetwork { get; private set; } = true;
    public static bool PermSystem { get; private set; } = true;
    /// <summary>Three tamper watchers added later: file-association hijack,
    /// browser homepage hijack, and new/modified scheduled tasks. Same consent
    /// flow as the original five.</summary>
    public static bool PermAssoc { get; private set; } = true;
    public static bool PermBrowser { get; private set; } = true;
    public static bool PermTasks { get; private set; } = true;

    public static void SetPermWatcher(string which, bool on)
    {
        switch (which)
        {
            case "cam": if (PermCam == on) return; PermCam = on; break;
            case "mic": if (PermMic == on) return; PermMic = on; break;
            case "autorun": if (PermAutoRun == on) return; PermAutoRun = on; break;
            case "network": if (PermNetwork == on) return; PermNetwork = on; break;
            case "system": if (PermSystem == on) return; PermSystem = on; break;
            case "assoc": if (PermAssoc == on) return; PermAssoc = on; break;
            case "browser": if (PermBrowser == on) return; PermBrowser = on; break;
            case "tasks": if (PermTasks == on) return; PermTasks = on; break;
            default: return;
        }
        Save();
    }

    /// <summary>
    /// "Start with Windows" via the per-user Run key. On by default: the console
    /// is meant to be there when the desktop arrives, and the switch in Settings
    /// turns it off for good once it has been touched.
    /// The registry is the source of truth: Task Manager can switch the entry
    /// off behind our back, so the value is mirrored back on every launch.
    /// </summary>
    public static bool AutoRun { get; private set; }

    /// <summary>True once the file carries an explicit AutoRun choice.</summary>
    private static bool _autoRunChosen;

    /// <summary>
    /// False until the OOBE flow finishes. Old settings files lack the field and
    /// read as false, so existing users see the welcome flow exactly once.
    /// </summary>
    public static bool OobeDone { get; private set; }

    /// <summary>Polling interval for the engine refresh timer. Chosen on the
    /// developer page, which is where the rest of the console wiring lives.</summary>
    public static PollRate Poll => PluginOverride("pollRate") is { Length: > 0 } p
                                   && Enum.TryParse<PollRate>(p, true, out var rate)
        ? rate
        : _poll;

    /// <summary>Replaces the reversible overlay contributed by modification
    /// plugins. Passing null (or an empty map) restores the user's own values
    /// immediately — no settings file is rewritten.</summary>
    public static void ApplyPluginOverrides(IReadOnlyDictionary<string, string>? overrides)
    {
        lock (PluginOverrides)
        {
            PluginOverrides.Clear();
            if (overrides is null) return;
            foreach (var kv in overrides)
                if (!string.IsNullOrEmpty(kv.Key)) PluginOverrides[kv.Key] = kv.Value;
        }
    }

    public static string? PluginOverride(string key)
    {
        lock (PluginOverrides)
            return PluginOverrides.TryGetValue(key, out var v) ? v : null;
    }

    /// <summary><see cref="Poll"/> as milliseconds, ready for the timer.</summary>
    public static int PollIntervalMs => Poll switch
    {
        PollRate.Fast => 1000,
        PollRate.Eco => 3000,
        _ => 1500,
    };

    // ===================== access control =====================
    // Everything below backs the "Management" section of Settings. Stored in
    // the same file on purpose: it is per-user local policy, and a separate
    // file would only add a second thing that can be half-written.

    /// <summary>PBKDF2-SHA256 digest of the password, base64. Null = no password.</summary>
    public static string? PasswordHash { get; private set; }

    /// <summary>Per-password random salt, base64.</summary>
    public static string? PasswordSalt { get; private set; }

    /// <summary>Work factor recorded with the digest, so raising it later does
    /// not invalidate passwords set with the old one.</summary>
    public static int PasswordIterations { get; private set; } = 210_000;

    /// <summary>
    /// Fingerprint of the bound USB key: volume serial, volume label and the
    /// token written to &lt;drive&gt;\.sevenkey. Null = no key bound.
    /// </summary>
    public static string? UsbTag { get; private set; }

    /// <summary>Human-readable name of the bound key, for the settings row.</summary>
    public static string? UsbLabel { get; private set; }

    /// <summary>Methods that satisfy the "user" level, as <c>AuthMethod</c> ints.</summary>
    public static IReadOnlyList<int> UserMethods { get; private set; } = Array.Empty<int>();

    /// <summary>Methods that satisfy the "administrator" level.</summary>
    public static IReadOnlyList<int> AdminMethods { get; private set; } = Array.Empty<int>();

    /// <summary>Required level per protected action, as <c>AuthLevel</c> ints.
    /// Missing action = <c>None</c>: access control is opt-in.</summary>
    public static IReadOnlyDictionary<string, int> Policy { get; private set; } =
        new Dictionary<string, int>();

    /// <summary>Failed verifications before a lockout. 0 = unlimited.</summary>
    public static int FailLimit { get; private set; } = 5;

    /// <summary>Lockout length in minutes once <see cref="FailLimit"/> is hit.</summary>
    public static int LockMinutes { get; private set; } = 5;

    /// <summary>Daily window in which the console stays disabled ("quiet
    /// hours"). Local time, "HH:mm".</summary>
    public static bool QuietEnabled { get; private set; }
    public static string QuietStart { get; private set; } = "22:00";
    public static string QuietEnd { get; private set; } = "07:00";

    /// <summary>True when the lockout turned the logon autostart on by itself —
    /// it then turns it back off on release instead of leaving it behind.</summary>
    public static bool LockAutoRun { get; private set; }

    /// <summary>True once a recovery drive has been created from this install.
    /// Remembered only so the settings row can say "ready" instead of "not
    /// created": the drive itself is not bound here, and any drive carrying the
    /// marker works.</summary>
    public static bool RecoveryMade { get; private set; }

    /// <summary>Cloud scan (Beta): watch common download folders and hold new
    /// executables until the SevenEngine cloud clears them. On by default —
    /// the whole point of the feature is that it protects without asking.</summary>
    public static bool CloudGuard { get; private set; } = true;

    public static void SetCloudGuard(bool on)
    {
        CloudGuard = on;
        Save();
    }

    /// <summary>
    /// The cloud engine itself. Off means nothing leaves the machine: the
    /// manual scan page refuses to run and the download guard stops locking
    /// files, instead of quietly uploading behind a switch that says "off".
    /// </summary>
    public static bool CloudEngine { get; private set; } = true;

    public static void SetCloudEngine(bool on)
    {
        CloudEngine = on;
        Save();
    }

    /// <summary>What a cloud scan is allowed to send. See <see cref="CloudScanMode"/>.</summary>
    public enum CloudScanMode
    {
        /// <summary>Hash lookup first, full upload only when the cloud has never seen it.</summary>
        Adaptive = 0,
        /// <summary>Hash only. A miss is answered as "unknown" instead of uploading.</summary>
        Quick = 1,
        /// <summary>Always upload the file; no hash lookup.</summary>
        Full = 2,
    }

    public static CloudScanMode ScanMode { get; private set; } = CloudScanMode.Adaptive;

    public static void SetScanMode(CloudScanMode mode)
    {
        ScanMode = mode;
        Save();
    }

    /// <summary>What happens to a file the cloud calls malicious.
    /// Ask shows the modal prompt; the others decide without interrupting.</summary>
    public enum MalwarePolicy
    {
        Ask = 0,
        Keep = 1,
        Delete = 2,
        Quarantine = 3,
    }

    public static MalwarePolicy Decision { get; private set; } = MalwarePolicy.Quarantine;

    public static void SetDecision(MalwarePolicy policy)
    {
        Decision = policy;
        Save();
    }

    /// <summary>Explorer right-click entry that scans the selected file and
    /// reports through the toast. On by default: it is the fastest way into the
    /// product, and it writes nothing outside HKCU.</summary>
    public static bool ContextScan { get; private set; } = true;

    public static void SetContextScan(bool on)
    {
        ContextScan = on;
        Save();
    }

    /// <summary>Removable-drive float: a card slides in when a USB volume is
    /// mounted. On by default — it is the visible entry to the whole feature;
    /// the auto-scan switch below decides what happens after the card appears.
    /// </summary>
    public static bool UsbFloat { get; private set; } = true;

    public static void SetUsbFloat(bool on)
    {
        UsbFloat = on;
        Save();
    }

    /// <summary>Runs the full-volume scan automatically as soon as a removable
    /// drive arrives. Off by default: a scan uploads PE files, and nobody asked
    /// for that merely by plugging in a stick.</summary>
    public static bool UsbAutoScan { get; private set; }

    public static void SetUsbAutoScan(bool on)
    {
        UsbAutoScan = on;
        Save();
    }

    /// <summary>
    /// The security switches of the settings page. The engine is their home,
    /// but the console keeps its own copy: these rows are policy for this
    /// machine, not a cache of somebody else's answer, and a settings page that
    /// empties out whenever the engine is away reads as "the options were
    /// removed" rather than "nobody is answering".
    /// <para>
    /// <paramref name="fallback"/> is the shipped default for a key that has
    /// never been touched — the list itself lives in SettingsMeta, which owns
    /// the labels and the defaults together.
    /// </para>
    /// </summary>
    /// <summary>Effective flag value. Order: modification-plugin flag overlay
    /// ("flags": { … } in modification.json, stored under "flag:<key>") first,
    /// then the user's stored value, then the shipped default. The overlay is
    /// deliberately allowed to override the user too — a plugin that promises
    /// "focus mode" must not be silently beaten by a stale toggle — but it
    /// lives only in memory and vanishes when the plugin is disabled.</summary>
    public static bool Flag(string key, bool fallback)
    {
        if (PluginOverride("flag:" + key) is { Length: > 0 } raw
            && bool.TryParse(raw, out var forced))
        {
            return forced;
        }
        return _flags.TryGetValue(key, out var value) ? value : fallback;
    }

    /// <summary>Suffix a modification plugin may append to every window/page
    /// title (e.g. " · 专注模式"). Empty when no plugin asks for one.</summary>
    public static string TitleSuffix => PluginOverride("titleSuffix") ?? "";

    /// <summary>Rail tags a modification plugin asks to hide ("hidePages").
    /// Protected tags (dash/about/store/plugins/dev and the tool pages) are
    /// filtered out by <see cref="MainWindow"/> — the manager, the store and
    /// the escape hatch must always stay reachable so a bad plugin can be
    /// uninstalled. The recovery environment is a separate process that never
    /// reads these overrides, which is exactly the point.</summary>
    public static string[] HiddenPages =>
        (PluginOverride("hidePages") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => TitleKeysLikeTag(t))
            .ToArray();

    private static bool TitleKeysLikeTag(string tag)
        => tag.Length > 0 && tag.All(c => char.IsLetterOrDigit(c) || c == '-');

    /// <summary>
    /// True while cloud scans are hash-only. Default off: the third-party
    /// engine's whole value is looking at files it has never seen, so refusing
    /// to upload is a trade the user has to make on purpose — and the switch
    /// that makes it (隐私保护) says what it costs.
    /// </summary>
    public static bool PrivacyOnly => Flag("privacy_enabled", false);

    public static void SetFlag(string key, bool value)
    {
        if (_flags.TryGetValue(key, out var current) && current == value) return;
        _flags[key] = value;
        Save();
        FlagChanged?.Invoke(key, value);
    }

    /// <summary>
    /// Raised after a switch is stored, whoever wrote it — the settings row, an
    /// engine payload, demo data. Pages that draw a row and a control whose
    /// meaning depends on that row listen here instead of guessing which click
    /// handler ran. May fire off the UI thread.
    /// </summary>
    public static event Action<string, bool>? FlagChanged;

    private static Dictionary<string, bool> _flags = new();

    /// <summary>
    /// Developer-only sample data. With no engine answering the console is
    /// empty on purpose; this switch fills the dashboard and the record tables
    /// with a fixed sample so the shell can be shown — or screenshotted —
    /// without a SevenEngine on the machine. Nothing is uploaded and no scan
    /// runs; the rows are labelled as demo wherever they surface.
    /// </summary>
    public static bool DemoData { get; private set; }

    public static void SetDemoData(bool on)
    {
        DemoData = on;
        Save();
    }

    public static void MarkRecoveryMade()
    {
        RecoveryMade = true;
        Save();
    }

    /// <summary>The key was taken off the drive again. The flag only exists so
    /// the settings row can tell "made, just not plugged in" from "never made",
    /// and a removed key leaves neither: without this the row would keep
    /// pointing at a stick that no longer opens anything.</summary>
    public static void ClearRecoveryMade()
    {
        if (!RecoveryMade) return;
        RecoveryMade = false;
        Save();
    }

    /// <summary>UTC deadline of "skip the rest of this quiet window". Set by an
    /// administrator unlocking the screen from inside the window, so a badly
    /// configured schedule cannot shut the console away with no way back.</summary>
    public static string? QuietSnoozeUtc { get; private set; }

    public static void SetQuietHours(bool enabled, string start, string end)
    {
        QuietEnabled = enabled;
        QuietStart = NormalizeClock(start);
        QuietEnd = NormalizeClock(end);
        // A fresh schedule invalidates an old snooze: otherwise a window edited
        // to start in five minutes could still be skipped by yesterday's pass.
        QuietSnoozeUtc = null;
        Save();
    }

    public static void SetLockAutoRun(bool on)
    {
        LockAutoRun = on;
        Save();
    }

    public static void SetQuietSnooze(string? isoUtc)
    {
        QuietSnoozeUtc = string.IsNullOrEmpty(isoUtc) ? null : isoUtc;
        Save();
    }

    /// <summary>Accepts "7:5" as well as "07:05"; anything unparsable keeps the
    /// current value instead of writing a time the timer can never match.</summary>
    private static string NormalizeClock(string value)
    {
        return TimeSpan.TryParse(value, out var t)
            ? $"{(int)t.TotalHours:00}:{t.Minutes:00}"
            : "00:00";
    }

    /// <summary>ISO-8601 UTC deadline of an armed lockout, or null. Persisted so
    /// a killed process (or a whole logoff) cannot outrun the countdown: the
    /// next launch re-arms the screen for whatever time is still left.</summary>
    public static string? LockUntilUtc { get; private set; }

    public static void SetLockUntilUtc(string? value)
    {
        LockUntilUtc = value;
        // Mirror into the independent registry vault so deleting or rolling back
        // settings.json cannot drop an armed lockout.
        LockStateVault.Write(value);
        Save();
    }

    public static void SetPasswordRecord(string? hash, string? salt, int iterations)
    {
        PasswordHash = hash;
        PasswordSalt = salt;
        PasswordIterations = iterations;
        Save();
    }

    public static void SetUsbKey(string? tag, string? label)
    {
        UsbTag = tag;
        UsbLabel = label;
        Save();
    }

    /// <summary><paramref name="level"/>: 1 = user, 2 = administrator.</summary>
    public static void SetMethods(int level, IReadOnlyList<int> methods)
    {
        if (level == 1) UserMethods = methods.ToArray();
        else if (level == 2) AdminMethods = methods.ToArray();
        Save();
    }

    public static void SetPolicy(string action, int level)
    {
        var map = new Dictionary<string, int>(Policy) { [action] = level };
        Policy = map;
        Save();
    }

    public static void SetLimits(int failLimit, int lockMinutes)
    {
        FailLimit = Math.Max(0, failLimit);
        // < 0 is the permanent arming; everything else is clamped at zero.
        LockMinutes = lockMinutes < 0 ? LockMinutesForever : Math.Max(0, lockMinutes);
        Save();
    }

    /// <summary>The stored value that means "disabled until a recovery drive
    /// unlocks it", as opposed to 0 — "never lock at all".</summary>
    public const int LockMinutesForever = -1;

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "SevenEndpoint", "settings.json");

    public static void Load()
    {
        try
        {
            var path = FilePath;
            if (!File.Exists(path)) return;

            var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path));
            if (data is null) return;

            // Only a language the picker still offers: the list can lose an id,
            // and restoring a retired one would leave the row pointing at
            // nothing while the UI quietly ran in English.
            if (Localization.IsKnownLanguage(data.Language)) LanguageId = data.Language!;
            if (Enum.IsDefined(typeof(ThemeMode), data.Theme)) Theme = (ThemeMode)data.Theme;
            if (!string.IsNullOrEmpty(data.Accent)) _accent = AccentPalette.Normalize(data.Accent);
            if (data.AccentPinned == true) _accentPinned = true;
            if (data.AccentRainbow == true) AccentRainbow = true;
            if (data.AccentFollowSystem == true) AccentFollowSystem = true;
            // Its own switch since it stopped riding on ShowDevOptions; a file
            // written before the field existed simply has it off.
            if (data.RainbowDev == true) RainbowDev = true;
            if (data.RainbowSpeed is int rainbowSpeed)
            {
                RainbowSpeed = Math.Clamp(rainbowSpeed, RainbowSpeedMin, RainbowSpeedMax);
            }
            if (Enum.IsDefined(typeof(UpdateChannel), data.Channel)) Channel = (UpdateChannel)data.Channel;
            if (Enum.IsDefined(typeof(BackdropKind), data.Backdrop)) Backdrop = (BackdropKind)data.Backdrop;
            if (data.CaveVisible == true) CaveVisible = true;
            // Only accept a region we still recognise: the list can shrink or a
            // code can be retired, and an unknown code would leave the console
            // unable to name the place it thinks it is running in.
            if (Regions.IsKnown(data.Region)) Region = data.Region!;
            if (data.RiskAccepted == true) RiskAccepted = true;
            if (data.OobeDone == true) OobeDone = true;
            if (data.DebugMode == true) DebugMode = true;
            // Absent in files written before the field existed: inherit the
            // debug switch, which is what used to gate those rows.
            ShowDevOptions = data.ShowDevOptions ?? DebugMode;
            if (data.SingleInstance == false) SingleInstance = false;
            if (data.Diagnostics == false) Diagnostics = false;
            if (!string.IsNullOrEmpty(data.WindowRect)) WindowRect = data.WindowRect;
            WindowMaximized = data.WindowMaximized ?? false;
            NavCollapsed = data.NavCollapsed == true;
            ShowAiPlugins = data.ShowAiPlugins == true;
            FleetDeviceId = data.FleetDeviceId ?? "";
            FleetDeviceName = data.FleetDeviceName ?? "";
            FleetTeamCode = data.FleetTeamCode ?? "";
            FleetTeamName = data.FleetTeamName ?? "";
            FleetToken = data.FleetToken ?? "";
            FleetRequestId = data.FleetRequestId ?? "";
            FleetStatus = data.FleetStatus ?? "";
            FleetPolicyJson = data.FleetPolicyJson ?? "";
            FleetEnabled = data.FleetEnabled ?? false;
            AntiKill = data.AntiKill ?? false;
            FleetLeaveRequestId = data.FleetLeaveRequestId ?? "";
            if (data.Stars is not null)
                foreach (var s in data.Stars) _stars.Add(s);
            if (data.InstallCounts is not null)
                foreach (var kv in data.InstallCounts) _installs[kv.Key] = kv.Value;
            if (data.StoreSort is int sort) _storeSort = Math.Clamp(sort, 0, 2);
            if (data.PermCamS.HasValue) PermCam = data.PermCamS.Value;
            if (data.PermMicS.HasValue) PermMic = data.PermMicS.Value;
            if (data.PermAutoRunS.HasValue) PermAutoRun = data.PermAutoRunS.Value;
            if (data.PermNetworkS.HasValue) PermNetwork = data.PermNetworkS.Value;
            if (data.PermSystemS.HasValue) PermSystem = data.PermSystemS.Value;
            if (data.PermAssocS.HasValue) PermAssoc = data.PermAssocS.Value;
            if (data.PermBrowserS.HasValue) PermBrowser = data.PermBrowserS.Value;
            if (data.PermTasksS.HasValue) PermTasks = data.PermTasksS.Value;
            if (data.AutoRun.HasValue)
            {
                AutoRun = data.AutoRun.Value;
                _autoRunChosen = true;
            }
            // Nullable on purpose: a file written before the field existed
            // deserialises it as 0, which would silently downgrade the default
            // Normal (1) to Fast (0) for every existing install.
            if (data.Poll.HasValue && Enum.IsDefined(typeof(PollRate), data.Poll.Value))
            {
                _poll = (PollRate)data.Poll.Value;
            }

            // ---- access control ----
            PasswordHash = data.PwdHash;
            PasswordSalt = data.PwdSalt;
            if (data.PwdIterations is int iter && iter > 0) PasswordIterations = iter;
            UsbTag = data.UsbTag;
            UsbLabel = data.UsbLabel;
            UserMethods = CleanMethods(data.UserMethods);
            AdminMethods = CleanMethods(data.AdminMethods);
            if (data.Policy is not null)
            {
                // Only keep actions the build still knows: a retired action must
                // not resurrect itself as a stray entry in the policy map.
                // Level 1 (the retired "user" level) is promoted to administrator:
                // dropping it to None would silently remove protection the owner
                // asked for.
                Policy = data.Policy
                    .Where(kv => kv.Value is >= 0 and <= 2)
                    .ToDictionary(kv => kv.Key, kv => kv.Value == 1 ? 2 : kv.Value);
            }

            // The "user" level is gone: one console, one administrator. Anything
            // a previous build stored there is folded into the admin set instead
            // of being thrown away, so upgrading never weakens the setup.
            if (UserMethods.Count > 0)
            {
                AdminMethods = AdminMethods
                    .Concat(UserMethods)
                    .Distinct()
                    .OrderBy(v => v)
                    .ToArray();
                UserMethods = Array.Empty<int>();
            }

            if (data.FailLimit is int fl && fl >= 0) FailLimit = fl;
            // -1 is "permanently disabled", not a negative mistake: it survives
            // the round trip, while 0 still means "never lock" for files written
            // by older builds.
            if (data.LockMinutes is int lm && lm >= -1) LockMinutes = lm;
            // The stricter of settings.json and the registry vault wins, so
            // tampering with either store alone cannot lift a lockout.
            LockUntilUtc = LockStateVault.Merge(
                string.IsNullOrEmpty(data.LockUntilUtc) ? null : data.LockUntilUtc);

            QuietEnabled = data.QuietEnabled == true;
            if (!string.IsNullOrEmpty(data.QuietStart)) QuietStart = NormalizeClock(data.QuietStart!);
            if (!string.IsNullOrEmpty(data.QuietEnd)) QuietEnd = NormalizeClock(data.QuietEnd!);
            QuietSnoozeUtc = string.IsNullOrEmpty(data.QuietSnoozeUtc) ? null : data.QuietSnoozeUtc;
            LockAutoRun = data.LockAutoRun == true;
            RecoveryMade = data.RecoveryMade == true;
            // Cloud guard: files written before the field existed default it to
            // null, which must NOT flip the built-in "on" to off — the feature
            // ships enabled and only an explicit user choice disables it.
            if (data.CloudGuard == false) CloudGuard = false;
            if (data.MalwareDecision is int md && Enum.IsDefined(typeof(MalwarePolicy), md))
            {
                Decision = (MalwarePolicy)md;
            }
            // Same rule as the guard: only an explicit "false" removes the
            // Explorer entry, so settings files written before it existed keep it.
            if (data.ContextScan == false) ContextScan = false;
            // Same rule as the guard: only an explicit "false" turns the engine
            // off, so files written before the field existed keep it on.
            if (data.CloudEngine == false) CloudEngine = false;
            if (data.ScanMode is int sm && Enum.IsDefined(typeof(CloudScanMode), sm))
            {
                ScanMode = (CloudScanMode)sm;
            }

            if (data.DemoData == true) DemoData = true;
            if (data.Flags is not null) _flags = new Dictionary<string, bool>(data.Flags);

            // The registry wins: the entry may have been removed in Task Manager
            // while the console was not running.
            // Defaults survive a settings file written before these existed:
            // only an explicit false turns the float off.
            if (data.UsbFloat == false) UsbFloat = false;
            if (data.UsbAutoScan == true) UsbAutoScan = true;

            AutoRun = Autorun.IsEnabled;
        }
        catch
        {
            // a corrupt or unreadable settings file must never stop the shell
        }
    }

    public static void SetLanguage(string id)
    {
        LanguageId = id;
        Save();
    }

    /// <summary>The effective UI language: a modification plugin's
    /// "settings": { "language": "…" } outranks the user's stored choice while
    /// it is enabled. Only ids Localization actually registers resolve — an
    /// unknown one falls through to the stored value instead of blanking the
    /// shell.</summary>
    public static string EffectiveLanguageId =>
        PluginOverride("language") is { Length: > 0 } id && Localization.IsKnownLanguage(id)
            ? id
            : LanguageId;

    public static void SetTheme(ThemeMode mode)
    {
        Theme = mode;
        Save();
    }

    public static void SetAccent(string value)
    {
        _accent = AccentPalette.Normalize(value);
        // A manual pick outranks plugin accent overrides from now on.
        _accentPinned = true;
        Save();
    }

    public static void SetAccentFollowSystem(bool on)
    {
        if (AccentFollowSystem == on) return;
        AccentFollowSystem = on;
        Save();
    }

    /// <summary>
    /// Developer-mode toy: let the accent walk the colour wheel instead of
    /// sitting on one swatch. Persisted so a restart keeps the effect.
    /// </summary>
    public static bool AccentRainbow { get; private set; }

    /// <summary>
    /// Its own switch on the developer page: whether the rainbow rows exist in
    /// Settings and whether the effect may run. This used to hang off
    /// <see cref="ShowDevOptions"/>, which meant putting unrelated developer
    /// rows away also killed the colours with nothing on screen explaining it.
    /// Off by default, and independent of <see cref="DebugMode"/>.
    /// </summary>
    public static bool RainbowDev { get; private set; }

    public static void SetRainbowDev(bool on)
    {
        if (RainbowDev == on) return;
        RainbowDev = on;
        Save();
    }

    /// <summary>Rainbow speed, <see cref="RainbowSpeedMin"/> … <see cref="RainbowSpeedMax"/>.
    /// One full wheel turn takes 60/speed seconds, so the extremes are a minute
    /// and three seconds.</summary>
    public static int RainbowSpeed { get; private set; } = 4;

    /// <summary>Slider bounds, shared by the clamp and the control so the two
    /// cannot drift apart.</summary>
    public const int RainbowSpeedMin = 1;
    public const int RainbowSpeedMax = 20;

    public static void SetAccentRainbow(bool on)
    {
        if (AccentRainbow == on) return;
        AccentRainbow = on;
        Save();
    }

    public static void SetRainbowSpeed(int speed)
    {
        speed = Math.Clamp(speed, RainbowSpeedMin, RainbowSpeedMax);
        if (RainbowSpeed == speed) return;
        RainbowSpeed = speed;
        Save();
    }

    public static void SetUpdateChannel(UpdateChannel channel)
    {
        Channel = channel;
        Save();
    }

    public static void SetBackdrop(BackdropKind kind)
    {
        Backdrop = kind;
        Save();
    }

    public static void SetCaveVisible(bool visible)
    {
        CaveVisible = visible;
        Save();
    }

    /// <summary>
    /// Sets the region. A change also clears <see cref="RiskAccepted"/>: an
    /// acknowledgement belongs to the region it was given for, so moving to
    /// another restricted region has to ask again instead of carrying the old
    /// tick over.
    /// </summary>
    public static void SetRegion(string id)
    {
        if (!Regions.IsKnown(id)) return;
        if (!string.Equals(Region, id, StringComparison.OrdinalIgnoreCase))
        {
            RiskAccepted = false;
        }
        Region = id;
        Save();
    }

    public static void SetRiskAccepted(bool accepted)
    {
        RiskAccepted = accepted;
        Save();
    }

    public static void SetOobeDone()
    {
        OobeDone = true;
        Save();
    }

    public static void SetDebugMode(bool on)
    {
        DebugMode = on;
        Save();
    }

    public static void SetSingleInstance(bool on)
    {
        SingleInstance = on;
        Save();
    }

    public static void SetDiagnostics(bool on)
    {
        Diagnostics = on;
        Save();
    }

    /// <summary>
    /// Switches the Run entry on or off. Returns false when the registry refused
    /// the write, so the caller can snap the switch back instead of lying about
    /// the startup state.
    /// </summary>
    public static bool SetAutoRun(bool on)
    {
        var ok = on ? Autorun.Enable() : Autorun.Disable();
        AutoRun = on && ok;
        Save();
        return ok;
    }

    /// <summary>
    /// Applies the "start with Windows" default: on, until the user has made the
    /// choice themselves. Writes the Run key and then remembers the choice, so a
    /// later switch-off in Settings is never overridden again.
    /// </summary>
    public static void ApplyAutoRunDefault()
    {
        if (_autoRunChosen)
        {
            return;
        }

        if (!Autorun.IsEnabled)
        {
            Autorun.Enable();
        }

        AutoRun = Autorun.IsEnabled;
        _autoRunChosen = true;
        Save();
    }

    /// <summary>Mirrors the registry into the in-memory flag (called on launch).</summary>
    public static void SyncAutoRunFromRegistry()
    {
        AutoRun = Autorun.IsEnabled;
    }

    public static void ResetOobe()
    {
        OobeDone = false;
        Save();
    }

    /// <summary>
    /// Factory reset. Restores every locally-stored setting to the value its
    /// field declares at startup, backs up the previous settings file, then
    /// clears the OOBE flag so the welcome wizard runs on the next launch.
    /// Protection state that lives on the endpoint service is not touched —
    /// this only resets what this process owns in settings.json.
    /// </summary>
    public static void FactoryReset()
    {
        // Keep a recoverable copy before anything is overwritten.
        try
        {
            var path = FilePath;
            if (File.Exists(path))
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir!);
                var backup = path + ".bak-oobe-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(path, backup, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("settings: factory-reset backup failed — " + ex.Message);
        }

        // ---- shell preferences ----
        LanguageId = Localization.DefaultId;
        _theme = ThemeMode.Follow;
        _accent = DefaultAccent;
        _accentPinned = false;
        AccentFollowSystem = false;
        AccentRainbow = false;
        RainbowDev = false;
        RainbowSpeed = 4;
        Channel = UpdateChannel.Ga;
        _backdrop = BackdropKind.Mica;
        CaveVisible = false;
        Region = "";
        RiskAccepted = false;
        DebugMode = false;
        ShowDevOptions = false;
        SingleInstance = true;
        Diagnostics = true;
        WindowRect = null;
        WindowMaximized = false;
        NavCollapsed = false;
        ShowAiPlugins = false;
        _poll = PollRate.Normal;
        _storeSort = 0;
        _stars.Clear();
        _installs.Clear();
        PluginOverrides.Clear();

        // ---- fleet / central control ----
        FleetDeviceId = "";
        FleetDeviceName = "";
        FleetTeamCode = "";
        FleetTeamName = "";
        FleetToken = "";
        FleetRequestId = "";
        FleetStatus = "";
        FleetPolicyJson = "";
        FleetLeaveRequestId = "";
        FleetEnabled = false;
        AntiKill = false;

        // ---- permissions (opt-in by default) ----
        PermCam = true;
        PermMic = true;
        PermAutoRun = true;
        PermNetwork = true;
        PermSystem = true;
        PermAssoc = true;
        PermBrowser = true;
        PermTasks = true;
        AutoRun = Autorun.IsEnabled;
        _autoRunChosen = false;
        UsbFloat = true;
        UsbAutoScan = false;

        // ---- access control ----
        PasswordHash = null;
        PasswordSalt = null;
        PasswordIterations = 210_000;
        UsbTag = null;
        UsbLabel = null;
        UserMethods = Array.Empty<int>();
        AdminMethods = Array.Empty<int>();
        Policy = new Dictionary<string, int>();
        FailLimit = 5;
        LockMinutes = 5;
        LockUntilUtc = null;
        QuietEnabled = false;
        QuietStart = "22:00";
        QuietEnd = "07:00";
        QuietSnoozeUtc = null;
        LockAutoRun = false;
        RecoveryMade = false;

        // ---- scanning / cloud ----
        CloudGuard = true;
        CloudEngine = true;
        ScanMode = CloudScanMode.Adaptive;
        Decision = MalwarePolicy.Quarantine;
        ContextScan = true;
        DemoData = false;
        _flags = new Dictionary<string, bool>();

        // The wizard must run on the NEXT launch, not this one. Leaving the
        // flag false is enough: Load() only ever turns it back on when a file
        // explicitly says true, and SetOobeDone() is called when the wizard is
        // actually finished.
        OobeDone = false;

        // Persist the clean slate now so a close-time Save() cannot resurrect
        // any of the values we just cleared.
        Save();
    }

    public static void SetPoll(PollRate rate)
    {
        _poll = rate;
        Save();
    }

    /// <summary>
    /// Drops values a previous build may have written that this one no longer
    /// understands, so the checkboxes in the method dialog always line up with
    /// something real.
    /// </summary>
    private static IReadOnlyList<int> CleanMethods(List<int>? raw)
    {
        if (raw is null) return Array.Empty<int>();
        return raw.Where(v => v is >= 0 and <= 2).Distinct().OrderBy(v => v).ToArray();
    }

    private static readonly object SaveGate = new();

    private static void Save()
    {
        lock (SaveGate)
        {
        string? tmp = null;
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir!);
            var json = JsonSerializer.Serialize(new Data
            {
                Language = LanguageId,
                Theme = (int)Theme,
                Accent = _accent,
                AccentPinned = _accentPinned,
                AccentFollowSystem = AccentFollowSystem,
                AccentRainbow = AccentRainbow,
                RainbowDev = RainbowDev,
                RainbowSpeed = RainbowSpeed,
                Channel = (int)Channel,
                Backdrop = (int)Backdrop,
                CaveVisible = CaveVisible,
                Region = Region,
                RiskAccepted = RiskAccepted,
                OobeDone = OobeDone,
                DebugMode = DebugMode,
                ShowDevOptions = ShowDevOptions,
                SingleInstance = SingleInstance,
                Diagnostics = Diagnostics,
                WindowRect = WindowRect,
                WindowMaximized = WindowMaximized,
                NavCollapsed = NavCollapsed,
                ShowAiPlugins = ShowAiPlugins,
                FleetDeviceId = FleetDeviceId,
                FleetDeviceName = FleetDeviceName,
                FleetTeamCode = FleetTeamCode,
                FleetTeamName = FleetTeamName,
                FleetToken = FleetToken,
                FleetRequestId = FleetRequestId,
                FleetStatus = FleetStatus,
                FleetPolicyJson = FleetPolicyJson,
                FleetEnabled = FleetEnabled,
                AntiKill = AntiKill,
                FleetLeaveRequestId = FleetLeaveRequestId,
                Stars = _stars.ToList(),
                InstallCounts = new Dictionary<string, int>(_installs),
                StoreSort = _storeSort,
                PermCamS = PermCam,
                PermMicS = PermMic,
                PermAutoRunS = PermAutoRun,
                PermNetworkS = PermNetwork,
                PermSystemS = PermSystem,
                PermAssocS = PermAssoc,
                PermBrowserS = PermBrowser,
                PermTasksS = PermTasks,
                UsbFloat = UsbFloat,
                UsbAutoScan = UsbAutoScan,
                AutoRun = AutoRun,
                Poll = (int)_poll,
                PwdHash = PasswordHash,
                PwdSalt = PasswordSalt,
                PwdIterations = PasswordIterations,
                UsbTag = UsbTag,
                UsbLabel = UsbLabel,
                UserMethods = UserMethods.ToList(),
                AdminMethods = AdminMethods.ToList(),
                Policy = new Dictionary<string, int>(Policy),
                FailLimit = FailLimit,
                LockMinutes = LockMinutes,
                LockUntilUtc = LockUntilUtc,
                QuietEnabled = QuietEnabled,
                QuietStart = QuietStart,
                QuietEnd = QuietEnd,
                QuietSnoozeUtc = QuietSnoozeUtc,
                LockAutoRun = LockAutoRun,
                RecoveryMade = RecoveryMade,
                CloudGuard = CloudGuard,
                ContextScan = ContextScan,
                MalwareDecision = (int)Decision,
                CloudEngine = CloudEngine,
                ScanMode = (int)ScanMode,
                DemoData = DemoData,
                Flags = new Dictionary<string, bool>(_flags),
            });
            tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            App.DevLog("settings: save failed — " + ex.Message);
            // A failed write/move would otherwise strand one GUID-named temp
            // file per save in the settings directory. Best-effort cleanup;
            // the next save still rewrites the real file atomically.
            if (tmp is not null)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* scratch only */ }
            }
        }
        }
    }

    private sealed class Data
    {
        public string? Language { get; set; }
        public int Theme { get; set; }
        public string? Accent { get; set; }
        public bool? AccentPinned { get; set; }
        public bool? AccentFollowSystem { get; set; }
        public bool? AccentRainbow { get; set; }
        public bool? RainbowDev { get; set; }
        public int? RainbowSpeed { get; set; }
        public int Channel { get; set; }
        public int Backdrop { get; set; }
        public bool? CaveVisible { get; set; }
        public string? Region { get; set; }
        public bool? RiskAccepted { get; set; }
        public bool? OobeDone { get; set; }
        public bool? DebugMode { get; set; }
        public bool? ShowDevOptions { get; set; }
        public bool? SingleInstance { get; set; }
        public bool? Diagnostics { get; set; }
        public string? WindowRect { get; set; }
        public bool? WindowMaximized { get; set; }
        public bool? NavCollapsed { get; set; }
        public bool? ShowAiPlugins { get; set; }
        public string? FleetDeviceId { get; set; }
        public string? FleetDeviceName { get; set; }
        public string? FleetTeamCode { get; set; }
        public string? FleetTeamName { get; set; }
        public string? FleetToken { get; set; }
        public string? FleetRequestId { get; set; }
        public string? FleetStatus { get; set; }
        public string? FleetPolicyJson { get; set; }
        public bool? FleetEnabled { get; set; }
        public bool? AntiKill { get; set; }
        public string? FleetLeaveRequestId { get; set; }
        public List<string>? Stars { get; set; }
        public Dictionary<string, int>? InstallCounts { get; set; }
        public int? StoreSort { get; set; }
        public bool? PermCamS { get; set; }
        public bool? PermMicS { get; set; }
        public bool? PermAutoRunS { get; set; }
        public bool? PermNetworkS { get; set; }
        public bool? PermSystemS { get; set; }
        public bool? PermAssocS { get; set; }
        public bool? PermBrowserS { get; set; }
        public bool? PermTasksS { get; set; }
        public bool? UsbFloat { get; set; }
        public bool? UsbAutoScan { get; set; }
        public bool? AutoRun { get; set; }
        public int? Poll { get; set; }

        // access control
        public string? PwdHash { get; set; }
        public string? PwdSalt { get; set; }
        public int? PwdIterations { get; set; }
        public string? UsbTag { get; set; }
        public string? UsbLabel { get; set; }
        public List<int>? UserMethods { get; set; }
        public List<int>? AdminMethods { get; set; }
        public Dictionary<string, int>? Policy { get; set; }
        public int? FailLimit { get; set; }
        public int? LockMinutes { get; set; }
        public string? LockUntilUtc { get; set; }

        // quiet hours
        public bool? QuietEnabled { get; set; }
        public string? QuietStart { get; set; }
        public string? QuietEnd { get; set; }
        public string? QuietSnoozeUtc { get; set; }
        public bool? LockAutoRun { get; set; }
        public bool? RecoveryMade { get; set; }
        public bool? CloudGuard { get; set; }
        public int? MalwareDecision { get; set; }
        public bool? ContextScan { get; set; }
        public bool? CloudEngine { get; set; }
        public int? ScanMode { get; set; }
        public bool? DemoData { get; set; }

        public Dictionary<string, bool>? Flags { get; set; }
    }
}
