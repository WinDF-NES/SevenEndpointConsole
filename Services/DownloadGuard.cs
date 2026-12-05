using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SevenEndpoint.Console.Models;

namespace SevenEndpoint.Console.Services;

/// <summary>Outcome of one guarded download, kept for the report.</summary>
public sealed class CloudScanRecord
{
    public string Time { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>"clean" | "malware" | "error" | "pending".</summary>
    public string Verdict { get; set; } = "pending";
    public double? Score { get; set; }
    /// <summary>"restored" | "removed" | "kept" | "" (still scanning).</summary>
    public string Action { get; set; } = "";
    public long Size { get; set; }
    public long Ms { get; set; }
}

/// <summary>
/// Watches the download folder and holds every new PE file hostage until the
/// SevenEngine cloud has passed it. The lock is a rename to
/// <c>*.sevendownload</code> plus an exclusive read handle held for the whole
/// scan, so a double-click on the original name finds nothing to open.
/// Results surface three ways: the in-app notification list, the interception
/// report (merged into the engine's own entries by the view model) and a modal
/// prompt when the verdict is malicious. Everything is persisted to
/// cloud-scans.json, so a restart still shows what the guard decided.
/// </summary>
public static class DownloadGuard
{
    private static readonly object Gate = new();
    private static FileSystemWatcher? _watcher;
    private static readonly Queue<string> Queue = new();
    /// <summary>Paths currently queued or being processed. A file being scanned
    /// fires several watcher events (created, lock rename, restore rename);
    /// without this set each one would enqueue another scan of the same file,
    /// double-counting the toast and quarantining twice.</summary>
    private static readonly HashSet<string> Active = new(StringComparer.OrdinalIgnoreCase);
    private static Task? _worker;
    private static bool _started;

    /// <summary>One shot per locked file: the UI dialog completes it.</summary>
    private static readonly Dictionary<string, TaskCompletionSource<bool>> PendingPrompts = new();

    /// <summary>Paths handed back to the user after a failed scan, with the
    /// time they were restored. Renaming back fires the watcher's Renamed
    /// event, which would re-enqueue and re-scan in an endless loop — the
    /// cooldown breaks it.</summary>
    private static readonly Dictionary<string, DateTime> RestoredAt = new();
    private static readonly TimeSpan RestoreCooldown = TimeSpan.FromSeconds(60);
    private const int MaxRestoredTracking = 2048;
    private const int MaxExemptPaths = 4096;

    /// <summary>Called under Gate. Keeps the two long-lived sets bounded so a
    /// session that restores thousands of files does not grow them forever.
    /// Exempt paths are a user decision and outrank the cap, so when full we
    /// drop the oldest restored timestamps first (they are only a 60 s cache).</summary>
    private static void TrimTrackingNoLock()
    {
        if (RestoredAt.Count > MaxRestoredTracking)
        {
            var cutoff = DateTime.UtcNow - RestoreCooldown * 2;
            foreach (var k in RestoredAt.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList())
                RestoredAt.Remove(k);
            if (RestoredAt.Count > MaxRestoredTracking)
                foreach (var k in RestoredAt.Keys.Take(RestoredAt.Count - MaxRestoredTracking).ToList())
                    RestoredAt.Remove(k);
        }
        // Exempted is intentionally not trimmed here — see ExemptPath.
    }

    /// <summary>Paths the user explicitly took out of quarantine. They must
    /// never be re-scanned, or the guard would quarantine again the very file
    /// the user just decided to keep — a loop with no way out.</summary>
    private static readonly HashSet<string> Exempted = new(StringComparer.OrdinalIgnoreCase);

    private static readonly List<CloudScanRecord> RecordsList = new();
    private static readonly List<NotificationItem> Notices = new();
    private static readonly List<InterceptionItem> Interceptions = new();

    private const int MaxPersisted = 200;
    /// <summary>The rename suffix that holds a file closed. Public so the
    /// shell can answer threat prompts with the same key the guard used.</summary>
    public const string LockSuffix = ".sevendownload";

