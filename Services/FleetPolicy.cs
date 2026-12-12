using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Fleet policy engine. Runs a background poll against the configured cloud,
/// applies central policies (disabled features, application blacklist) and
/// executes structured remote commands. Everything degrades gracefully: no
/// team / no cloud / transient errors never throw into the UI thread.
/// </summary>
public static class FleetPolicy
{
    private static DispatcherQueueTimer? _timer;
    private static DispatcherQueue? _dispatcher;
    private static readonly HashSet<string> DisabledFeatures = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> BlockedApps = new(StringComparer.OrdinalIgnoreCase);
    private static string _policyStamp = "";
    private static bool _running;
    private static int _appSweepTick;
    private static int _diagCount;
    private static string _quietStart = "";
    private static string _quietEnd = "";
    private static bool _quietSuspended;
    private static int _invalidHits;   // consecutive membership-invalidation signals (heartbeat + policy)

    /// <summary>Raised when a command is executed, so the Fleet page can log it.</summary>
    public static event Action<string, string>? CommandExecuted; // (time, description)
    /// <summary>Raised when the applied policy changes.</summary>
    public static event Action? PolicyChanged;
    /// <summary>Raised when the cloud reports the team code / membership is no
    /// longer valid and the client has auto-left. Carries a human reason.</summary>
    public static event Action<string>? MembershipInvalidated;

    /// <summary>During the cloud-configured quiet window enforcement pauses:
    /// disabled features become reachable again and process sweeps / remote
    /// commands hold off. Heartbeat and screen streaming continue.</summary>
    public static bool EnforcementSuspended => _quietSuspended;

    public static bool IsFeatureDisabled(string tag)
        => !_quietSuspended && DisabledFeatures.Contains(tag.Trim().ToLowerInvariant());
    public static bool IsAppBlocked(string processName)
        => !_quietSuspended && BlockedApps.Contains(processName);
    public static IReadOnlyCollection<string> Disabled => DisabledFeatures;
    public static IReadOnlyCollection<string> Blacklist => BlockedApps;

    public static void Start(DispatcherQueue queue)
    {
        if (_running) return;
        if (!AppSettings.FleetEnabled)
        {
            App.DevLog("fleet.policy.start: skipped — fleet disabled in settings");
            return; // master switch off: no heartbeat, no enforcement, no commands
        }
        _running = true;
        _dispatcher = queue;
        App.DevLog("fleet.policy.start: engine starting");
        RestoreFromCache();
        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(CurrentIntervalSec());
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => App.Guard("fleet.policy.tick", Tick);
        _timer.Start();
    }

    /// <summary>Heartbeat interval in seconds — cloud-tunable via clientConfig
    /// ("fleetIntervalSec"), defaulting to a snappy 2s so commands land fast.</summary>
    private static int CurrentIntervalSec()
    {
        try
        {
            if (!string.IsNullOrEmpty(AppSettings.FleetPolicyJson))
            {
                using var doc = JsonDocument.Parse(AppSettings.FleetPolicyJson);
                if (doc.RootElement.TryGetProperty("clientConfig", out var cfg)
                    && cfg.TryGetProperty("fleetIntervalSec", out var v)
                    && v.TryGetInt32(out var sec) && sec >= 1 && sec <= 60)
                    return sec;
            }
        }
        catch { }
        return 2;
    }

    public static void Stop()
    {
        _running = false;
        try { _timer?.Stop(); } catch { }
        _timer = null;
        _dispatcher = null;
    }

    /// <summary>Master switch off (Settings): stop the engine and undo every
    /// restriction it may have applied, so disabling fleet control returns the
    /// machine to a clean state — no feature locks, no process sweeps, no
    /// remote desktop, no injected input.</summary>
    public static void Disable()
    {
        Stop();
        DisabledFeatures.Clear();
        BlockedApps.Clear();
        FleetScreen.SetView(false, false);
        FleetScreen.SetControlAllowed(true);
        _quietStart = _quietEnd = "";
        _quietSuspended = false;
        // Anti-kill is one shared persisted setting (local Settings + fleet
        // console). Disabling fleet control returns the machine to a clean,
        // ungoverned state, so clear it through the setter — that fires
        // AntiKillChanged, which both disarms the guard and repaints the
        // Settings toggle instead of leaving them out of sync.
        if (AppSettings.AntiKill) AppSettings.SetAntiKill(false);
        PolicyChanged?.Invoke();
        App.DevLog("fleet.policy: disabled via settings — all enforcement lifted");
    }

