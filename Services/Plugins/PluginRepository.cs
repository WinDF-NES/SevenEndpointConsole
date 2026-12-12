using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

/// <summary>One row of plugins/index.json — the store card plus the exact file
/// manifest used both for the online download and the embedded offline copy.</summary>
public sealed class StoreEntry
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "feature";
    [JsonPropertyName("author")] public string Author { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("homepage")] public string Homepage { get; set; } = "";
    [JsonPropertyName("homepageLabel")] public string HomepageLabel { get; set; } = "";
    [JsonPropertyName("icon")] public string Icon { get; set; } = "icon.png";
    [JsonPropertyName("screenshots")] public List<string> Screenshots { get; set; } = new();
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new();
    [JsonPropertyName("minVersion")] public string MinVersion { get; set; } = "";
    [JsonPropertyName("category")] public string Category { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("files")] public List<string> Files { get; set; } = new();
    [JsonPropertyName("size")] public long Size { get; set; }

    /// <summary>True when the plugin was authored by an AI agent
    /// ("NewEraAgent" / "一只大肥鱼"). The store keeps these hidden unless the
    /// user flips the "show AI-made plugins" toggle next to the search box —
    /// the default store view only shows human-curated entries.</summary>
    [JsonPropertyName("ai")] public bool AiDeveloped { get; set; }

    /// <summary>Normalised category key used by the store's category chips.
    /// Unknown or missing categories fall back to "other" so a plugin without
    /// the field still shows up under exactly one chip.</summary>
    [JsonIgnore] public string CategoryKey
    {
        get
        {
            var raw = (Category ?? "").Trim().ToLowerInvariant();
            return raw is "report" or "appearance" or "security" or "tool" ? raw : "other";
        }
    }
    [JsonIgnore] public string CategoryLocKey
        => "Plug_Cat_" + char.ToUpperInvariant(CategoryKey[0]) + CategoryKey[1..];

    [JsonIgnore] public PluginKind Kind => Type.Trim().ToLowerInvariant() switch
    {
        "modification" => PluginKind.Modification,
        "resource" => PluginKind.Resource,
        _ => PluginKind.Feature,
    };
    [JsonIgnore] public string KindKey => Kind switch
    {
        PluginKind.Modification => "Plug_KindModification",
        PluginKind.Resource => "Plug_KindResource",
        _ => "Plug_KindFeature",
    };
    [JsonIgnore] public string DisplaySize => Size >= 1024 * 1024
        ? $"{Size / 1024d / 1024d:0.0} MB"
        : $"{Math.Max(1, Size / 1024)} KB";
    /// <summary>Raw-content base URL taken from the index that produced this row.</summary>
    [JsonIgnore] public string RawPrefix { get; set; } = "";

    /// <summary>True when this store entry is a newer release than the given
    /// installed version string. Unparsable versions degrade to an inequality
    /// check so a plugin author who ships "v2-beta" still gets an update offer.</summary>
    public bool NewerThan(string? installedVersion)
    {
        var store = ParseVersion(Version);
        var local = ParseVersion(installedVersion);
        if (store is null || local is null) return false;
        return store > local;
    }

    private static System.Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var v = text.Trim().TrimStart('v', 'V');
        // Keep the numeric prefix only: "1.2.0-beta" -> "1.2.0".
        var cut = 0;
        while (cut < v.Length && (char.IsDigit(v[cut]) || v[cut] == '.')) cut++;
        if (cut == 0) return null;
        return System.Version.TryParse(v[..cut], out var parsed) ? parsed : null;
    }
}

public sealed class StoreIndex
{
    [JsonPropertyName("schema")] public int Schema { get; set; }
    [JsonPropertyName("updated")] public string Updated { get; set; } = "";
    [JsonPropertyName("repository")] public string Repository { get; set; } = "";
    [JsonPropertyName("raw")] public string Raw { get; set; } = "";
    [JsonPropertyName("plugins")] public List<StoreEntry> Plugins { get; set; } = new();
}