    /// <summary>True when the file is one of our own builds. The SevenML cloud
    /// model flags the compressed single-file bundle as packed malware (score
    /// 100 vs threshold 99 — measured, not guessed), so the guard must never
    /// scan itself. Identification is by ProductName metadata, which survives
    /// every rebuild without maintaining a hash list.</summary>
    public static bool IsOwnBuild(string path)
    {
        try
        {
            var mine = System.Diagnostics.FileVersionInfo.GetVersionInfo(Environment.ProcessPath ?? "");
            if (string.IsNullOrEmpty(mine.ProductName)) return false;
            var target = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            return !string.IsNullOrEmpty(target.ProductName)
                && string.Equals(target.ProductName, mine.ProductName, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Browser temp names must never be scanned in place — the file
    /// only becomes interesting once the browser renames it to its final name.</summary>
    private static readonly HashSet<string> TempExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload", ".part", ".partial", ".tmp", ".opdownload", ".download", ".filepart", "!ut",
    };

    /// <summary>How long we are willing to wait for a file to stop growing and
    /// become openable exclusively before giving up on it quietly.</summary>
    private static readonly TimeSpan StabilityTimeout = TimeSpan.FromSeconds(30);

    /// <summary>A malicious file nobody answers the dialog for stays locked
    /// forever; this only bounds how long the record waits around as pending.</summary>
    private static readonly TimeSpan PromptTimeout = TimeSpan.FromMinutes(10);

    private static readonly CloudScanClient Client = new();

    /// <summary>The folder being watched. Tests redirect it with
    /// SEVENENDPOINT_CLOUD_WATCH; production watches the user's Downloads.</summary>
    public static string WatchDir { get; } =
        Environment.GetEnvironmentVariable("SEVENENDPOINT_CLOUD_WATCH") is { Length: > 0 } env
            ? env
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>Fired whenever records/notices change; the page and the view
    /// model refresh on it.</summary>
    public static event Action? Changed;

    /// <summary>Fired on the worker thread when the cloud says malware. The
    /// subscriber must show a dialog and call <see cref="ResolveThreat"/>.</summary>
    public static event Action<CloudScanRecord>? ThreatDetected;

    public static IReadOnlyList<CloudScanRecord> Records
    {
        get { lock (Gate) return RecordsList.ToList(); }
    }

    /// <summary>Fired on the worker thread when a scan begins (bottom-right
    /// toast). Pairs with <see cref="ScanEnded"/>.</summary>
    public static event Action<string>? ScanStarted;

    /// <summary>Upload progress 0..1 for the file currently being scanned.</summary>
    public static event Action<string, double>? ScanProgress;

    /// <summary>Fired once per <see cref="ScanStarted"/> when the scan phase
    /// is over (the decision may still be pending with the user). The argument
    /// is what the engine concluded — "clean", "malware", "error" or
    /// "unknown" — so the toast can show a verdict instead of a bare spinner
    /// that vanishes.</summary>
    public static event Action<string>? ScanEnded;

    // ===================== lifecycle =====================

    public static void Start()
    {
        lock (Gate)
        {
            if (_started) return;
            _started = true;
        }

        Load();

        try
        {
            Directory.CreateDirectory(WatchDir);
            App.DevLog($"cloud guard watching {WatchDir} api={Client.BaseUrl} guard={AppSettings.CloudGuard} decision={AppSettings.Decision}");
            _watcher = new FileSystemWatcher(WatchDir)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                // Enable only after handlers are attached, otherwise the first
                // events are silently dropped.
                EnableRaisingEvents = false,
            };
            _watcher.Created += (_, e) => Enqueue(e.FullPath);
            _watcher.Renamed += (_, e) => Enqueue(e.FullPath);
            _watcher.Error += (_, e) => App.DevLog("cloud guard watcher error — " + e.GetException().Message);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            // A failed watcher must be retryable: leave the switch off so the
            // settings page can call Start() again.
            App.DevLog("cloud guard watcher failed — " + ex.Message);
            lock (Gate) _started = false;
        }

        // A previous run may have died with files still locked. Requeue them so
        // the scan resumes instead of leaving the downloads folder littered.
        // The queue speaks in original names; ProcessAsync detects the lock.
        try
        {
            foreach (var locked in Directory.GetFiles(WatchDir, "*" + LockSuffix))
            {
                Enqueue(locked[..^LockSuffix.Length]);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("cloud guard resume failed — " + ex.Message);
        }
    }

    /// <summary>Stops the file watcher. Safe to call repeatedly.</summary>
    public static void Stop()
    {
        FileSystemWatcher? watcher;
        lock (Gate)
        {
            watcher = _watcher;
            _watcher = null;
            _started = false;
        }
        if (watcher is null) return;
        watcher.EnableRaisingEvents = false;
        watcher.Dispose();
    }

    private static void Enqueue(string path)
    {
        App.DevLog($"cloud guard enqueue {path} guard={AppSettings.CloudGuard} engine={AppSettings.CloudEngine} region={AppSettings.Region ?? "-"}");
        // Both switches gate the pipeline: with the engine off nothing may be
        // locked or sent, whatever the download-guard switch says.
        if (!AppSettings.CloudGuard || !AppSettings.CloudEngine) return;
        // The region rules sit above both switches: a place that loses CloudScan
        // has no cloud to talk to, so no hash lookup and no upload may start.
        if (RegionPolicy.CurrentLacks(Capability.CloudScan)) return;
        if (TempExtensions.Contains(Path.GetExtension(path))) return;
        lock (Gate)
        {
            if (Exempted.Contains(Path.GetFullPath(path))) return;
        }
        if (path.EndsWith(LockSuffix, StringComparison.OrdinalIgnoreCase))
        {
            // A rename event carrying the lock suffix is either the guard's
            // own lock rename (already being scanned) or a restore (cooldown).
            // Never requeue it: crash recovery re-locks leftovers in Start(),
            // which scans the folder directly instead of going through here.
            return;
        }
        // A file we just handed back after a failed scan re-enters through
        // the Renamed event; scanning it again right away would only fail
        // (and re-lock) in a loop. Give it a cooldown instead.
        lock (Gate)
        {
            if (RestoredAt.TryGetValue(path, out var at) &&
                DateTime.UtcNow - at < RestoreCooldown)
            {
                return;
            }
        }

        lock (Gate)
        {
            // One scan per file at a time: later watcher events for the same
            // path are dropped while it is queued or being processed.
            if (!Active.Add(Path.GetFullPath(path))) return;
            Queue.Enqueue(path);
            if (_worker is null || _worker.IsCompleted)
            {
                _worker = Task.Run(WorkerLoop);
            }
        }
    }

    private static async Task WorkerLoop()
    {
        while (true)
        {
            string? path;
            lock (Gate)
            {
                if (Queue.Count == 0)
                {
                    // Clear the worker slot inside the same lock: otherwise a
                    // producer enqueuing just before this return sees a live
                    // worker and never starts a replacement.
                    _worker = null;
                    return;
                }
                path = Queue.Dequeue();
            }
            try
            {
                await ProcessAsync(path);
            }
            catch (Exception ex)
            {
                App.DevLog($"cloud guard pipeline error for {path}: {ex.GetType().Name} {ex.Message}");
            }
            finally
            {
                // The file may legitimately come back later (new download);
                // only duplicates *while processing* are suppressed.
                lock (Gate) Active.Remove(Path.GetFullPath(path!));
            }
        }
    }

    // ===================== pipeline =====================

    private static async Task ProcessAsync(string originalPath)
    {
        var lockedPath = originalPath + LockSuffix;

        // A file dropped by the requeue path is already locked.
        bool alreadyLocked = File.Exists(lockedPath) && !File.Exists(originalPath);
        App.DevLog($"cloud guard process {originalPath} alreadyLocked={alreadyLocked}");
        if (!alreadyLocked)
        {
            if (!await WaitStableAsync(originalPath))
            {
                App.DevLog($"cloud guard gave up waiting for {originalPath}");
                return;
            }
            var looks = CloudScanClient.LooksLikeExecutable(originalPath);
            App.DevLog($"cloud guard mz={looks}");
            if (!looks) return; // not our business

            // Never scan our own installer — the cloud model false-positives on
            // it, and quarantining the console is worse than any miss.
            if (IsOwnBuild(originalPath))
            {
                App.DevLog($"cloud guard skip own build {originalPath}");
                return;
            }

            var size = TrySize(originalPath);
            if (size is > CloudScanClient.MaxUploadBytes)
            {
                // Too big for the cloud; leave it alone rather than nag.
                return;
            }

            try
            {
                File.Move(originalPath, lockedPath);
            }
            catch (Exception ex)
            {
                App.DevLog("cloud guard lock failed — " + ex.Message);
                return; // vanished or held by its downloader; not ours to fight
            }
            App.DevLog($"cloud guard locked {lockedPath}");
        }

        await ScanLockedAsync(originalPath, lockedPath);
    }

    /// <summary>
    /// Scans a file the user pointed at explicitly — the Explorer context-menu
    /// entry. Same pipeline as a download (the file is held while the engine
    /// looks at it, the verdict lands in the report, the policy applies), but
    /// without the "is this an executable someone just downloaded" gate: the
    /// user asked for this specific file, so any file is fair game.
    /// </summary>
    public static async Task ScanFileAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex)
        {
            App.DevLog($"manual scan bad path: {ex.GetType().Name} {ex.Message}");
            return;
        }

        if (!File.Exists(full))
        {
            App.DevLog($"manual scan missing file {full}");
            return;
        }

        // The region rules and the engine switch sit above everything, and they
        // have to be checked *before* the file is locked: the watcher's queue
        // entry is gated in Enqueue, but the context menu does not go through
        // it. Without this a right-click scan in a place that loses CloudScan
        // would still ship a hash across the border — and would leave the file
        // renamed to .sevendownload if the send then failed.
        var regionBlocked = RegionPolicy.CurrentLacks(Capability.CloudScan);
        if (regionBlocked || !AppSettings.CloudEngine)
        {
            var why = regionBlocked ? "region" : "off";
            App.DevLog($"manual scan refused ({why}) region={AppSettings.Region ?? "-"} engine={AppSettings.CloudEngine} {full}");
            // Same event pair a real scan raises, so the refusal shows up in the
            // toast the user is looking at instead of in nothing at all.
            ScanStarted?.Invoke(Path.GetFileName(full));
            ScanEnded?.Invoke(why);
            return;
        }

        // The cloud false-positives on our own bundle; an explicit right-click
        // scan of it would end with the guard quarantining the console. Answer
        // "clean" straight away instead of shipping the file to the model.
        if (IsOwnBuild(full))
        {
            App.DevLog($"manual scan skip own build {full}");
            ScanStarted?.Invoke(Path.GetFileName(full));
            ScanEnded?.Invoke("clean");
            return;
        }

        var lockedPath = full + LockSuffix;
        try
        {
            File.Move(full, lockedPath);
        }
        catch (Exception ex)
        {
            App.DevLog($"manual scan cannot lock {full}: {ex.GetType().Name} {ex.Message}");
            return;
        }

        // Same "in flight" bookkeeping the watcher does, so a download of the
        // same name cannot start a second scan on top of this one.
        lock (Gate) Active.Add(full);
        App.DevLog($"manual scan locked {lockedPath}");
        try
        {
            await ScanLockedAsync(full, lockedPath);
        }
        finally
        {
            lock (Gate) Active.Remove(full);
        }
    }