    private static void RestoreFromCache()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(AppSettings.FleetPolicyJson)) return;
            var p = JsonSerializer.Deserialize<FleetClient.PolicyRow>(AppSettings.FleetPolicyJson);
            if (p is not null) Apply(p, report: false);
        }
        catch { }
    }

    private static int _ticking;   // 重入保护：上一轮 tick 未完成（如服务端宕机时的超时等待）时跳过本轮

    private static async Task Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try { await TickCore(); }
        finally { Interlocked.Exchange(ref _ticking, 0); }
    }

    private static async Task TickCore()
    {
        if (string.IsNullOrEmpty(AppSettings.FleetToken) || string.IsNullOrEmpty(AppSettings.FleetTeamCode))
        {
            App.DevLog("fleet.policy.tick: not joined (token/code empty)");
            return; // not joined — nothing to enforce
        }
        if (_diagCount++ < 2 || _diagCount % 12 == 0)
            App.DevLog("fleet.policy.tick: joined code=" + AppSettings.FleetTeamCode + " tokenLen=" + AppSettings.FleetToken.Length + " url=" + AppSettings.FleetServerUrl);

        // heartbeat + policy are independent; one failing must not skip the other
        try
        {
            var (hbOk, viewerAttached, hbInvalid, streamCfg) = await FleetClient.Heartbeat(AppSettings.FleetDeviceName);
            if (_diagCount <= 2)
                App.DevLog("fleet.policy.hb: ok=" + hbOk + " view=" + viewerAttached + " stream=" + (streamCfg?.ToString() ?? "none"));
            if (hbInvalid)
            {
                if (NoteInvalidHit("heartbeat")) return;
            }
            else
            {
                // Remote-view session: stream frames only while the console watches
                // AND the current policy permits it.
                FleetScreen.SetView(viewerAttached, Allow("allowView"), streamCfg);
            }
        }
        catch (Exception ex) { App.DevLog("fleet.policy.hb EX: " + ex.Message); }

        try
        {
            var (ok, policy, polInvalid) = await FleetClient.GetPolicy();
            if (polInvalid)
            {
                if (NoteInvalidHit("policy")) return;
            }
            else if (ok && policy is not null)
            {
                _invalidHits = 0;   // a healthy policy reply proves membership is intact
                var stamp = JsonSerializer.Serialize(policy);
                if (stamp != _policyStamp)
                {
                    _policyStamp = stamp;
                    AppSettings.SetFleetPolicyJson(stamp);
                    Apply(policy, report: true);
                }
            }
        }
        catch { }

        // Quiet window (cloud "停用时段"): enforcement pauses inside it. The
        // flag flip raises PolicyChanged so hidden rail entries come back.
        var suspended = InQuietWindow(DateTime.Now);
        if (suspended != _quietSuspended)
        {
            _quietSuspended = suspended;
            App.DevLog("fleet.policy.quiet: " + (suspended ? "enforcement paused" : "enforcement resumed"));
            PolicyChanged?.Invoke();
        }

        // sweep blocked processes every ~30s (6 ticks at the 2s cadence is ~12s;
        // scale by interval so sweep cadence stays roughly half a minute)
        if (++_appSweepTick >= 15)
        {
            _appSweepTick = 0;
            if (BlockedApps.Count > 0 && !_quietSuspended) _ = Task.Run(SweepBlockedApps);
        }

        // Command polling must run regardless of whether the current policy
        // disables anything — remote commands (message, scan, mouse, ...) are
        // not related to disabledFeatures/blockedApps. Paused during the
        // cloud-configured quiet window.
        if (_quietSuspended) return;
        try
        {
            var (ok, commands) = await FleetClient.PollCommands();
            if (!ok) return;
            foreach (var cmd in commands)
                ExecuteCommand(cmd);
        }
        catch { }
    }

    /// <summary>
    /// One invalidation signal from the cloud. A single reply is not enough to
    /// kick the machine out — a transient proxy/cloud hiccup must not look like
    /// a revoked membership. Two consecutive hits across the heartbeat+policy
    /// pair (≈ one tick) confirm it, then the client auto-leaves.
    /// Returns true when the caller must abort the current tick (we just left).
    /// </summary>
    private static bool NoteInvalidHit(string source)
    {
        var hits = ++_invalidHits;
        App.DevLog("fleet.policy.invalid: " + source + " (" + hits + "/2)");
        if (hits < 2) return false;

        _invalidHits = 0;
        AutoLeave("绑定码已失效或设备已被移出云管理");
        return true;
    }

    /// <summary>
    /// The cloud no longer recognises this endpoint (team deleted / code dead /
    /// member removed). Mirror the verified-leave cleanup locally: wipe the
    /// membership state, turn the master switch off and lift every enforcement
    /// so the machine returns to a clean, ungoverned state. No server round-trip
    /// is possible or needed — the server already considers us out.
    /// </summary>
    private static void AutoLeave(string reason)
    {
        App.DevLog("fleet.policy.auto-leave: " + reason);
        AppSettings.SetFleetLeaveRequestId("");
        AppSettings.ClearFleetState();
        AppSettings.SetFleetEnabled(false);
        Disable();   // stop the engine, clear restrictions, cancel anti-kill guard

        try { MembershipInvalidated?.Invoke(reason); }
        catch (Exception ex) { App.DevLog("fleet.policy.auto-leave notify EX: " + ex.Message); }
    }

    private static int _fastPolling;

    /// <summary>Fast command poll for live remote-desktop sessions, so mouse/keyboard
    /// events execute within ~0.5s instead of waiting for the 5s heartbeat tick.
    /// Re-entrancy-guarded so it never overlaps the regular tick's poll.</summary>
    public static async Task PollOnce()
    {
        if (!_running || string.IsNullOrEmpty(AppSettings.FleetToken)) return;
        if (Interlocked.Exchange(ref _fastPolling, 1) == 1) return;
        try
        {
            var (ok, commands) = await FleetClient.PollCommands();
            if (ok)
                foreach (var cmd in commands)
                    await DispatchCommand(cmd);
        }
        catch { }
        finally { Interlocked.Exchange(ref _fastPolling, 0); }
    }

    /// <summary>
    /// The accelerated poll starts on FleetScreen's worker thread. Marshal the
    /// actual command back to the dispatcher captured by Start: message dialogs,
    /// scan pages and URI launchers are UI-affined and must not run on the poll
    /// continuation. Awaiting completion also preserves command order and keeps
    /// the next fast poll from overtaking the commands already fetched.
    /// </summary>
    private static async Task DispatchCommand(FleetClient.CommandRow cmd)
    {
        var queue = _dispatcher;
        if (!_running || queue is null) return;

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryEnqueue(() =>
        {
            try { if (_running) ExecuteCommand(cmd); }
            finally { done.TrySetResult(); }
        })) return;

        await done.Task.ConfigureAwait(false);
    }

    private static void Apply(FleetClient.PolicyRow policy, bool report)
    {
        DisabledFeatures.Clear();
        foreach (var f in policy.disabledFeatures ?? Array.Empty<string>())
            if (!string.IsNullOrWhiteSpace(f)) DisabledFeatures.Add(f.Trim().ToLowerInvariant());

        BlockedApps.Clear();
        foreach (var a in policy.blockedApps ?? Array.Empty<string>())
        {
            var name = a.Trim().ToLowerInvariant().Replace(".exe", "");
            if (name.Length > 0) BlockedApps.Add(name);
        }

        FleetScreen.SetControlAllowed(policy.allowControl);

        // Anti-kill: one shared setting. The fleet console's switch writes the
        // SAME field the local Settings page uses, through SetAntiKill — its
        // change event arms/disarms the guard and repaints an open Settings
        // page. No private mirror: a local toggle and a remote policy can never
        // disagree about whether the self-guard is live.
        AppSettings.SetAntiKill(policy.antiKill);

        // Quiet window bounds ("HH:MM" pair; empty = always enforcing).
        _quietStart = policy.quietStart ?? "";
        _quietEnd = policy.quietEnd ?? "";
        _quietSuspended = InQuietWindow(DateTime.Now);

        // Remote configuration (batch settings push). Whitelisted keys only —
        // the cloud must never be able to flip local security switches that
        // would break the fleet link itself.
        if (policy.clientConfig is { Count: > 0 })
        {
            ApplyRemoteConfig(policy.clientConfig);
            // Heartbeat cadence change: retime the dispatcher timer in place.
            try
            {
                if (_timer is not null)
                {
                    var want = TimeSpan.FromSeconds(CurrentIntervalSec());
                    if (_timer.Interval != want) _timer.Interval = want;
                }
            }
            catch { }
        }

        if (BlockedApps.Count > 0 && !_quietSuspended) _ = Task.Run(SweepBlockedApps);

        if (report) PolicyChanged?.Invoke();
    }

    /// <summary>Cloud-tunable client settings. Every key maps to exactly one
    /// of the app's own setters, so the remote console can adjust anything the
    /// local settings page can — startup, appearance, cloud-scan behaviour,
    /// real-time protection flags — while unknown or unlisted keys are ignored
    /// by design. Applied on the UI thread (Apply runs from the dispatcher
    /// timer), so theme/language changes repaint immediately.</summary>
    private static void ApplyRemoteConfig(Dictionary<string, System.Text.Json.JsonElement> cfg)
    {
        // The setters below only write the settings store. The live shell must
        // be told to repaint, or the window keeps its previous look while every
        // ContentDialog (which resolves its theme from AppSettings at creation)
        // picks up the new one — dialogs then disagree with the app around
        // them. Track which surfaces need refreshing and push them at the end.
        var themeDirty = false;
        var backdropDirty = false;
        var accentDirty = false;

        foreach (var (key, el) in cfg)
        {
            try
            {
                switch (key)
                {
                    // ---- startup ----
                    case "autoRun" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetAutoRun(el.GetBoolean());
                        break;
                    case "usbFloat" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetUsbFloat(el.GetBoolean());
                        // Same cascade as the settings page: floating window off
                        // also disarms the invisible auto-scan.
                        if (!el.GetBoolean()) AppSettings.SetUsbAutoScan(false);
                        break;
                    case "usbAutoScan" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetUsbAutoScan(el.GetBoolean());
                        break;

                    // ---- appearance & language ----
                    case "language" when el.ValueKind == JsonValueKind.String:
                    {
                        var id = el.GetString() ?? AppSettings.LanguageId;
                        AppSettings.SetLanguage(id);
                        // Same call the language menu makes: fires Changed, which
                        // rebuilds the shell chrome and cached pages with the new
                        // strings instead of leaving them until the next restart.
                        Localization.SetLanguage(id);
                        break;
                    }
                    case "region" when el.ValueKind == JsonValueKind.String:
                        AppSettings.SetRegion(el.GetString() ?? "");
                        break;
                    case "theme" when el.ValueKind == JsonValueKind.String:
                        AppSettings.SetTheme(el.GetString() switch
                        {
                            "light" => ThemeMode.Light,
                            "dark" => ThemeMode.Dark,
                            _ => ThemeMode.Follow,
                        });
                        themeDirty = true;
                        break;
                    case "backdrop" when el.ValueKind == JsonValueKind.String:
                        AppSettings.SetBackdrop(el.GetString() switch
                        {
                            "micaAlt" => BackdropKind.MicaAlt,
                            "acrylic" => BackdropKind.Acrylic,
                            "none" => BackdropKind.None,
                            _ => BackdropKind.Mica,
                        });
                        backdropDirty = true;
                        break;
                    case "caveVisible" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetCaveVisible(el.GetBoolean());
                        break;
                    case "accent" when el.ValueKind == JsonValueKind.String:
                        // Same rule as the local picker: a picked colour turns
                        // the follow-system toggle off first, or the stored
                        // swatch would never show.
                        if (AppSettings.AccentFollowSystem) AppSettings.SetAccentFollowSystem(false);
                        AppSettings.SetAccent(el.GetString() ?? "");
                        accentDirty = true;
                        break;
                    case "accentFollowSystem" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetAccentFollowSystem(el.GetBoolean());
                        accentDirty = true;
                        break;
                    case "accentRainbow" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetAccentRainbow(el.GetBoolean());
                        // Live refresh, same as the settings page toggle does.
                        if (AppSettings.AccentRainbow) AccentPalette.StartRainbow(AppSettings.RainbowSpeed);
                        else AccentPalette.StopRainbow();
                        break;
                    case "rainbowSpeed" when el.TryGetInt32(out var rSpeed):
                        AppSettings.SetRainbowSpeed(rSpeed);
                        if (AppSettings.AccentRainbow) AccentPalette.StartRainbow(AppSettings.RainbowSpeed);
                        break;

                    // ---- cloud scan ----
                    case "cloudEngine" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetCloudEngine(el.GetBoolean());
                        // The engine's own "cloud_scan" flag rides along, exactly
                        // like the settings page switch does.
                        AppSettings.SetFlag("cloud_scan", el.GetBoolean());
                        break;
                    case "cloudGuard" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetCloudGuard(el.GetBoolean());
                        break;
                    case "contextScan" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetContextScan(el.GetBoolean());
                        AppSettings.SetFlag("menu_scan", el.GetBoolean());
                        try { ExplorerMenu.Apply(); } catch { } // registry entry follows the switch
                        break;
                    case "scanMode" when el.ValueKind == JsonValueKind.String:
                        AppSettings.SetScanMode(el.GetString() switch
                        {
                            "quick" => AppSettings.CloudScanMode.Quick,
                            "full" => AppSettings.CloudScanMode.Full,
                            _ => AppSettings.CloudScanMode.Adaptive,
                        });
                        break;
                    case "decision" when el.ValueKind == JsonValueKind.String:
                        AppSettings.SetDecision(el.GetString() switch
                        {
                            "keep" => AppSettings.MalwarePolicy.Keep,
                            "delete" => AppSettings.MalwarePolicy.Delete,
                            "quarantine" => AppSettings.MalwarePolicy.Quarantine,
                            _ => AppSettings.MalwarePolicy.Ask,
                        });
                        break;
                    case "scanModel" when el.ValueKind == JsonValueKind.String:
                        _ = PushScanModelAsync(el.GetString() ?? "");
                        break;

                    // ---- real-time protection feature flags ----
                    case "defenseMode" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetFlag("DefenseMode", el.GetBoolean());
                        break;
                    case "enhancedMode" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetFlag("enhanced_mode", el.GetBoolean());
                        break;
                    case "processProtect" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetFlag("process_protect", el.GetBoolean());
                        break;
                    case "fileProtect" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetFlag("file_protect", el.GetBoolean());
                        break;
                    case "fileModifyMonitor" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetFlag("file_modify_monitor", el.GetBoolean());
                        break;
                    case "policyAutoRepair" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetFlag("policy_autorepair", el.GetBoolean());
                        break;

                    // ---- protection rules (Rule_* toggles) ----
                    case "ruleRansom" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetFlag("rule_ransom", el.GetBoolean());
                        break;
                    case "ruleKeyboard" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetFlag("rule_keyboard", el.GetBoolean());
                        break;
                    case "ruleSelfProtect" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetFlag("rule_selfprotect", el.GetBoolean());
                        break;
                    case "ruleLockHarden" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetFlag("rule_lockharden", el.GetBoolean());
                        break;

                    // ---- permission-chain watchers (Perm_* toggles) ----
                    case "permCam" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetPermWatcher("cam", el.GetBoolean());
                        break;
                    case "permMic" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetPermWatcher("mic", el.GetBoolean());
                        break;
                    case "permAutorun" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetPermWatcher("autorun", el.GetBoolean());
                        break;
                    case "permNetwork" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetPermWatcher("network", el.GetBoolean());
                        break;
                    case "permSystem" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetPermWatcher("system", el.GetBoolean());
                        break;
                    case "permAssoc" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetPermWatcher("assoc", el.GetBoolean());
                        break;
                    case "permBrowser" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetPermWatcher("browser", el.GetBoolean());
                        break;
                    case "permTasks" when el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False:
                        AppSettings.SetPermWatcher("tasks", el.GetBoolean());
                        break;

                    // ---- access-control lockout policy (non-secret part) ----
                    case "failLimit" when el.TryGetInt32(out var fl):
                        AppSettings.SetLimits(fl, AppSettings.LockMinutes);
                        break;
                    case "lockMinutes" when el.TryGetInt32(out var lm):
                        AppSettings.SetLimits(AppSettings.FailLimit, lm); // <0 = permanent lockout
                        break;
                }
            }
            catch (Exception ex) { App.DevLog($"fleet.cfg {key}: {ex.Message}"); }
        }

        if (themeDirty || backdropDirty || accentDirty) RefreshShellAppearance(themeDirty, backdropDirty, accentDirty);
    }

    /// <summary>Repaints the live shell after remote appearance changes. Runs on
    /// the UI thread (Apply is dispatched from the heartbeat timer). Every call
    /// mirrors what the settings page's own pickers do, so a remote push and a
    /// local change produce the same result — including the theme, which is
    /// what dialogs read back when they are created.</summary>
    private static void RefreshShellAppearance(bool theme, bool backdrop, bool accent)
    {
        try
        {
            var shell = MainWindow.Shell;
            if (shell is null) return;

            if (theme) shell.ApplyThemeMode(AppSettings.Theme);
            if (backdrop) shell.ApplyBackdrop(AppSettings.Backdrop);
            if (accent)
            {
                if (AppSettings.AccentFollowSystem) SystemAccent.Apply(animate: true);
                else AccentPalette.Apply(AppSettings.Accent, animate: true);
                // Apply/StartRainbow stop the wheel internally; restore it when
                // rainbow mode owns the palette, like the settings toggle does.
                if (AppSettings.AccentRainbow) AccentPalette.StartRainbow(AppSettings.RainbowSpeed);
            }
        }
        catch (Exception ex) { App.DevLog("fleet.cfg shell refresh: " + ex.Message); }
    }

    /// <summary>The scan model lives in the local engine service, not in
    /// settings — push it over the engine API, best-effort.</summary>
    private static async Task PushScanModelAsync(string model)
    {
        if (string.IsNullOrWhiteSpace(model)) return;
        try
        {
            using var client = new EndpointClient();
            await client.SetScanModelAsync(model);
            App.DevLog("fleet.cfg scanModel -> " + model);
        }
        catch (Exception ex) { App.DevLog("fleet.cfg scanModel EX: " + ex.Message); }
    }

    /// <summary>True when <paramref name="now"/> falls inside the cloud quiet
    /// window. Supports spans crossing midnight (e.g. 22:00–07:00); both ends
    /// empty means the window is not configured at all.</summary>
    private static bool InQuietWindow(DateTime now)
    {
        var s = _quietStart?.Trim(); var e = _quietEnd?.Trim();
        if (string.IsNullOrEmpty(s) || string.IsNullOrEmpty(e)) return false;
        if (!TimeSpan.TryParseExact(s, @"hh\:mm", null, out var ts)) return false;
        if (!TimeSpan.TryParseExact(e, @"hh\:mm", null, out var te)) return false;
        var t = now.TimeOfDay;
        return ts <= te ? (t >= ts && t < te) : (t >= ts || t < te);
    }

    private static FleetClient.PolicyRow? _policyCache;
    private static string _policyCacheJson = "";

    /// <summary>Parsed view of the cached policy JSON, with the raw string as
    /// the cache key: any rewrite (Apply, cache restore) invalidates the parse
    /// automatically. Previously every Allow()/CommandsAllowed() call parsed
    /// the whole document again — once per heartbeat and, during a remote
    /// desktop session, once per mouse/key event. Malformed or empty JSON
    /// yields null, and callers keep their permissive defaults, exactly as the
    /// old catch-and-allow behaviour did.</summary>
    private static FleetClient.PolicyRow? CachedPolicy()
    {
        var json = AppSettings.FleetPolicyJson;
        if (string.IsNullOrWhiteSpace(json))
        {
            _policyCache = null;
            _policyCacheJson = "";
            return null;
        }
        if (json == _policyCacheJson) return _policyCache;
        try { _policyCache = JsonSerializer.Deserialize<FleetClient.PolicyRow>(json); }
        catch { _policyCache = null; }
        _policyCacheJson = json;
        return _policyCache;
    }

    /// <summary>Read a boolean policy switch from the cached policy JSON.
    /// Defaults to true so a missing/legacy policy never locks the fleet down.</summary>
    private static bool Allow(string key)
    {
        var p = CachedPolicy();
        return key switch
        {
            "allowView" => p?.allowView ?? true,
            "allowControl" => p?.allowControl ?? true,
            _ => true,
        };
    }

    private static void SweepBlockedApps()
    {
        var killed = new List<string>();
        foreach (var name in BlockedApps.ToArray())
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { p.Kill(true); killed.Add(name); } catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
        }
        if (killed.Count > 0 && !string.IsNullOrEmpty(AppSettings.FleetTeamCode))
        {
            var detail = "已终止禁用软件进程: " + string.Join(", ", killed.Distinct());
            _ = FleetClient.Heartbeat(AppSettings.FleetDeviceName + " · " + detail);
        }
    }

    /// <summary>Execute a structured command on the UI thread. Polling happens
    /// on the UI dispatcher, so this is safe to call directly.</summary>
    private static void ExecuteCommand(FleetClient.CommandRow cmd)
    {
        var type = (cmd.type ?? "message").ToLowerInvariant();
        var text = cmd.text ?? "";
        string receipt;
        App.DevLog("fleet.policy.exec: type=" + type + " text=" + text);

        // Global switch: cloud can block all remote commands.
        // (Policy object itself carries allowCommands; cached check below.)
        if (!CommandsAllowed())
        {
            _ = FleetClient.ReportCommandResult(cmd.id, "客户端已禁用远程命令", "blocked");
            return;
        }

        try
        {
            switch (type)
            {
                case "message":
                    receipt = ShowMessage(text);
                    break;
                case "scan":
                    Views.FleetPage.RequestScan(text);
                    receipt = "已触发扫描";
                    break;
                case "lock":
                    LockWorkStation();
                    receipt = "已锁定屏幕";
                    break;
                case "openurl":
                    var url = TryGetUrl(cmd) ?? text;
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        _ = Windows.System.Launcher.LaunchUriAsync(new Uri(url));
                        receipt = "已打开 " + url;
                    }
                    else receipt = "网址为空";
                    break;
                case "refreshpolicy":
                    _policyStamp = ""; // force re-apply on next tick
                    receipt = "已请求刷新策略";
                    break;
                case "restart":
                    receipt = "客户端即将重启";
                    QueueRestart();
                    break;
                case "shutdown":
                    receipt = "计算机即将关闭";
                    QueueShutdown();
                    break;
                case "exec":
                    var exe = TryGetPayload(cmd, "cmd") ?? text;
                    receipt = RunProcess(exe);
                    break;
                case "mouse":
                    if (!Allow("allowControl"))
                    {
                        _ = FleetClient.ReportCommandResult(cmd.id, "策略禁止远程控制", "blocked");
                        return;
                    }
                    receipt = FleetScreen.HandleMouse(cmd.payload ?? new Dictionary<string, object>());
                    if (receipt.Length == 0) return;  // high-frequency input: no receipt flood
                    break;
                case "key":
                    if (!Allow("allowControl"))
                    {
                        _ = FleetClient.ReportCommandResult(cmd.id, "策略禁止远程控制", "blocked");
                        return;
                    }
                    receipt = FleetScreen.HandleKey(cmd.payload ?? new Dictionary<string, object>());
                    if (receipt.Length == 0) return;
                    break;
                default:
                    receipt = "未知命令类型: " + type;
                    break;
            }
        }
        catch (Exception ex)
        {
            receipt = "执行失败: " + ex.Message;
        }

        var stamp = DateTime.Now.ToString("HH:mm:ss");
        try { CommandExecuted?.Invoke(stamp, (type) + " · " + receipt); }
        catch (Exception ex) { App.DevLog("fleet.policy.command-log EX: " + ex.Message); }
        // Note: a policy "silentMode" flag is currently NOT honoured for the
        // on-screen command log (it never was — the old check here had an
        // empty body). Left as-is deliberately; making it suppress the log
        // would change observable behaviour and needs a product decision.
        _ = FleetClient.ReportCommandResult(cmd.id, receipt, "done");
    }

    private static bool CommandsAllowed() => CachedPolicy()?.allowCommands ?? true;

    private static string? TryGetUrl(FleetClient.CommandRow cmd)
    {
        var v = TryGetPayload(cmd, "url");
        if (!string.IsNullOrWhiteSpace(v)) return v;
        var t = cmd.text ?? "";
        if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return t;
        return null;
    }

    private static string? TryGetPayload(FleetClient.CommandRow cmd, string key)
    {
        try
        {
            if (cmd.payload is null) return null;
            if (cmd.payload.TryGetValue(key, out var v) && v is not null) return v.ToString();
        }
        catch { }
        return null;
    }

    private static string RunProcess(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return "命令为空";
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c " + line)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            var result = ConsoleProcess.Run(psi, 8000);
            var msg = (result.StdOut + " " + result.StdErr).Trim();
            var prefix = result.TimedOut ? "执行超时" : "已执行";
            return prefix + (msg.Length > 0 ? ": " + msg[..Math.Min(120, msg.Length)] : "");
        }
        catch (Exception ex) { return "执行失败: " + ex.Message; }
    }

    private static ContentDialog? _activeDialog;

    private static string ShowMessage(string text)
    {
        var root = App.MainWindow?.Content as FrameworkElement;
        var dialog = new ContentDialog
        {
            Title = "云管理消息",
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "知道了",
        };
        if (root is not null) dialog.XamlRoot = root.XamlRoot;
        // 弹窗挂在 XamlRoot 弹出层、不继承 RootGrid 主题，必须显式套用应用主题，
        // 否则浅色模式下会显示为系统默认（深色）。
        ShellTheme.ApplyTo(dialog);
        // WinUI 同一 XamlRoot 只允许一个打开的 ContentDialog；连续下发消息时
        // 先关掉上一条，否则 ShowAsync 抛 "Only a single ContentDialog..."。
        try
        {
            if (_activeDialog is not null && _activeDialog.XamlRoot == dialog.XamlRoot)
                _activeDialog.Hide();
        }
        catch { }
        _activeDialog = dialog;
        dialog.Closed += (_, _) => { if (_activeDialog == dialog) _activeDialog = null; };
        try
        {
            _ = dialog.ShowAsync();
            return "已显示消息";
        }
        catch (Exception ex)
        {
            return "消息显示失败: " + ex.Message;
        }
    }

    private static void QueueRestart()
        => Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.TryEnqueue(async () =>
        {
            await Task.Delay(1200);
            App.Restart();
        });

    private static void QueueShutdown()
        => Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.TryEnqueue(async () =>
        {
            await Task.Delay(1500);
            try { Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true }); } catch { }
        });

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool LockWorkStation();
}