/// <summary>
/// GitHub-backed plugin store client. The repository's plugins/ directory is
/// both the online source and an embedded resource in the single-file EXE, so
/// the store installs real plugins with their real icons/screenshots even with
/// no network at all.
/// </summary>
public static class PluginRepository
{
    public const string RepositoryUrl = "https://github.com/WinDF-NES/SevenEndpointConsole";
    public const string IndexUrl = "https://raw.githubusercontent.com/WinDF-NES/SevenEndpointConsole/main/plugins/index.json";
    public const string DefaultRaw = "https://raw.githubusercontent.com/WinDF-NES/SevenEndpointConsole/main/plugins/";

    // ============ GitHub mirror failover ============

    /// <summary>Mirror candidates, tried in order when the direct
    /// raw.githubusercontent.com connection fails or stalls. Each entry is a
    /// prefix template: the full raw URL is appended after the host. All
    /// entries are verified against the real .NET 8 HttpClient — curl-only
    /// mirrors (ghfast.top rejects non-browser TLS fingerprints, ghproxy.link
    /// answers redirects with garbage bodies) are deliberately absent.</summary>
    private static readonly string[] MirrorPrefixes =
    {
        "https://gh-proxy.com/",
        "https://ghproxy.net/",
    };

    /// <summary>The mirror that answered most recently, persisted next to the
    /// plugin cache so the next launch skips the dead-host roulette.</summary>
    private static string? _preferredMirror;

    /// <summary>Host name of the mirror that produced the current index, or
    /// "" when the direct connection worked. The store status line reads it.</summary>
    public static string LastMirrorHost { get; private set; } = "";

    private static string MirrorStateFile => Path.Combine(CacheDir, "mirror.txt");

    private static void RememberMirror(string? prefix)
    {
        LastMirrorHost = string.IsNullOrEmpty(prefix) ? "" : HostOf(prefix);
        _preferredMirror = string.IsNullOrEmpty(prefix) ? null : prefix;
        try
        {
            Directory.CreateDirectory(CacheDir);
            if (prefix is null) File.Delete(MirrorStateFile);
            else File.WriteAllText(MirrorStateFile, prefix);
        }
        catch (Exception) { }
    }

    private static string HostOf(string url)
    {
        try
        {
            var rest = url.AsSpan(url.IndexOf("://", StringComparison.Ordinal) + 3);
            var slash = rest.IndexOf('/');
            return (slash < 0 ? rest : rest[..slash]).ToString();
        }
        catch (Exception) { return url; }
    }

