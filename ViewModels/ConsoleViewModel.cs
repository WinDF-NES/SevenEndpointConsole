using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Models;
using SevenEndpoint.Console.Services;

namespace SevenEndpoint.Console.ViewModels;

/// <summary>Four honest states for the console's engine connection. The
/// dashboard used to paint "Active" the moment the window opened, before any
/// engine had answered. Waiting and unconnected are different facts.</summary>
public enum EnginePhase
{
    Waiting,       // discovery has not answered yet — white clock
    Connected,     // engine answers — green when protection is on
    Disconnected,  // discovery finished without an engine — yellow warning
    Abnormal,      // engine answers but the payload says the environment is broken — red warning
}

/// <summary>
/// Console state holder: polls /api/state every 1.5s (like the web client).
/// There is no fallback data any more — when the engine is unreachable the
/// lists go empty and the dashboard says so, instead of showing numbers that
/// no process on this machine ever produced.
/// </summary>
public sealed class ConsoleViewModel : INotifyPropertyChanged
{
    private const int NotificationsLimit = 200;
    // The two dashboard lists get different limits because their rows are not
    // the same height: a notification is three lines with a 30px glyph, an
    // interception is a single line (~38px).
    //
    // Five, not six. Measured on the rendered page the notification rows are
    // 93-100px, not the ~79 the earlier estimate assumed: some bodies wrap to a
    // second line. Six of them need ~576px against a ~536px viewport, so the
    // sixth row was always half outside the card. Five come to ~480 and the
    // right-hand card is still the taller of the two, so the pair stays level
    // without a scrollbar and without a row being cut.
    private const int RecentNotiLimit = 5;
    private const int RecentInterceptionLimit = 12;
    private const int InterceptionsLimit = 100;
    private const int LogsLimit = 300;
    /// <summary>The engine keeps 300 ETA events in its ring buffer; the page
    /// shows the same number, newest first.</summary>
    private const int EventsLimit = 300;

    private readonly EndpointClient _client = new();
    private string _settingsSignature = "";
    private string _notificationsSignature = "";
    private string _interceptionsSignature = "";
    private string _chainsSignature = "";
    private string _eventsSignature = "";
    private string _logsText = "";
    private string _interceptionCountText = "0";
    private string _uptimeText = "-";
    /// <summary>SevenAgent ETA counters, shown on the events page header.</summary>
    private string _releasedCountText = "0";
    private string _blockedCountText = "0";
    private bool _isConnected;
    private EnginePhase _phase = EnginePhase.Waiting;
    private EnginePhase? _simulatedPhase;
    /// <summary>True while the lists on screen came from <see cref="DemoData"/>
    /// rather than an engine, so turning the switch off can clear them even
    /// though <see cref="IsConnected"/> was never true.</summary>
    private bool _demoApplied;
    private string _scanModel = "seven-v3-flash";
    private string _apiBaseUrl = "http://127.0.0.1:8787";

    public ConsoleViewModel()
    {
        // Live string table: Localization.Changed makes it raise a blanket
        // PropertyChanged, which repaints every {Binding Strings.*} in the tree.
        Localization.Changed += (s, e) =>
        {
            RaiseProtectionChanged();
            // The security rows translate too. Rebuilding them rather than
            // relabelling in place keeps every listener (settings page, OOBE
            // protection step) on the same one code path.
            SeedFlagRows();
        };

        // The two dashboard status cards read the machine's own switches, so a
        // flip on the settings page has to repaint them without waiting for the
        // next poll. The VM lives as long as the shell, so this subscription is
        // once-per-process, not once-per-navigation.
        AppSettings.FlagChanged += OnFlagChanged;

        // Plugin-side services (auto-clean, the Bridge, plugin notify actions)
        // push into PluginNotifier from arbitrary threads; the feed merge must
        // run on the UI thread, so the push event is marshalled here once.
        var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Services.PluginNotifier.Changed += () => queue.TryEnqueue(() => ApplyNotifications(null));

        SeedFlagRows();
    }

    private void OnFlagChanged(string key, bool value)
    {
        if (key is not ("realtime_protect" or "file_protect")) return;
        RaiseProtectionChanged();
    }

