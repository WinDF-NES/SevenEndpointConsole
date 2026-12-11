using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

/// <summary>Verdict for one file from the bundled SevenEngine executable.
/// <para><see cref="File"/> is always an absolute path: the service resolves the
/// engine's relative names against the directory it was given, so callers can
/// quarantine or delete a finding without guessing where it came from.</para>
/// </summary>
public sealed record EngineVerdict(string File, string Return, string Score)
{
    public bool Malware => Return.IndexOf("malware", StringComparison.OrdinalIgnoreCase) >= 0;
    public bool Clean => Return.IndexOf("clean", StringComparison.OrdinalIgnoreCase) >= 0;
    public bool Error => !Malware && !Clean;
}

/// <summary>Final aggregate of one engine run, plus the per-file findings.</summary>
public sealed record EngineBatch(int Malware, int Clean, int Errors, IReadOnlyList<EngineVerdict> Findings);

/// <summary>Knobs for a whole-tree scan. Everything here is bounded so that
/// pointing the scanner at C:\ can never freeze the UI or exhaust memory.</summary>
public sealed class EngineScanOptions
{
    /// <summary>Include OS-owned trees (Windows, Program Files, WinSxS...).
    /// Off by default: they hold hundreds of thousands of signed binaries that
    /// make a full scan take an hour and add nothing a user can act on.</summary>
    public bool IncludeSystemDirs { get; set; }

    /// <summary>Largest single file handed to the model.</summary>
    public long MaxFileBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Hard cap on candidate files. Also caps the engine's output.</summary>
    public int MaxCandidates { get; set; } = 20000;

    /// <summary>Candidates per engine process. Each batch is one bounded run.</summary>
    public int BatchSize { get; set; } = 2000;

    /// <summary>Wall-clock ceiling per engine process.</summary>
    public TimeSpan BatchTimeout { get; set; } = TimeSpan.FromMinutes(4);

    /// <summary>Wall-clock ceiling for the enumeration phase.</summary>
    public TimeSpan EnumerationBudget { get; set; } = TimeSpan.FromSeconds(12);

    /// <summary>Hard ceiling for the whole tree scan. Whatever has been judged
    /// by then is the result: a scan that outlives its user must end itself
    /// instead of spinning forever with the bar parked at three percent.</summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Maximum findings kept for the threat list.</summary>
    public int MaxFindings { get; set; } = 2000;
}

/// <summary>Live progress for a tree scan. <see cref="Total"/> is the real
/// candidate count, so the page can drive a determinate progress bar.</summary>
public sealed record EngineScanProgress(
    int Checked, int Total, int Threats, string Current, string Phase);

/// <summary>Outcome of a tree scan, including partial results after a stop.</summary>
public sealed record EngineScanOutcome(
    int Checked, int Threats, int Errors, int Skipped,
    bool Canceled, bool TimedOut, bool Truncated,
    IReadOnlyList<EngineVerdict> Findings);

/// <summary>
/// Drives the local SevenEngine executable. The engine takes ONE file or folder
/// path, prints one verdict line per file and a final
/// "Malware:N | Clean:N |Error:N" summary, then exits — no server, no upload.
/// <para>
/// Three bugs used to make a full-drive scan unusable:
/// 1. <c>Arguments = "\"C:\\\""</c> — the trailing backslash escaped the
///    closing quote on a drive root, so the engine received a broken path.
///    <see cref="ProcessStartInfo.ArgumentList"/> fixes quoting for good.
/// 2. The engine walked the entire volume (including $Recycle.Bin and WinSxS)
///    and emitted one line per file. All lines and all findings were retained
///    in memory, so a C:\ scan produced hundreds of thousands of strings and
///    stalled the UI.
/// 3. Progress was a timed animation. There is now a real candidate count.
/// </para>
/// <para>
/// The fix enumerates PE candidates in the service (skipping OS-owned trees),
/// stages them as hard links in a temporary directory on the same volume, and
/// feeds that bounded directory to the engine in batches. A hard link costs no
/// copy and no extra disk space; if the filesystem refuses one (FAT32, a
/// protected file, a different volume) small files are copied instead. The
/// staging name maps back to the original absolute path, so every verdict is
/// actionable.
/// </para>
/// <para>
/// Both the executable and its 31 MB ONNX model are embedded in this app and
/// released once to %LOCALAPPDATA%\SevenEndpoint\Engine. SEVENENGINE_PATH still
/// overrides it for development.
/// </para>
/// </summary>
public static class LocalEngineService
{
    private const string ExeResource = "Engine.SevenEngine.exe";
    private const string ModelResource = "Engine.Model.SevenML.onnx";