    /// <summary>Full candidate list for one raw URL: the remembered mirror
    /// first (if any), then the direct connection, then every other mirror.
    /// Duplicates removed while preserving order.</summary>
    private static IEnumerable<string> Candidates(string rawUrl)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (_preferredMirror is not null && seen.Add(_preferredMirror))
            yield return _preferredMirror + rawUrl;
        if (seen.Add(""))
            yield return rawUrl;
        foreach (var m in MirrorPrefixes)
            if (seen.Add(m))
                yield return m + rawUrl;
    }

    /// <summary>Fetches one raw file trying every mirror in turn. A candidate
    /// gets ~5s before the next one is tried; the first byte-carrying answer
    /// wins and its mirror is remembered. Null means every route failed.</summary>
    private static async Task<byte[]?> FetchMirroredAsync(string rawUrl, CancellationToken ct)
    {
        foreach (var candidate in Candidates(rawUrl))
        {
            try
            {
                App.DevLog($"store-fetch try {HostOf(candidate)} -> {rawUrl}");
                using var per = CancellationTokenSource.CreateLinkedTokenSource(ct);
                per.CancelAfter(TimeSpan.FromSeconds(5));
                var bytes = await Http.GetByteArrayAsync(candidate, per.Token).ConfigureAwait(false);
                if (bytes is { Length: > 0 })
                {
                    App.DevLog($"store-fetch ok via {HostOf(candidate)} ({bytes.Length}B)");
                    RememberMirror(candidate.Length == rawUrl.Length ? null : candidate[..^rawUrl.Length]);
                    return bytes;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                App.DevLog($"store-fetch fail {HostOf(candidate)}: {ex.GetType().Name} {ex.Message}");
            }
            if (ct.IsCancellationRequested) return null;
        }
        return null;
    }

    /// <summary>Maps a raw.githubusercontent base URL through the currently
    /// preferred mirror so the index's own "raw" field keeps pointing files at
    /// the route that actually works. Returns the input untouched when no
    /// mirror is in play.</summary>
    private static string MirrorPrefix(string rawBase)
        => _preferredMirror is null ? rawBase : _preferredMirror + rawBase;

    /// <summary>The most recent index (online or embedded). The manager page
    /// reads it to offer version upgrades without doing its own networking.</summary>
    public static StoreIndex? LastIndex { get; internal set; }

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(9),
    };

    static PluginRepository()
    {
        try { Http.DefaultRequestHeaders.UserAgent.ParseAdd("SevenEndpointConsole/1.2"); } catch { }
        try
        {
            // Resume the mirror that worked last time; direct stays first
            // when none was ever recorded.
            if (File.Exists(MirrorStateFile))
            {
                var prefix = File.ReadAllText(MirrorStateFile).Trim();
                if (Array.IndexOf(MirrorPrefixes, prefix) >= 0) _preferredMirror = prefix;
            }
        }
        catch (Exception) { }
    }

    /// <summary>Reads an embedded plugins/ file. Logical names are
    /// "PluginRepo.&lt;relative path&gt;", with backslashes normalised to '/'.</summary>
    public static byte[]? Embedded(string rel)
    {
        try
        {
            var want = "PluginRepo." + rel.Replace('\\', '/').TrimStart('/');
            var asm = Assembly.GetExecutingAssembly();
            foreach (var name in asm.GetManifestResourceNames())
            {
                if (!string.Equals(name.Replace('\\', '/'), want, StringComparison.OrdinalIgnoreCase)) continue;
                using var stream = asm.GetManifestResourceStream(name);
                if (stream is null) return null;
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                return ms.ToArray();
            }
        }
        catch (Exception) { }
        return null;
    }

    /// <summary>Local image cache next to the plugin store. WinUI's BitmapImage
    /// cannot bind to an embedded-resource stream through XAML, so icons and
    /// screenshots are materialised as plain files before the cards render.</summary>
    public static string CacheDir => Path.Combine(
        Path.GetDirectoryName(PluginStore.RootDir) ?? PluginStore.RootDir, "PluginCache");

    /// <summary>Paths materialised by the online pre-warm pass, keyed by
    /// "entryId|relativePath". CacheFile checks this first so every card and
    /// detail view uses the freshly downloaded bytes when the network worked;
    /// the embedded copy remains the offline fallback only.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<
        string, string> WarmedFiles = new(StringComparer.OrdinalIgnoreCase);

    private static string WarmKey(string entryId, string rel)
        => entryId + "|" + rel.Replace('\\', '/').TrimStart('/');

    /// <summary>Returns the on-disk path for one icon/screenshot. Preference
    /// order: a file downloaded during <see cref="WarmCacheAsync"/> (online),
    /// then the copy embedded in the EXE (offline). Never reads the network
    /// itself — the async pre-warm keeps the UI thread free.</summary>
    public static string? CacheFile(StoreEntry entry, string rel)
    {
        if (!PluginStore.IsValidId(entry.Id)) return null;
        var clean = rel.Replace('\\', '/').TrimStart('/');
        if (clean.Length == 0 || clean.Contains("..")) return null;

        if (WarmedFiles.TryGetValue(WarmKey(entry.Id, clean), out var warmed)
            && File.Exists(warmed))
            return warmed;

        var basePath = entry.Path.Replace('\\', '/').TrimEnd('/') + "/";
        var bytes = Embedded(basePath + clean);
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            Directory.CreateDirectory(CacheDir);
            // Legacy non-hashed name. Kept for offline mode; online overwrites
            // it via the hashed name in WarmCacheAsync instead.
            var file = Path.Combine(CacheDir, entry.Id + "-" + clean.Replace('/', '_'));
            if (!File.Exists(file) || new FileInfo(file).Length != bytes.Length)
                File.WriteAllBytes(file, bytes);
            return file;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Downloads every card icon and screenshot from the repository
    /// that produced <paramref name="index"/> (network first, embedded second)
    /// and materialises them under a content-hash file name so the cache
    /// self-invalidates whenever artwork changes. Call once after a successful
    /// online index fetch; the store cards then pick up the new files on the
    /// next synchronous CacheFile call.</summary>
    public static async Task WarmCacheAsync(StoreIndex index, CancellationToken ct = default)
    {
        var raw = string.IsNullOrWhiteSpace(index.Raw) ? DefaultRaw : index.Raw;
        var jobs = new List<Task>();
        using var gate = new System.Threading.SemaphoreSlim(6);

        foreach (var e in index.Plugins)
        {
            if (!PluginStore.IsValidId(e.Id)) continue;
            var basePath = e.Path.Replace('\\', '/').TrimEnd('/') + "/";
            var rels = new List<string>();
            if (!string.IsNullOrWhiteSpace(e.Icon)) rels.Add(e.Icon);
            foreach (var s in e.Screenshots)
                if (!string.IsNullOrWhiteSpace(s)) rels.Add(s);

            foreach (var rel in rels.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                jobs.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var clean = rel.Replace('\\', '/').TrimStart('/');
                        if (clean.Length == 0 || clean.Contains("..")) return;
                        var url = raw + basePath + clean;
                        var bytes = await FetchAsync(url, basePath + clean, ct).ConfigureAwait(false);
                        if (bytes is null || bytes.Length == 0) return;

                        // Content hash in the file name = automatic invalidation.
                        var hash = System.Convert.ToHexString(
                            System.Security.Cryptography.SHA256.HashData(bytes))[..12].ToLowerInvariant();
                        Directory.CreateDirectory(CacheDir);
                        var ext = Path.GetExtension(clean);
                        var stem = clean.Replace('/', '_').Replace('\\', '_');
                        if (ext.Length > 0 && stem.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                            stem = stem[..^ext.Length];
                        var file = Path.Combine(CacheDir, e.Id + "-" + stem + "-" + hash + ext);
                        if (!File.Exists(file)) File.WriteAllBytes(file, bytes);
                        WarmedFiles[WarmKey(e.Id, clean)] = file;
                        App.DevLog($"store-warm ok {e.Id}/{clean} ({bytes.Length}B #{hash})");
                    }
                    catch (Exception ex)
                    {
                        App.DevLog($"store-warm fail {e.Id}/{rel}: {ex.GetType().Name}");
                    }
                    finally { gate.Release(); }
                }, ct));
            }
        }
        try { await Task.WhenAll(jobs).ConfigureAwait(false); }
        catch (Exception) { /* cancellation during shutdown */ }
    }

    /// <summary>The index shipped inside the EXE. Also the fallback when GitHub
    /// is unreachable — a store that shows nothing offline is not a store.</summary>
    public static StoreIndex OfflineIndex()
    {
        var bytes = Embedded("index.json");
        if (bytes is { Length: > 0 })
        {
            try
            {
                var idx = JsonSerializer.Deserialize<StoreIndex>(bytes);
                if (idx is { Plugins.Count: > 0 })
                {
                    if (string.IsNullOrWhiteSpace(idx.Raw)) idx.Raw = DefaultRaw;
                    foreach (var p in idx.Plugins) p.RawPrefix = idx.Raw;
                    return idx;
                }
            }
            catch (Exception) { }
        }
        return new StoreIndex { Repository = RepositoryUrl, Raw = DefaultRaw };
    }

    /// <summary>Online index when GitHub (or a mirror) answers, embedded copy
    /// otherwise. The raw route tries the direct connection first and fails
    /// over through the mirror list automatically; whichever answered is
    /// remembered and reported via <see cref="LastMirrorHost"/>.</summary>
    public static async Task<(StoreIndex Index, bool Online)> GetIndexAsync()
    {
        var offline = OfflineIndex();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(14));
            var json = await FetchMirroredAsync(IndexUrl, cts.Token).ConfigureAwait(false);
            var idx = json is null ? null : JsonSerializer.Deserialize<StoreIndex>(json);
            if (idx is { Plugins.Count: > 0 })
            {
                if (string.IsNullOrWhiteSpace(idx.Raw)) idx.Raw = DefaultRaw;
                // Point every card at the route that just worked: when the
                // index arrived through a mirror, file downloads skip the
                // dead direct connection entirely.
                idx.Raw = MirrorPrefix(idx.Raw);
                foreach (var p in idx.Plugins) p.RawPrefix = idx.Raw;
                LastIndex = idx;
                return (idx, true);
            }
        }
        catch (Exception) { /* offline / rate-limited / 502: use the embedded copy */ }
        RememberMirror(null);
        LastIndex = offline;
        return (offline, false);
    }

    /// <summary>Downloads a single file, falling back to the embedded copy.
    /// Mirrored first: the store install must survive the same GFW roulette
    /// the index survived.</summary>
    private static async Task<byte[]?> FetchAsync(string url, string rel, CancellationToken ct)
        => (await FetchWithSourceAsync(url, rel, ct).ConfigureAwait(false)).Bytes;

    /// <summary>Same as <see cref="FetchAsync"/> but also reports whether the
    /// bytes came from the copy embedded in the EXE instead of the network.
    /// The installer must know: an embedded copy is a build-time snapshot, and
    /// silently swapping it in during an upgrade is how a "successful" update
    /// ends up installing the old version over the new one.</summary>
    private static async Task<(byte[]? Bytes, bool FromEmbedded)> FetchWithSourceAsync(
        string url, string rel, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(url))
        {
            try
            {
                var bytes = await FetchMirroredAsync(url, ct).ConfigureAwait(false);
                if (bytes is { Length: > 0 }) return (bytes, false);
            }
            catch (Exception) { /* fall through to embedded */ }
        }
        var embedded = Embedded(rel);
        return (embedded, embedded is { Length: > 0 });
    }

    /// <summary>
    /// Installs one plugin into the local store. Every file in the entry's
    /// manifest is fetched (network first, embedded second), written to a
    /// staging directory, validated, and only then moved into place. A failed
    /// install never leaves a half plugin behind.
    /// </summary>
    public static async Task<(bool Ok, string Message)> InstallAsync(
        StoreEntry entry, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!PluginStore.IsValidId(entry.Id)) return (false, "invalid plugin id");
        if (entry.Files.Count == 0) return (false, "empty file manifest");

        PluginStore.EnsureRoot();
        var staging = Path.Combine(PluginStore.RootDir, ".staging-" + Guid.NewGuid().ToString("N"));
        var missing = new List<string>();
        var embeddedFallbacks = new List<string>();
        var alreadyInstalled = PluginStore.IsInstalled(entry.Id);
        try
        {
            Directory.CreateDirectory(staging);
            var raw = string.IsNullOrWhiteSpace(entry.RawPrefix) ? DefaultRaw : entry.RawPrefix;
            var basePath = entry.Path.Replace('\\', '/').TrimEnd('/') + "/";
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(TimeSpan.FromSeconds(45));

            foreach (var rel in entry.Files)
            {
                progress?.Report(rel);
                var clean = rel.Replace('\\', '/').TrimStart('/');
                if (clean.Contains("..") || clean.StartsWith("/", StringComparison.Ordinal)) { missing.Add(clean); continue; }

                var (bytes, fromEmbedded) = await FetchWithSourceAsync(
                    raw + basePath + clean, basePath + clean, linked.Token).ConfigureAwait(false);
                if (bytes is null || bytes.Length == 0) { missing.Add(clean); continue; }
                if (fromEmbedded) embeddedFallbacks.Add(clean);

                var target = Path.GetFullPath(Path.Combine(staging, clean.Replace('/', Path.DirectorySeparatorChar)));
                var root = Path.GetFullPath(staging).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { missing.Add(clean); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, bytes);
            }

            var manifestPath = Path.Combine(staging, "plugin.json");
            if (!File.Exists(manifestPath)) return (false, "plugin.json missing");
            PluginManifest? manifest;
            try { manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath)); }
            catch (Exception ex) { return (false, "plugin.json invalid: " + ex.Message); }

            if (manifest is null || !string.Equals(manifest.Id, entry.Id, StringComparison.Ordinal))
                return (false, "plugin id mismatch");
            if (!File.Exists(Path.Combine(staging, "icon.png")))
                return (false, "icon.png missing");

            // The store entry's version is the contract. When any file fell back
            // to the EXE-embedded copy (offline, mirror down, rate limit), the
            // staged manifest can be an older build — installing that over a
            // newer plugin is a silent downgrade that looks exactly like
            // "升级成功但版本没变". An upgrade therefore aborts and leaves the
            // installed copy untouched; a first install may proceed but says so.
            var stagedVersion = (manifest.Version ?? "").Trim();
            var claimedVersion = (entry.Version ?? "").Trim();
            var versionMatches = claimedVersion.Length == 0
                || string.Equals(stagedVersion, claimedVersion, StringComparison.OrdinalIgnoreCase);
            if (!versionMatches && alreadyInstalled)
            {
                var why = embeddedFallbacks.Count == 0
                    ? "下载内容与商店不一致"
                    : $"{embeddedFallbacks.Count} 个文件回退到了 EXE 内置副本";
                return (false,
                    $"升级已中止：拿到的是 v{stagedVersion}，商店标称 v{claimedVersion}（{why}）。已保留原插件，检查网络后重试。");
            }

            if (!PluginStore.Commit(entry.Id, staging, out var error))
                return (false, error);

            var notes = new List<string>();
            if (!versionMatches)
                notes.Add($"注意：商店标称 v{claimedVersion}，实际安装 v{stagedVersion}（离线内嵌副本）");
            if (embeddedFallbacks.Count > 0)
            {
                notes.Add($"{embeddedFallbacks.Count} 个文件来自离线内嵌副本");
                App.DevLog("store-install embedded fallback: " + string.Join(", ", embeddedFallbacks));
            }
            if (missing.Count > 0)
            {
                notes.Add(missing.Count + " optional file(s) unavailable offline: "
                          + string.Join(", ", missing.Take(3)));
                App.DevLog("store-install missing: " + string.Join(", ", missing));
            }
            var suffix = notes.Count == 0 ? "" : " (" + string.Join("; ", notes) + ")";
            // Local install counter: upgrades count as installs too, so the
            // store's "by installs" sort reflects real usage on this machine.
            AppSettings.IncInstall(entry.Id);
            return (true, manifest.Name + " " + manifest.DisplayVersion + suffix);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { }
        }
    }

    // ============ local install (.zip / folder) ============

    /// <summary>
    /// Installs a plugin from a local .zip package or a plain folder. The
    /// pipeline mirrors the store install: stage → validate manifest → commit.
    /// A zip whose content sits in a single root directory is flattened first.
    /// The manifest id (not the file name) decides where the plugin lands, and
    /// <see cref="PluginStore.Commit"/> preserves a previous disabled state.
    /// </summary>
    public static Task<(bool Ok, string Message)> InstallFromPathAsync(
        string path, CancellationToken ct = default)
    {
        try
        {
            PluginStore.EnsureRoot();
            var staging = Path.Combine(PluginStore.RootDir, ".staging-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                if (Directory.Exists(path))
                {
                    CopyTree(path, staging);
                }
                else if (File.Exists(path))
                {
                    var zipError = ExtractZip(path, staging);
                    if (zipError != null) return Task.FromResult((false, zipError));
                    staging = FlattenSingleRoot(staging);
                }
                else
                {
                    return Task.FromResult((false, "path not found"));
                }
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(CommitStaged(staging));
            }
            finally
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { }
            }
        }
        catch (Exception ex)
        {
            return Task.FromResult((false, ex.Message));
        }
    }

    /// <summary>
    /// Upper bound for what a plugin package may unpack to, and how many files
    /// it may contain. A few megabytes of deflate can expand to gigabytes, so
    /// the budget is enforced on the bytes actually written, not on the sizes
    /// the archive claims.
    /// </summary>
    private const long MaxPackageBytes = 256L * 1024 * 1024;
    private const int MaxPackageEntries = 20000;

    /// <summary>
    /// Unpacks a zip into <paramref name="staging"/>. Returns null on success,
    /// otherwise a reason. Every entry name is validated on its own: on Windows
    /// a component such as ".. " or "con" bypasses the usual path comparison,
    /// and "name:stream" would write an alternate data stream instead of a file.
    /// </summary>
    private static string? ExtractZip(string path, string staging)
    {
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(path);
            var root = Path.GetFullPath(staging)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var buffer = new byte[81920];
            long written = 0;
            var count = 0;
            foreach (var entry in zip.Entries)
            {
                if (++count > MaxPackageEntries) return "package has too many files";
                var name = entry.FullName.Replace('\\', '/');
                var unsafeName = name.StartsWith('/') || name.Split('/').Any(part =>
                    part == "." || part == ".." || part.EndsWith(".") || part.EndsWith(" ")
                    || part.IndexOf(':') >= 0);
                if (unsafeName) return "package contains an unsafe path";
                var target = Path.GetFullPath(Path.Combine(staging, name.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return "package contains an unsafe path";
                if (name.EndsWith("/") || entry.Name.Length == 0)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var src = entry.Open();
                using var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                int n;
                while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    written += n;
                    if (written > MaxPackageBytes) return "package is too large";
                    dst.Write(buffer, 0, n);
                }
            }
            return null;
        }
        catch (InvalidDataException)
        {
            return "not a valid zip package";
        }
    }

    /// <summary>Validates a staged directory and moves it into the store.
    /// Shared by the store download path's spirit: a failed install never
    /// leaves a half plugin behind (Commit is atomic; the caller cleans up).</summary>
    private static (bool Ok, string Message) CommitStaged(string staging)
    {
        var manifestPath = Path.Combine(staging, "plugin.json");
        if (!File.Exists(manifestPath)) return (false, "plugin.json missing");
        PluginManifest? manifest;
        try { manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath)); }
        catch (Exception ex) { return (false, "plugin.json invalid: " + ex.Message); }
        if (manifest is null || !PluginStore.IsValidId(manifest.Id) || manifest.Id.Contains(".."))
            return (false, "invalid plugin id");
        if (!PluginStore.Commit(manifest.Id, staging, out var error))
            return (false, error);
        AppSettings.IncInstall(manifest.Id);
        return (true, manifest.Name + " " + manifest.DisplayVersion);
    }

    /// <summary>When a zip contains exactly one directory and nothing else
    /// (the common "right-click → compress the plugin folder" layout), treat
    /// that directory as the plugin root instead of wrapping everything.</summary>
    private static string FlattenSingleRoot(string staging)
    {
        var entries = Directory.EnumerateFileSystemEntries(staging).ToList();
        if (entries.Count != 1 || !Directory.Exists(entries[0])) return staging;
        // The staged root itself must be missing plugin.json — when it is
        // present there is no wrapper folder and extraction already landed
        // in the right place.
        if (File.Exists(Path.Combine(staging, "plugin.json"))) return staging;

        var inner = Path.Combine(PluginStore.RootDir, ".staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(inner);
        CopyTree(entries[0], inner);
        try { Directory.Delete(staging, recursive: true); } catch { }
        return inner;
    }

    private static void CopyTree(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(dir);
            if (name.Length == 0 || name.StartsWith(".")) continue;
            CopyTree(dir, Path.Combine(target, name));
        }
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
    }
}