    /// <summary>Scan + report + policy for a file that is already locked. Split
    /// out so the download watcher and the context-menu scan share one path
    /// instead of growing two subtly different copies of it.</summary>
    private static async Task ScanLockedAsync(string originalPath, string lockedPath)
    {
        var name = Path.GetFileName(originalPath);
        var record = new CloudScanRecord
        {
            Time = Now(),
            Name = name,
            Path = originalPath,
            Verdict = "pending",
        };
        AddRecord(record);
        ScanStarted?.Invoke(name);

        // The toast needs to know *what* happened, not just that the scan
        // stopped. Reported as soon as the verdict is known rather than in the
        // finally: under the "ask me" policy ApplyMalwarePolicyAsync waits on a
        // dialog, and a toast still claiming "scanning" under an open threat
        // prompt would be lying about the state of the file.
        var verdict = "error";
        var reported = false;
        void Report(string v)
        {
            if (reported) return;
            reported = true;
            verdict = v;
            ScanEnded?.Invoke(v);
        }

        try
        {
            CloudScanResult? result = null;
            try
            {
                // Exclusive handle: nothing else can open the file while we scan,
                // which is what "cannot be opened before the scan finishes" means
                // beyond the rename. The client picks the hash/upload path from
                // the configured scan mode, so the switch is what actually runs.
                await using var fs = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None);
                result = await Client.ScanAsync(fs, name, AppSettings.ScanMode,
                    f => ScanProgress?.Invoke(name, f));
            }
            catch (Exception ex)
            {
                App.DevLog($"cloud guard scan threw: {ex.GetType().Name} {ex.Message}");
                result = null; // transport failure or the file vanished mid-scan
            }

            if (result is null)
            {
                // Network unreachable (or unreadable): give the file back rather
                // than holding it hostage to a dead connection.
                App.DevLog($"cloud guard scan failed (null result) for {lockedPath}");
                Restore(lockedPath);
                FinishRecord(record, "error", null, "restored", 0);
                AddInterception(record, T("Cloud_ResultError"), T("Cloud_ResultError"));
                Report("error");
                return;
            }

            if (result.Verdict == CloudVerdict.Clean)
            {
                Restore(lockedPath);
                FinishRecord(record, "clean", result.Score, "restored", result.Ms);
                AddInterception(record, T("Cloud_ResultClean"),
                    result.Cached ? T("Cloud_Cached") : T("Cloud_ResultClean"));
                Report("clean");
                return;
            }

            if (result.Verdict == CloudVerdict.Error)
            {
                // Unrecognised (e.g. the engine refused it): same treatment as a
                // network failure — the guard has no right to keep guessing.
                Restore(lockedPath);
                FinishRecord(record, "error", result.Score, "restored", result.Ms);
                AddInterception(record, T("Cloud_ResultError"), T("Cloud_ResultError"));
                Report("error");
                return;
            }

            if (result.Verdict == CloudVerdict.Unknown)
            {
                // Hash-only mode and the cloud has never seen this file. There is
                // no verdict to act on, so hand it back instead of inventing one.
                App.DevLog($"cloud guard hash-only miss for {lockedPath} mode={AppSettings.ScanMode}");
                Restore(lockedPath);
                FinishRecord(record, "unknown", null, "restored", result.Ms);
                AddInterception(record, T("Cloud_Unknown"), T("Cloud_Unknown"));
                Report("unknown");
                return;
            }

            // ---- malicious: the decision is the user's policy, not ours ----
            FinishRecord(record, "malware", result.Score, "", result.Ms);
            App.DevLog($"cloud guard verdict malware for {lockedPath} decision={AppSettings.Decision}");
            Report("malware"); // before the dialog: the file is already blocked
            await ApplyMalwarePolicyAsync(record, lockedPath, result.Score);
        }
        finally
        {
            // Safety net for anything that threw before a verdict was reached;
            // a no-op once Report has run, so the toast never gets two endings.
            Report(verdict);
        }
    }