    /// <summary>Every binding that derives from the engine state or the master
    /// switches. One list, not three: a new status-derived brush must only be
    /// added here, or one of the three raise sites silently misses it.</summary>
    private void RaiseProtectionChanged()
    {
        OnPropertyChanged(nameof(ProtectionStatus));
        OnPropertyChanged(nameof(ProtectionBrush));
        OnPropertyChanged(nameof(ProtectionSoftBrush));
        OnPropertyChanged(nameof(FileProtectStatus));
        OnPropertyChanged(nameof(FileProtectBrush));
        OnPropertyChanged(nameof(FileProtectSoftBrush));
        OnPropertyChanged(nameof(InterceptionBrush));
        OnPropertyChanged(nameof(IsFullyProtected));
        OnPropertyChanged(nameof(ProtectionRingValue));
        OnPropertyChanged(nameof(ProtectionScoreText));
        OnPropertyChanged(nameof(ProtectionHeadline));
        OnPropertyChanged(nameof(ProtectionSubline));
        OnPropertyChanged(nameof(EnginePhase));
        OnPropertyChanged(nameof(ProtectionGlyph));
        OnPropertyChanged(nameof(ProtectionIconKey));
        OnPropertyChanged(nameof(FileProtectIconKey));
        OnPropertyChanged(nameof(ProtectionGlyphFont));
    }

    /// <summary>
    /// Draws the whole security-switch list, engine or no engine. The values
    /// come from <see cref="AppSettings.Flag"/>, so a switch keeps what it was
    /// last set to even while the engine is unreachable — which is the whole
    /// point: these rows used to be built from the /api/state payload alone and
    /// therefore vanished without a trace the moment the engine stopped
    /// answering.
    /// </summary>
    private void SeedFlagRows()
    {
        SettingRows.Clear();
        foreach (var meta in SettingsMeta.Flags)
        {
            // Folded flags still exist in settings, they just have no row: the
            // switch that owns them (the cloud engine) is drawn by the page.
            if (SettingsMeta.IsFolded(meta.Key)) continue;

            SettingRows.Add(new SettingRow(
                meta.Key,
                Localization.T(meta.LabelKey),
                Localization.T(meta.DescKey),
                AppSettings.Flag(meta.Key, meta.Default),
                meta.Forced,
                meta.Group));
        }
    }

    /// <summary>Localized strings for XAML. Shared instance, never re-created.</summary>
    public StringsViewModel Strings => StringsViewModel.Instance;

    // ---- bound collections -------------------------------------------------