    /// <summary>Extensions that can carry a PE image. A cheap pre-filter: it
    /// keeps us from opening a file handle on every .txt / .png on the volume.
    /// Files with no extension still get checked when <see cref="IncludeNoExtension"/>
    /// is on, which covers dropped payloads that hid their type.</summary>
    private static readonly HashSet<string> PeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".scr", ".com", ".drv", ".efi", ".ocx",
        ".cpl", ".ax", ".tlb", ".node", ".msi", ".msp", ".bin", ".dat",
        ".tmp", ".packed", ".upx", ".bundle", ".application",
    };

    /// <summary>Directory names the scanner skips unless explicitly asked to
    /// include system trees. These are OS-owned, junction-heavy or contain
    /// deleted files the user cannot act on anyway.</summary>
    private static readonly HashSet<string> SystemDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "Windows", "WinSxS",
        "Program Files", "Program Files (x86)", "ProgramData", "AppData",
        "Recovery", "$WinREAgent", "Boot", "EFI", "PerfLogs", "Config.Msi",
        "Documents and Settings", "node_modules", ".git", ".cache",
        "$SysReset", "Windows.old", "OneDriveTemp",
    };

    private static bool IncludeNoExtension { get; set; } = true;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(
        string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    private static string EngineDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SevenEndpoint", "Engine");

    private static string BundledExe => Path.Combine(EngineDir, "SevenEngine.exe");

    /// <summary>Path actually used, or null when neither override nor
    /// embedded engine could be prepared.</summary>
    private static readonly object ExeGate = new();
    private static string? _exePath;
    private static bool _exePathResolved;

    public static string? ExePath
    {
        get
        {
            lock (ExeGate)
            {
                if (_exePathResolved) return _exePath;
                var env = Environment.GetEnvironmentVariable("SEVENENGINE_PATH");
                if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
                {
                    _exePath = env;
                }
                else
                {
                    try
                    {
                        // Do not scan every fixed volume on a UI thread: that
                        // was happening three times per dashboard refresh.
                        ExtractEmbedded();
                        _exePath = File.Exists(BundledExe) ? BundledExe : null;
                        _ = Task.Run(CleanupStagingOrphans);
                    }
                    catch (Exception ex)
                    {
                        App.DevLog("engine: extract failed — " + ex.Message);
                        _exePath = null;
                    }
                }
                _exePathResolved = true;
                return _exePath;
            }
        }
    }

    public static bool Available => ExePath is not null;

    public static string StatusText() => ExePath is null
        ? "Engine unavailable"
        : "SevenEngine (embedded) · " + EngineDir;

    /// <summary>Releases the embedded engine once. Versioned by file length so
    /// a newer build silently replaces an older extraction on the next launch.
    /// </summary>
    private static void ExtractEmbedded()
    {
        Directory.CreateDirectory(EngineDir);
        Directory.CreateDirectory(Path.Combine(EngineDir, "Model"));
        Extract(ExeResource, BundledExe);
        Extract(ModelResource, Path.Combine(EngineDir, "Model", "SevenML.onnx"));
    }

    private static void EnsureEmbedded() => ExtractEmbedded();

    /// <summary>Removes staging directories left behind when a scan was cut
    /// short (process killed mid-run, power loss, a hard link that would not
    /// let go). Anything older than two hours on any fixed volume goes; a scan
    /// in progress always owns a fresh directory, so old ones are pure litter.
    /// Runs once per launch, off any hot path.</summary>
    private static void CleanupStagingOrphans()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                var root = Path.Combine(drive.Name, ".SevenEndpointScan");
                if (!Directory.Exists(root)) continue;
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    try
                    {
                        if (DateTime.Now - Directory.GetLastWriteTime(dir) > TimeSpan.FromHours(2))
                            Directory.Delete(dir, recursive: true);
                    }
                    catch { /* locked this run: the next launch will get it */ }
                }
            }
            catch { /* volume unavailable: skip */ }
        }
    }

    private static void Extract(string resource, string target)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("missing resource " + resource);
        if (File.Exists(target) && new FileInfo(target).Length == stream.Length) return;

        var tmp = target + ".tmp";
        using (var output = File.Create(tmp)) stream.CopyTo(output);
        File.Move(tmp, target, overwrite: true);
        App.DevLog($"engine: released {Path.GetFileName(target)} ({stream.Length / 1024 / 1024} MB)");
    }

    // ===================== single file / single directory =====================

    public static async Task<EngineVerdict> ScanFileAsync(string path, CancellationToken ct)
    {
        // A single file used to run with no ceiling: a hung or extremely slow
        // engine pass on a huge image parked the page on an indeterminate bar
        // forever. Two minutes covers every PE the picker can realistically
        // target; past that the caller reports the timeout in words.
        var (lines, timedOut) = await RunAsync(path, ct, null, TimeSpan.FromMinutes(2)).ConfigureAwait(false);
        foreach (var line in lines)
        {
            if (line.StartsWith("Return:", StringComparison.OrdinalIgnoreCase))
            {
                var value = line["Return:".Length..].Trim();
                var score = lines.FirstOrDefault(l => l.StartsWith("Score:", StringComparison.OrdinalIgnoreCase))
                    ?.Split(':', 2).Last().Trim() ?? "-";
                return new EngineVerdict(path, value, score);
            }
        }
        if (timedOut) throw new TimeoutException("engine timed out on " + path);
        return new EngineVerdict(path, "Error", "-");
    }

    /// <summary>Scans one directory directly. Kept for callers that already own
    /// a small, bounded folder (a single USB directory). Whole-volume scans go
    /// through <see cref="ScanTreeAsync"/> instead.</summary>
    public static async Task<EngineBatch> ScanDirectoryAsync(string path,
        IProgress<string>? progress, IProgress<int>? count, CancellationToken ct)
    {
        var findings = new List<EngineVerdict>();
        var m = 0; var c = 0; var e = 0;
        var judged = 0;
        var root = Path.GetFullPath(path);

        void OnLine(string line)
        {
            if (ct.IsCancellationRequested) return;
            var parsed = ParseVerdictLine(line, root);
            if (parsed is null)
            {
                var summary = ParseSummary(line);
                if (summary is not null) { m = summary.Value.M; c = summary.Value.C; e = summary.Value.E; }
                return;
            }

            var v = parsed!;
            judged++;
            if (v.Malware) m++; else if (v.Clean) c++; else e++;
            if (v.Malware && findings.Count < 2000) findings.Add(v);
            count?.Report(judged);
            if (judged % 8 == 0) progress?.Report(v.File);
        }

        var lines = await RunAsync(path, ct, OnLine, null).ConfigureAwait(false);
        foreach (var line in lines.Lines)
        {
            var summary = ParseSummary(line);
            if (summary is not null) { m = summary.Value.M; c = summary.Value.C; e = summary.Value.E; }
        }
        count?.Report(judged);
        return new EngineBatch(m, c, e, findings);
    }

    // ===================== whole-tree scan =====================

    /// <summary>
    /// Scans a drive (or any folder) with a bounded, cancellable, real-progress
    /// pipeline. Returns absolute-path findings that are immediately actionable.
    /// </summary>
    public static async Task<EngineScanOutcome> ScanTreeAsync(string root,
        EngineScanOptions? options, IProgress<EngineScanProgress>? progress,
        CancellationToken ct)
    {
        var opt = options ?? new EngineScanOptions();
        // A caller-supplied zero/negative batch size otherwise makes the loop
        // below never advance. Keep the public options mutable, but enforce a
        // sane lower bound at the execution boundary.
        var batchSize = Math.Max(1, opt.BatchSize);

        // Hop to a worker thread FIRST. An async method runs synchronously on
        // the caller's thread until its first await — and the first await here
        // sits inside the batch loop, after the volume walk (up to the whole
        // enumeration budget) and the hard-link staging of batch one. Clicking
        // 全盘查杀 on the UI thread therefore froze the shell for the entire
        // enumeration, and Windows greyed the window out with 未响应.
        return await Task.Run(async () =>
        {
            // A whole-volume scan must never outlive its user: link the token
            // with a total budget so every stage below (staging included)
            // unwinds and reports partial findings when time runs out.
            using var totalCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (opt.TotalTimeout > TimeSpan.Zero) totalCts.CancelAfter(opt.TotalTimeout);
            ct = totalCts.Token;

        var findings = new List<EngineVerdict>();
        var checkedCount = 0;
        var threats = 0;
        var errors = 0;
        var skipped = 0;
        var timedOut = false;
        var truncated = false;
        var canceled = false;

        void Report(string phase, string current) => progress?.Report(
            new EngineScanProgress(checkedCount, 0, threats, current, phase));

        Report("prepare", root);

        // ---- 1. enumerate candidates (bounded, background-friendly) ----
        // ---- 1. enumerate candidates (bounded, background-friendly) ----
        // Report progress during the walk too: on a big volume this phase is
        // the longest stretch with nothing on screen, and a silent bar is what
        // users read as "frozen".
        var candidates = EnumerateCandidates(root, opt, ct, ref truncated, (dirs, files) =>
            progress?.Report(new EngineScanProgress(files, 0, threats,
                dirs + " dirs", "prepare")));
        var total = candidates.Count;
        progress?.Report(new EngineScanProgress(0, total, 0, root, "scan"));
        if (total == 0)
        {
            return new EngineScanOutcome(0, 0, 0, skipped, ct.IsCancellationRequested,
                false, truncated, findings);
        }

        // ---- 2. stage + scan in bounded batches ----
        var stagingRoots = new List<string>();
        try
        {
            foreach (var group in candidates
                         .GroupBy(f => Path.GetPathRoot(f) ?? "", StringComparer.OrdinalIgnoreCase))
            {
                if (ct.IsCancellationRequested) { canceled = true; break; }
                var volume = string.IsNullOrEmpty(group.Key) ? EngineDir : group.Key;
                var stagingRoot = Path.Combine(volume, ".SevenEndpointScan",
                    Guid.NewGuid().ToString("N")[..12]);
                try { Directory.CreateDirectory(stagingRoot); stagingRoots.Add(stagingRoot); }
                catch (Exception ex)
                {
                    App.DevLog("engine: staging root unavailable — " + ex.Message);
                    skipped += group.Count();
                    continue;
                }

                var list = group.ToList();
                for (var offset = 0; offset < list.Count; offset += batchSize)
                {
                    if (ct.IsCancellationRequested) { canceled = true; break; }
                    var batch = list.Skip(offset).Take(batchSize).ToList();
                    var batchIndex = offset / batchSize;
                    var batchDir = Path.Combine(stagingRoot, "b" + batchIndex);
                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var stageSw = Stopwatch.StartNew();
                    try
                    {
                        Directory.CreateDirectory(batchDir);
                        foreach (var orig in batch)
                        {
                            if (ct.IsCancellationRequested) { canceled = true; break; }
                            var staged = StageOne(orig, batchDir, map.Count, opt);
                            if (staged is null) { skipped++; continue; }
                            map[staged] = orig;
                            // Staging a few thousand links takes seconds; report
                            // it, or the bar sits frozen on "preparing" and the
                            // user reads the pause as a hang.
                            if (map.Count % 100 == 0)
                                progress?.Report(new EngineScanProgress(0, total, threats,
                                    map.Count + "/" + batch.Count, "stage"));
                        }
                    }
                    catch (Exception ex)
                    {
                        App.DevLog("engine: staging failed — " + ex.Message);
                        skipped += batch.Count - map.Count;
                    }
                    App.DevLog($"engine: batch b{batchIndex} staged {map.Count}/{batch.Count} links in {stageSw.ElapsedMilliseconds} ms");

                    if (ct.IsCancellationRequested) { TryDelete(batchDir); break; }
                    if (map.Count == 0) { TryDelete(batchDir); continue; }

                    // Full-disk runs emit one output line per file — 20k+
                    // candidates produce 20k+ progress posts, and each one is a
                    // dispatcher message that starves the UI thread ("not
                    // responding"). Throttle: report at most ~10 Hz, but always
                    // immediately for threats so findings stay live.
                    long lastReportTick = Stopwatch.GetTimestamp();
                    void OnLine(string line)
                    {
                        if (ct.IsCancellationRequested) return;
                        var raw = ParseVerdictLine(line, batchDir);
                        if (raw is null) return;
                        var name = Path.GetFileName(raw.File);
                        var absolute = map.TryGetValue(name, out var orig) ? orig : raw.File;
                        var v = new EngineVerdict(absolute, raw.Return, raw.Score);
                        // Use the value this increment produced, not a second
                        // read: OutputDataReceived fires on several pool threads
                        // and a later read can hand two callbacks the same count.
                        var c = Interlocked.Increment(ref checkedCount);
                        if (v.Malware)
                        {
                            var t = Interlocked.Increment(ref threats);
                            lock (findings)
                                if (findings.Count < opt.MaxFindings) findings.Add(v);
                            Interlocked.Exchange(ref lastReportTick, Stopwatch.GetTimestamp());
                            progress?.Report(new EngineScanProgress(c, total, t,
                                Path.GetFileName(absolute), "scan"));
                        }
                        else
                        {
                            if (v.Error) Interlocked.Increment(ref errors);
                            if (Stopwatch.GetTimestamp() - Interlocked.Read(ref lastReportTick)
                                >= Stopwatch.Frequency / 10)
                            {
                                Interlocked.Exchange(ref lastReportTick, Stopwatch.GetTimestamp());
                                progress?.Report(new EngineScanProgress(c, total,
                                    Volatile.Read(ref threats), Path.GetFileName(absolute), "scan"));
                            }
                        }
                    }

                    var batchSw = Stopwatch.StartNew();
                    var run = await RunAsync(batchDir, ct, OnLine, opt.BatchTimeout)
                        .ConfigureAwait(false);
                    App.DevLog($"engine: batch b{batchIndex} engine done in {batchSw.ElapsedMilliseconds} ms, {run.Lines.Count} lines, timedOut={run.TimedOut}");
                    if (run.TimedOut) timedOut = true;
                    TryDelete(batchDir);
                    if (timedOut || ct.IsCancellationRequested) { canceled = ct.IsCancellationRequested; break; }
                }
                if (timedOut || ct.IsCancellationRequested) break;
            }
        }
        finally
        {
            foreach (var dir in stagingRoots) TryDelete(dir);
        }

        return new EngineScanOutcome(Volatile.Read(ref checkedCount),
            Volatile.Read(ref threats), Volatile.Read(ref errors), skipped,
            canceled || ct.IsCancellationRequested, timedOut, truncated, findings);
        });
    }

    /// <summary>Creates a zero-copy hard link (or a bounded copy fallback) for
    /// one candidate inside the staging directory. Returns the staged FILE NAME
    /// that the engine will print, or null when the file cannot be staged.</summary>
    private static string? StageOne(string original, string batchDir, int index,
        EngineScanOptions opt)
    {
        var ext = Path.GetExtension(original);
        if (ext.Length > 8) ext = ext[..8];
        var name = index.ToString("D6") + ext;
        var target = Path.Combine(batchDir, name);
        try
        {
            if (CreateHardLink(target, original, IntPtr.Zero)) return name;
        }
        catch (Exception ex)
        {
            App.DevLog("engine: hard link unavailable — " + ex.Message);
        }

        // FAT32 / exFAT volumes and a handful of ACL-protected files refuse
        // hard links. Copying a small PE is cheap; anything bigger is skipped
        // rather than turning a scan into a multi-gigabyte file copy.
        try
        {
            var size = new FileInfo(original).Length;
            if (size > Math.Min(8L * 1024 * 1024, opt.MaxFileBytes)) return null;
            File.Copy(original, target, overwrite: true);
            return name;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Walks the target tree collecting PE candidates. Stops early on
    /// cancellation, on the candidate cap, or when the enumeration budget runs
    /// out, so a huge volume can never hold the UI hostage before scanning.</summary>
    private static List<string> EnumerateCandidates(string root, EngineScanOptions opt,
        CancellationToken ct, ref bool truncated, Action<int, int>? reportWalk = null)
    {
        var result = new List<string>();
        var stack = new Stack<string>();
        stack.Push(root);
        var sw = Stopwatch.StartNew();
        var visited = 0;
        var lastReport = 0;

        while (stack.Count > 0 && !ct.IsCancellationRequested)
        {
            // Periodic walk report: the caller can show "still alive" feedback
            // during the seconds-long enumeration of a big volume.
            if (reportWalk is not null && visited - lastReport >= 250)
            {
                lastReport = visited;
                reportWalk(visited, result.Count);
            }
            if (result.Count >= opt.MaxCandidates || sw.Elapsed > opt.EnumerationBudget)
            {
                truncated = true;
                break;
            }

            var dir = stack.Pop();
            visited++;
            if (!opt.IncludeSystemDirs && IsSystemDir(dir)) continue;

            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                    }
                    catch { continue; }
                    stack.Push(sub);
                }
            }
            catch { /* locked or ACL-blocked directory: keep walking */ }

            try
            {
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    if (ct.IsCancellationRequested) break;
                    if (result.Count >= opt.MaxCandidates) { truncated = true; break; }
                    // The budget must also bite inside one huge directory, not
                    // only between directories: a folder of 200k files would
                    // otherwise blow straight past it.
                    if ((visited & 0x3F) == 0 && sw.Elapsed > opt.EnumerationBudget)
                    {
                        truncated = true;
                        break;
                    }
                    if (IsPeCandidate(file, opt)) result.Add(file);
                    visited++;
                }
            }
            catch { /* same */ }
        }

        App.DevLog($"engine: enumerated {result.Count} candidates from {visited} dirs in {sw.ElapsedMilliseconds} ms");
        return result;
    }

    private static bool IsSystemDir(string dir)
    {
        var name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar));
        return SystemDirs.Contains(name);
    }

    private static bool IsPeCandidate(string path, EngineScanOptions opt)
    {
        var ext = Path.GetExtension(path);
        if (!string.IsNullOrEmpty(ext))
        {
            if (!PeExtensions.Contains(ext)) return false;
        }
        else if (!IncludeNoExtension)
        {
            return false;
        }

        try
        {
            var info = new FileInfo(path);
            if (info.Length < 2 || info.Length > opt.MaxFileBytes) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            Span<byte> head = stackalloc byte[2];
            return fs.Read(head) == 2 && head[0] == 0x4D && head[1] == 0x5A; // "MZ"
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) { App.DevLog("engine: cleanup failed — " + ex.Message); }
    }

    // ===================== engine process =====================

    /// <summary>Parses one "[Verdict] name | Score:x" line. Returns a verdict
    /// whose File is resolved against <paramref name="root"/>. Non-verdict lines
    /// (banners, the summary) return null.</summary>
    private static EngineVerdict? ParseVerdictLine(string line, string root)
    {
        if (line.Length < 5 || line[0] != '[') return null;
        var close = line.IndexOf(']');
        if (close <= 1) return null;
        var verdict = line[1..close].Trim();
        var rest = line[(close + 1)..].Trim();
        var bar = rest.LastIndexOf('|');
        var name = (bar > 0 ? rest[..bar] : rest).Trim();
        var scorePart = bar > 0 ? rest[(bar + 1)..].Trim() : "";
        var score = scorePart.StartsWith("Score:", StringComparison.OrdinalIgnoreCase)
            ? scorePart[6..].Trim() : "-";
        var absolute = Path.IsPathRooted(name) ? name : Path.Combine(root, name);
        return new EngineVerdict(absolute, verdict, score);
    }

    private static (int M, int C, int E)? ParseSummary(string line)
    {
        if (!line.Contains("Malware:", StringComparison.OrdinalIgnoreCase) ||
            !line.Contains("Clean:", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var parts = line.Split('|');
            return (int.Parse(parts[0].Split(':')[1].Trim()),
                    int.Parse(parts[1].Split(':')[1].Trim()),
                    int.Parse(parts[2].Split(':')[1].Trim()));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Runs the engine once. ArgumentList — not a hand-built quoted
    /// string — is what makes "C:\" arrive intact. The result carries the lines
    /// seen even when the run was cancelled or timed out, so callers can report
    /// partial findings instead of losing everything.</summary>
    private static async Task<(List<string> Lines, bool TimedOut)> RunAsync(
        string path, CancellationToken ct, Action<string>? onLine, TimeSpan? timeout)
    {
        var exe = ExePath ?? throw new InvalidOperationException("SevenEngine.exe is not available");
        var lines = new List<string>();
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        psi.ArgumentList.Add(path);

        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (s, e) =>
        {
            if (e.Data is null) return;
            lock (lines) lines.Add(e.Data);
            try { onLine?.Invoke(e.Data); }
            catch (Exception ex) { App.DevLog("engine: line handler — " + ex.Message); }
        };
        proc.ErrorDataReceived += (s, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) App.DevLog("engine: " + e.Data);
        };

        if (!proc.Start()) throw new InvalidOperationException("engine failed to start");
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var registration = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (Exception ex) { App.DevLog("engine: kill failed — " + ex.Message); }
        });

        var wait = proc.WaitForExitAsync(ct);
        var timedOut = false;
        if (timeout is TimeSpan budget)
        {
            using var delayCts = new CancellationTokenSource();
            var delay = Task.Delay(budget, delayCts.Token);
            var first = await Task.WhenAny(wait, delay).ConfigureAwait(false);
            if (first != wait)
            {
                timedOut = true;
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch (Exception ex) { App.DevLog("engine: kill failed — " + ex.Message); }
            }
            delayCts.Cancel();
        }

        try { await wait.ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            // WaitForExitAsync(ct) completes as soon as cancellation is requested,
            // before the kill callback necessarily finishes. Returning here used
            // to dispose Process while the engine was still emitting output. Give
            // the real process exit a short, uncancelled drain window; keep the
            // existing partial-result contract if an unkillable child outlives it.
            try
            {
                using var drainCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await proc.WaitForExitAsync(drainCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                App.DevLog("engine: cancellation drain timed out");
            }
            catch (Exception ex)
            {
                App.DevLog("engine: cancellation drain — " + ex.Message);
            }
        }

        // OutputDataReceived runs on a pool thread; give the last line a moment
        // to land after the process exits.
        await Task.Delay(25, CancellationToken.None).ConfigureAwait(false);
        lock (lines) return (new List<string>(lines), timedOut);
    }
}