    /// <summary>Carries out the configured policy for one malicious file.
    /// Ask raises the modal prompt; Delete recycles; Quarantine moves the
    /// locked copy into the quarantine folder; Keep leaves it locked where it
    /// is. Whatever happens, the record lands in the report.</summary>
    private static async Task ApplyMalwarePolicyAsync(CloudScanRecord record, string lockedPath, double? score)
    {
        var decision = AppSettings.Decision;
        string action;

        if (decision == AppSettings.MalwarePolicy.Ask)
        {
            bool remove;
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            // Register first: a fast subscriber answering inside ThreatDetected
            // used to be dropped, leaving the file locked for ten minutes.
            lock (Gate) PendingPrompts[lockedPath] = tcs;
            try
            {
                ThreatDetected?.Invoke(record);
                remove = await tcs.Task.WaitAsync(PromptTimeout) == true; // timeout keeps it locked
            }
            catch (TimeoutException)
            {
                remove = false;
            }
            finally
            {
                lock (Gate) PendingPrompts.Remove(lockedPath);
            }

            action = remove && RecycleToBin(lockedPath) ? "removed" : "kept";
        }
        else if (decision == AppSettings.MalwarePolicy.Delete)
        {
            action = RecycleToBin(lockedPath) ? "removed" : "kept";
        }
        else if (decision == AppSettings.MalwarePolicy.Quarantine)
        {
            var entry = QuarantineStore.Add(lockedPath, record.Path, score);
            action = entry is not null ? "quarantined" : "kept";
        }
        else // Keep
        {
            action = "kept";
        }

        record.Action = action;
        App.DevLog($"cloud guard policy {decision} -> {action} for {lockedPath}");
        AddInterception(record, T("Cloud_ResultMalware"), T("Cloud_Score") + " " + FormatScore(score));
        Save();
        Changed?.Invoke();
    }