    public System.Collections.ObjectModel.ObservableCollection<NotificationRow> Notifications { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<NotificationRow> RecentNotifications { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<InterceptionRow> Interceptions { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<InterceptionRow> RecentInterceptions { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<ChainRow> Chains { get; } = new();

    /// <summary>SevenAgent ETA events, newest first.</summary>
    public System.Collections.ObjectModel.ObservableCollection<AgentEventRow> Events { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<SettingRow> SettingRows { get; } = new();

    // ---- scalars -----------------------------------------------------------

    public string LogsText
    {
        get => _logsText.Length == 0 ? Localization.T("Detail_Loading") : _logsText;
        private set => Set(ref _logsText, value);
    }

    public string InterceptionCountText
    {
        get => _interceptionCountText;
        private set
        {
            if (Set(ref _interceptionCountText, value))
            {
                OnPropertyChanged(nameof(InterceptionBrush));
            }
        }
    }

    public string UptimeText
    {
        get => _uptimeText;
        private set => Set(ref _uptimeText, value);
    }

    /// <summary>ETA events that were observed and released.</summary>
    public string ReleasedCountText
    {
        get => _releasedCountText;
        private set => Set(ref _releasedCountText, value);
    }

    /// <summary>ETA events that produced an actual block.</summary>
    public string BlockedCountText
    {
        get => _blockedCountText;
        private set => Set(ref _blockedCountText, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
        if (!Set(ref _isConnected, value)) return;
        RaiseProtectionChanged();
    }
    }

    // The two dashboard status cards. Three honest states each, never a hard-
    // coded "Active":
    //   engine unreachable      -> "Engine not connected" (neutral grey)
    //   engine up, switch off   -> "Paused"               (amber)
    //   engine up, switch on    -> "Active"               (green)
    // Red is reserved for something the engine actually caught. An offline
    // engine is a fact, not a threat: painting it red turned the whole home
    // screen into a false alarm the user sees on every launch.
    //
    // "防护状态" tracks the master realtime switch, "实时文件防护" the file
    // shield; both are the machine's own stored policy (AppSettings), so they
    // read correctly even while no engine is answering — in which case the
    // card says exactly that instead of pretending.

    /// <summary>"Enabled" is only true while the engine actually answers: the
    /// dashboard used to claim protection from fabricated data.</summary>
    public EnginePhase EnginePhase => _simulatedPhase ?? _phase;
    public string ProtectionStatus => StatusText(EnginePhase, AppSettings.Flag("realtime_protect", true));
    public string FileProtectStatus => StatusText(EnginePhase, AppSettings.Flag("file_protect", true));

    public Brush ProtectionBrush => StatusBrush(EnginePhase, AppSettings.Flag("realtime_protect", true));
    public Brush FileProtectBrush => StatusBrush(EnginePhase, AppSettings.Flag("file_protect", true));

    /// <summary>Hero glyph follows the state, not the switch: a clock while
    /// waiting, a shield while connected, a warning triangle otherwise.</summary>
    public string ProtectionGlyph => EnginePhase switch
    {
        EnginePhase.Waiting => "\uE823",
        EnginePhase.Disconnected or EnginePhase.Abnormal => "\uE7BA",
        _ => "\uEA18",
    };
    public string ProtectionIconKey => EnginePhase switch
    {
        EnginePhase.Waiting => "IconClock",
        EnginePhase.Disconnected or EnginePhase.Abnormal => "IconWarning",
        _ => "IconShield",
    };
    public string FileProtectIconKey => ProtectionIconKey;
    public string ProtectionGlyphFont => "Segoe Fluent Icons";

    /// <summary>Developer-only state override. Passing null restores the
    /// connection state reported by the real poller.</summary>
    public void SimulatePhase(EnginePhase? phase)
    {
        _simulatedPhase = phase;
        App.DevLog("dev: simulated engine phase = " + (phase?.ToString() ?? "off"));
        RaiseProtectionChanged();
    }

    /// <summary>The same status colour at ~12% alpha, for the tinted plate
    /// under the hero shield. The plate must come from the status colour, not
    /// from the theme accent: a red (or grey) ring sitting on a green accent
    /// plate is exactly the clash that read as broken when the engine was
    /// offline. Deriving it here keeps ring, icon and plate one colour system
    /// in every state.</summary>
    public Brush ProtectionSoftBrush => SoftBrush(ProtectionBrush);
    public Brush FileProtectSoftBrush => SoftBrush(FileProtectBrush);

    /// <summary>Zero interceptions is good news — the counter stays neutral
    /// until something is actually blocked. A red X over "0" read as an alarm
    /// that never fired.</summary>
    public Brush InterceptionBrush =>
        InterceptionCountText == "0" ? Palette.Brush("Muted") : Palette.Brush("Bad");

    /// <summary>Status colour at low alpha. A fresh brush per call: the shared
    /// palette brushes must never be mutated.</summary>
    private static Brush SoftBrush(Brush status)
    {
        var color = status is SolidColorBrush solid
            ? solid.Color
            : Microsoft.UI.Colors.Gray;
        color.A = 0x1E;
        return new SolidColorBrush(color);
    }

    // ---- Kaspersky-style protection ring -----------------------------------
    // The ring is not decoration: it is the same engine connection and master
    // switch the status cards read. 100 only when the engine answers AND
    // realtime protection is on; anything else is 0, never a made-up number.

    /// <summary>True only while the engine answers and realtime protection is on.</summary>
    public bool IsFullyProtected => IsConnected && AppSettings.Flag("realtime_protect", true);

    /// <summary>ProgressRing value, 0..100.</summary>
    public double ProtectionRingValue => IsFullyProtected ? 100d : 0d;

    public string ProtectionScoreText => IsFullyProtected ? "100%" : "0%";

    public string ProtectionHeadline => IsFullyProtected
        ? Localization.T("Dash_SecureHeadline")
        : ProtectionStatus;

    public string ProtectionSubline => IsFullyProtected
        ? Localization.T("Dash_SecureSubline")
        : (IsConnected ? Localization.T("Dash_Paused") : Localization.T("Dash_Disconnected"));

    private static string StatusText(EnginePhase phase, bool on) => phase switch
    {
        EnginePhase.Waiting => Localization.T("Dash_Waiting"),
        EnginePhase.Disconnected => Localization.T("Dash_Unconnected"),
        EnginePhase.Abnormal => Localization.T("Dash_EnvAbnormal"),
        _ => Localization.T(on ? "Dash_Active" : "Dash_Paused"),
    };

    private static Brush StatusBrush(EnginePhase phase, bool on) => phase switch
    {
        // The clock is white in the dark theme (and dark in the light one,
        // via the dynamic Text brush): waiting must not read as a fault.
        EnginePhase.Waiting => Palette.DynamicBrush("Text"),
        EnginePhase.Disconnected => Palette.Brush("Warn"),
        EnginePhase.Abnormal => Palette.Brush("Bad"),
        _ => Palette.Brush(on ? "Ok" : "Warn"),
    };

    public string ScanModel
    {
        get => _scanModel;
        private set => Set(ref _scanModel, value);
    }

    /// <summary>Raised once per session-segment when the local engine stops
    /// answering (or never answers after startup), so MainWindow can show a
    /// "SevenEndpoint Security is not running" dialog. Re-armed on reconnect.</summary>
    public static event Action? EngineConnectionLost;
    private bool _dialogArmed = true;          // armed = allowed to fire next
    private int _disconnectedPolls = 0;

    public string ApiBaseUrl
    {
        get => _apiBaseUrl;
        set => Set(ref _apiBaseUrl, value);
    }

    // ---- polling ------------------------------------------------------------

    /// <summary>When the last port scan ran, so a dead engine does not cost
    /// ten failed connections on every poll.</summary>
    private DateTime _discoverAt = DateTime.MinValue;

    /// <summary>Fire EngineConnectionLost at most once per loss episode:
    /// either on a real connected-to-dead transition, or after several
    /// consecutive failed polls when the engine was never up this session.
    /// Re-armed the moment the engine answers again.</summary>
    private void NotifyEngineLost(bool wasConnected)
    {
        // Diagnostic/automation sessions set this to keep the window
        // clickable while the engine heartbeat flaps; real users are
        // unaffected (the variable is never set on normal machines).
        if (Environment.GetEnvironmentVariable("SEVENENDPOINT_NO_ENGINE_DIALOG") == "1")
        {
            return;
        }
        if (!_dialogArmed)
        {
            return;
        }
        bool shouldFire;
        if (wasConnected)
        {
            shouldFire = true;                       // engine died mid-session
        }
        else
        {
            _disconnectedPolls++;
            shouldFire = _disconnectedPolls >= 3;    // ~5s of polls, never seen it
        }
        if (!shouldFire)
        {
            return;
        }
        _dialogArmed = false;                        // one dialog per episode
        try
        {
            EngineConnectionLost?.Invoke();
        }
        catch (Exception ex)
        {
            App.DevLog("engine lost event: " + ex.Message);
        }
    }

    /// <summary>Finds the engine's console port, at most every ten seconds.
    /// The scan itself is cheap but not free: each candidate is a socket that
    /// is opened and closed.</summary>
    private async Task<string?> DiscoverEngineAsync()
    {
        if (DateTime.UtcNow - _discoverAt < TimeSpan.FromSeconds(10))
        {
            return null;
        }
        _discoverAt = DateTime.UtcNow;

        try
        {
            var found = await EndpointClient.DiscoverAsync(_apiBaseUrl);
            if (found is not null)
            {
                App.DevLog("engine found at " + found);
            }
            return found;
        }
        catch (Exception ex)
        {
            App.DevLog("engine discovery failed: " + ex.Message);
            return null;
        }
    }

    private int _refreshing;

    /// <summary>
    /// Single-flight engine refresh. MainWindow already deduplicates its timer,
    /// but the developer page can request a refresh directly; without a guard
    /// here both callers share _client and can apply an older response after a
    /// newer one. Skipping an overlapping request matches the timer's existing
    /// behaviour and leaves the next scheduled poll to catch up.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (System.Threading.Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        try { await RefreshCoreAsync(); }
        finally { System.Threading.Interlocked.Exchange(ref _refreshing, 0); }
    }

    private async Task RefreshCoreAsync()
    {
        ApiState? state = null;

        try
        {
            _client.BaseUrl = _apiBaseUrl;
            state = await _client.GetStateAsync();
        }
        catch
        {
            state = null;
        }

        // The engine may have come up on another port (it walks 26080..26089
        // when the first one is taken), and it may have started after the shell
        // did. A failed poll is the only signal for that, so look for the
        // engine here — but not on every poll: the probe opens ten sockets.
        if (state is null)
        {
            var found = await DiscoverEngineAsync();
            if (found is not null)
            {
                _apiBaseUrl = found;
                OnPropertyChanged(nameof(ApiBaseUrl));
                _client.BaseUrl = found;
                try
                {
                    state = await _client.GetStateAsync();
                }
                catch
                {
                    state = null;
                }
            }
        }

        if (state is null)
        {
            // Nothing to show is the truth here. Keeping the last snapshot would
            // leave rows for processes that are gone (and, before this change,
            // rows that never existed).
            var stale = IsConnected || _demoApplied;
            IsConnected = false;
            SetPhase(EnginePhase.Disconnected);
            NotifyEngineLost(stale);
            // Developer switch: a fixed sample stands in for the engine so the
            // shell can be shown without one. It fills the lists and the two
            // counters only — the security switches keep their own stored
            // values and IsConnected stays false, because the machine really
            // has no engine answering.
            if (AppSettings.DemoData)
            {
                // First demo poll: drop whatever the engine left behind, so the
                // sample is the only thing on screen.
                if (!_demoApplied) ClearData();
                _demoApplied = true;
                Apply(DemoData.Build());
                return;
            }
            _demoApplied = false;
            if (stale) ClearData();
            return;
        }

        _demoApplied = false;
        IsConnected = true;
        _disconnectedPolls = 0;
        _dialogArmed = true;
        // An engine that answers with no payload at all is an environment
        // fault, not a healthy connection worth painting green.
        var empty = state.Settings is null && state.Stats is null
            && (state.Notifications?.Count ?? 0) == 0
            && (state.Interceptions?.Count ?? 0) == 0
            && (state.Logs?.Count ?? 0) == 0
            && (state.Events?.Count ?? 0) == 0
            && (state.Chains?.Count ?? 0) == 0;
        SetPhase(empty ? EnginePhase.Abnormal : EnginePhase.Connected);
        Apply(state);
    }

    private void SetPhase(EnginePhase phase)
    {
        if (_phase == phase) return;
        _phase = phase;
        RaiseProtectionChanged();
    }

    /// <summary>Empties every list the engine feeds, so an offline console shows
    /// "nothing known" instead of a stale snapshot.
    /// <para>
    /// The security rows stay: they are the machine's own policy and live in
    /// the settings file, not in the payload. Clearing them here is exactly how
    /// the settings page used to lose half its switches when the engine went
    /// away.
    /// </para>
    /// </summary>
    private void ClearData()
    {
        Notifications.Clear();
        RecentNotifications.Clear();
        Interceptions.Clear();
        RecentInterceptions.Clear();
        Chains.Clear();
        // The per-list signatures describe what is on screen. Clearing the lists
        // without them means the next identical payload looks unchanged and
        // never gets drawn — which left the chains card empty after a demo
        // sample was cleared.
        _notificationsSignature = "";
        _interceptionsSignature = "";
        _chainsSignature = "";
        InterceptionCountText = "0";
        UptimeText = "-";
        ReleasedCountText = "0";
        BlockedCountText = "0";
        LogsText = Localization.T("Logs_Empty");
        Events.Clear();
        _eventsSignature = "";
    }

    private void Apply(ApiState state)
    {
        ApplySettings(state.Settings);
        ApplyNotifications(state.Notifications);
        ApplyInterceptions(state.Interceptions);
        ApplyChains(state.Chains);
        ApplyLogs(state.Logs);
        ApplyEvents(state.Events);

        var stats = state.Stats;
        if (stats is not null)
        {
            InterceptionCountText = stats.InterceptionCount.ToString();
            UptimeText = FmtUp(stats.UptimeSec);
            ReleasedCountText = stats.ReleasedCount.ToString();
            BlockedCountText = stats.BlockedCount.ToString();
        }
    }

    /// <summary>ETA events. The engine sends the whole ring every refresh, so
    /// the signature check matters: without it the list would rebuild 300 rows
    /// on every poll and the page would flicker.</summary>
    private void ApplyEvents(List<AgentEventItem>? list)
    {
        var combined = list ?? new List<AgentEventItem>();
        var sig = string.Join('\n', combined.Select(e =>
            $"{e.Time}|{e.Event}|{e.Detail}|{e.Pid}|{e.Score}|{e.Blocked}|{e.Module}"));
        if (sig == _eventsSignature) return;
        _eventsSignature = sig;

        Sync(Events, combined, e => new AgentEventRow(e), EventsLimit);
    }

    private void ApplySettings(SettingsPayload? settings)
    {
        if (settings is null) return;

        var sig = JsonSerializer.Serialize(settings);
        if (sig == _settingsSignature) return;
        _settingsSignature = sig;

        // Merged, not rebuilt. The rows already exist with the machine's own
        // values; an engine answer only updates what it knows and appends any
        // boolean flag this build has never heard of (a newer engine's switch).
        // Clear-then-fill would reorder the list and drop every row the engine
        // happens not to report.
        foreach (var kv in settings)
        {
            if (kv.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) continue;
            var value = kv.Value.GetBoolean();

            // A flag the page draws by other means (the cloud engine switch):
            // keep the value in step, but never spawn a second row for it.
            if (SettingsMeta.IsFolded(kv.Key))
            {
                AppSettings.SetFlag(kv.Key, value);
                continue;
            }

            var row = SettingRows.FirstOrDefault(r => r.Key == kv.Key);
            if (row is not null)
            {
                // A running engine is authoritative: it is the one actually
                // enforcing the policy, so its answer wins over the stored copy.
                row.Value = value;
                AppSettings.SetFlag(kv.Key, value);
                continue;
            }

            var known = SettingsMeta.Flags.FirstOrDefault(f => f.Key == kv.Key);
            var knownKey = !string.IsNullOrEmpty(known.Key);
            SettingRows.Add(new SettingRow(
                kv.Key,
                knownKey ? Localization.T(known.LabelKey) : kv.Key,
                knownKey ? Localization.T(known.DescKey) : "",
                value,
                knownKey && known.Forced,
                knownKey ? known.Group : SettingsMeta.UnsortedGroup));
        }

        if (settings.TryGetValue("scan_model", out var model) && model.ValueKind == JsonValueKind.String)
        {
            ScanModel = model.GetString() ?? _scanModel;
        }
    }

    private void ApplyNotifications(List<NotificationItem>? list)
    {
        // Local plugin-service notices lead the merged list — they are about
        // what just happened on this machine (cleanups, boosts, Bridge
        // commands) and must never drown below the engine's rolling log.
        var combined = Services.PluginNotifier.Snapshot()
            .Concat(DownloadGuard.MergeNotifications(list))
            .ToList();
        var sig = string.Join('\n', combined.Select(n => $"{n.Title}|{n.Body}|{n.Name}|{n.Pid}|{n.Path}|{n.Time}"));
        if (sig == _notificationsSignature) return;
        _notificationsSignature = sig;

        Sync(Notifications, combined, n => new NotificationRow(n), NotificationsLimit);
        Sync(RecentNotifications, combined, n => new NotificationRow(n), RecentNotiLimit);
    }

    private void ApplyInterceptions(List<InterceptionItem>? list)
    {
        // Same merge as the notifications: cloud-scan verdicts belong in the
        // report next to the engine's own interceptions.
        var combined = DownloadGuard.MergeInterceptions(list);
        var sig = string.Join('\n', combined.Select(r => $"{r.TimeStr}|{r.Type}|{r.Name}|{r.Path}|{r.ThreatType}|{r.Confidence}|{r.Action}"));
        if (sig == _interceptionsSignature) return;
        _interceptionsSignature = sig;

        Sync(Interceptions, combined, r => new InterceptionRow(r), InterceptionsLimit);
        Sync(RecentInterceptions, combined, r => new InterceptionRow(r), RecentInterceptionLimit);
    }

    /// <summary>
    /// Drops the change-detection signatures so the next refresh rebuilds every
    /// row. Rows capture brush instances when they are constructed, so after a
    /// light/dark switch the old objects would keep the old palette forever.
    /// </summary>
    public void Invalidate()
    {
        _settingsSignature = "";
        _notificationsSignature = "";
        _interceptionsSignature = "";
        _chainsSignature = "";
        _eventsSignature = "";
    }

    private void ApplyChains(List<ChainItem>? list)
    {
        // Like the other collections: only rebuild when the payload actually
        // changed, or every poll would re-create the rows (and churn the UI)
        // 1.5s apart.
        var sig = list is null ? "" : string.Join('\n', list.Select(c =>
            $"{c.File}|{c.Mtime ?? ""}"));
        if (sig == _chainsSignature) return;
        _chainsSignature = sig;

        Chains.Clear();
        if (list is null) return;
        foreach (var c in list) Chains.Add(new ChainRow(c));
    }

    private void ApplyLogs(List<string>? logs)
    {
        // Fast path: an empty ring against already-empty text used to pay a
        // (trivial, but per-poll) join on every sweep.
        if (logs is not { Count: > 0 })
        {
            var empty = Localization.T("Logs_Empty");
            if (!string.Equals(LogsText, empty, StringComparison.Ordinal))
            {
                LogsText = empty;
            }
            return;
        }

        var text = string.Join('\n', logs.Take(LogsLimit));
        // Set() already compares, so an unchanged ring costs one string
        // allocation and no PropertyChanged — the view never repaints.
        LogsText = text;
    }

    private static void Sync<TCol, TItem>(System.Collections.ObjectModel.ObservableCollection<TCol> target,
        IEnumerable<TItem> source, Func<TItem, TCol> map, int limit)
    {
        target.Clear();
        foreach (var item in source.Take(limit))
        {
            target.Add(map(item));
        }
    }

    // ---- mutations ----------------------------------------------------------

    public async Task<bool> ApplyFlagAsync(SettingRow row, bool value)
    {
        if (row.Forced) return false;

        // Local first, then the mirror. The switch is this machine's policy and
        // has to hold whether or not an engine is listening, so a failed push
        // must not snap the control back to a value the user just changed.
        AppSettings.SetFlag(row.Key, value);
        row.Value = value;

        try
        {
            _client.BaseUrl = _apiBaseUrl;
            await _client.SetFlagAsync(row.Key, value);
        }
        catch
        {
            // no engine: the stored value is what the next run starts from
        }
        return true;
    }

    public async Task<bool> SetScanModelAsync(string model)
    {
        bool ok;
        try
        {
            _client.BaseUrl = _apiBaseUrl;
            ok = await _client.SetScanModelAsync(model);
        }
        catch
        {
            ok = false;
        }
        if (ok) ScanModel = model;
        return ok;
    }

    public async Task<ProcInfo?> GetProcAsync(NotificationRow row)
    {
        try
        {
            _client.BaseUrl = _apiBaseUrl;
            return await _client.GetProcAsync(row.Pid);
        }
        catch
        {
            return null;
        }
    }

    // ---- helpers ------------------------------------------------------------

    public static string FmtUp(long seconds)
    {
        seconds = Math.Max(0, seconds);
        long h = seconds / 3600;
        long m = (seconds % 3600) / 60;
        long s = seconds % 60;
        return h != 0 ? $"{h}h {m}m"
            : (m != 0 ? $"{m}m " : "") + $"{s}s";
    }

    // ---- INPC ---------------------------------------------------------------

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