    /// <summary>Called by the threat dialog. <paramref name="remove"/>: move to
    /// the recycle bin; otherwise the file stays locked.</summary>
    public static void ResolveThreat(string lockedPath, bool remove)
    {
        TaskCompletionSource<bool>? tcs;
        lock (Gate)
        {
            if (!PendingPrompts.TryGetValue(lockedPath, out tcs)) return;
        }
        tcs.TrySetResult(remove);
    }

    /// <summary>Marks a path as off-limits for the guard (quarantine restore).
    /// The user made the call; re-scanning it would undo it immediately.</summary>
    public static void ExemptPath(string path)
    {
        try
        {
            lock (Gate)
            {
                var full = Path.GetFullPath(path);
                // A user "keep this file" is durable: never evict an existing
                // decision. Only refuse to grow past a pathological cap.
                if (Exempted.Count < MaxExemptPaths || Exempted.Contains(full))
                    Exempted.Add(full);
                else
                    App.DevLog("downloadguard: exempt set full, not tracking " + full);
            }
        }
        catch
        {
        }
    }

    // ===================== helpers =====================

    /// <summary>Shorthand so the pipeline reads like the strings table.</summary>
    private static string T(string key) => Localization.T(key);

    private static async Task<bool> WaitStableAsync(string path)
    {
        long last = -1;
        var deadline = DateTime.UtcNow + StabilityTimeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return false;
                if (info.Length == last && info.Length > 0)
                {
                    // Also demands an exclusive open: a file the browser still
                    // holds never passes this, no matter what its size says.
                    using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                    return true;
                }
                last = info.Length;
            }
            catch (IOException)
            {
                // still being written or still held
            }
            catch
            {
                return false;
            }
            await Task.Delay(500);
        }
        return false;
    }

    private static long TrySize(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    private static void Restore(string lockedPath)
    {
        try
        {
            var original = lockedPath[..^LockSuffix.Length];
            if (File.Exists(lockedPath) && !File.Exists(original))
            {
                File.Move(lockedPath, original);
                lock (Gate)
                {
                    RestoredAt[original] = DateTime.UtcNow;
                    TrimTrackingNoLock();
                }
            }
        }
        catch
        {
            // worst case the file stays locked; the next start requeues it
        }
    }

    private static string FormatScore(double? score) =>
        score is null ? "-" : Math.Round(score.Value).ToString("0");

    private static string Now() => DateTime.Now.ToString("HH:mm");

    private static void AddRecord(CloudScanRecord record)
    {
        lock (Gate)
        {
            RecordsList.Insert(0, record);
            while (RecordsList.Count > MaxPersisted) RecordsList.RemoveAt(RecordsList.Count - 1);
        }
        Save();
        Changed?.Invoke();
    }

    private static void FinishRecord(CloudScanRecord record, string verdict, double? score, string action, long ms)
    {
        lock (Gate)
        {
            record.Verdict = verdict;
            record.Score = score;
            record.Action = action;
            record.Ms = ms;
            record.Time = Now();
        }
        Save();
        Changed?.Invoke();
    }

    private static void AddInterception(CloudScanRecord record, string threatLine, string confidence)
    {
        lock (Gate)
        {
            Interceptions.Insert(0, new InterceptionItem
            {
                TimeStr = record.Time,
                Type = "cloud:scan",
                Name = record.Name,
                Path = record.Path,
                ThreatType = threatLine,
                Confidence = confidence,
                Action = record.Action switch
                {
                    "removed" => "cloud:removed",
                    "kept" => "cloud:kept",
                    "quarantined" => "cloud:quarantined",
                    "restored" when record.Verdict == "clean" => "cloud:clean",
                    _ => "cloud:error",
                },
            });
            while (Interceptions.Count > 50) Interceptions.RemoveAt(Interceptions.Count - 1);
        }
        Save();
        Changed?.Invoke();
    }

    /// <summary>Cloud notices go in front of the engine's own: the guard speaks
    /// about what just happened, the engine's list is a rolling log.</summary>
    public static List<NotificationItem> MergeNotifications(List<NotificationItem>? server)
    {
        lock (Gate) return Notices.Concat(server ?? new List<NotificationItem>()).ToList();
    }

    public static List<InterceptionItem> MergeInterceptions(List<InterceptionItem>? server)
    {
        lock (Gate) return Interceptions.Concat(server ?? new List<InterceptionItem>()).ToList();
    }

    // ===================== persistence =====================

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "SevenEndpoint", "cloud-scans.json");

    private static void Save()
    {
        try
        {
            lock (Gate)
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(new Persisted
                {
                    Records = RecordsList,
                    Notices = Notices,
                    Interceptions = Interceptions,
                }));
            }
        }
        catch (Exception ex)
        {
            App.DevLog("cloud guard save failed: " + ex.GetType().Name + " " + ex.Message);
        }
    }

    private static void Load()
    {
        try
        {
            var path = FilePath;
            if (!File.Exists(path)) return;
            var data = JsonSerializer.Deserialize<Persisted>(File.ReadAllText(path));
            if (data is null) return;
            lock (Gate)
            {
                RecordsList.Clear();
                if (data.Records is not null) RecordsList.AddRange(data.Records.Take(MaxPersisted));
                Notices.Clear();
                if (data.Notices is not null) Notices.AddRange(data.Notices.Take(50));
                Interceptions.Clear();
                if (data.Interceptions is not null) Interceptions.AddRange(data.Interceptions.Take(50));
            }
        }
        catch
        {
            // a corrupt history file is not worth a crash
        }
    }

    private sealed class Persisted
    {
        public List<CloudScanRecord>? Records { get; set; }
        public List<NotificationItem>? Notices { get; set; }
        public List<InterceptionItem>? Interceptions { get; set; }
    }

    // ===================== recycle bin =====================

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCTW
    {
        public nint hwnd;
        public uint wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public nint hNameMappings;
        public string lpszProgressTitle;
    }

    private const uint FO_DELETE = 3;
    private const ushort FOF_ALLOWUNDO = 0x40;
    private const ushort FOF_NOCONFIRMATION = 0x10;
    private const ushort FOF_SILENT = 0x4;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCTW op);

    /// <summary>Deletes into the recycle bin (undoable), never straight to
    /// oblivion. Returns false when the shell refused. Shared with the
    /// quarantine store, which deletes the same way.</summary>
    public static bool RecycleToBin(string path)
    {
        try
        {
            var op = new SHFILEOPSTRUCTW
            {
                hwnd = nint.Zero,
                wFunc = FO_DELETE,
                // Double NUL-terminated list, per the Win32 contract.
                pFrom = path + "\0",
                pTo = "\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT,
            };
            return SHFileOperationW(ref op) == 0;
        }
        catch
        {
            return false;
        }
    }
}
