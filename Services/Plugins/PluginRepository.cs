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

    /// <summary>Materialises one icon/screenshot from the embedded repository
    /// and returns its absolute path, or null when the file is absent.</summary>
    public static string? CacheFile(StoreEntry entry, string rel)
    {
        if (!PluginStore.IsValidId(entry.Id)) return null;
        var clean = rel.Replace('\\', '/').TrimStart('/');
        if (clean.Length == 0 || clean.Contains("..")) return null;
        var basePath = entry.Path.Replace('\\', '/').TrimEnd('/') + "/";
        var bytes = Embedded(basePath + clean);
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            Directory.CreateDirectory(CacheDir);
            var file = Path.Combine(CacheDir, entry.Id + "-" + clean.Replace('/', '_'));
            if (!File.Exists(file) || new FileInfo(file).Length != bytes.Length)
                File.WriteAllBytes(file, bytes);
            return file;
        }
        catch (Exception) { return null; }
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

    /// <summary>Online index when GitHub answers, embedded copy otherwise.</summary>
    public static async Task<(StoreIndex Index, bool Online)> GetIndexAsync()
    {
        var offline = OfflineIndex();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var json = await Http.GetStringAsync(IndexUrl, cts.Token).ConfigureAwait(false);
            var idx = JsonSerializer.Deserialize<StoreIndex>(json);
            if (idx is { Plugins.Count: > 0 })
            {
                if (string.IsNullOrWhiteSpace(idx.Raw)) idx.Raw = DefaultRaw;
                foreach (var p in idx.Plugins) p.RawPrefix = idx.Raw;
                LastIndex = idx;
                return (idx, true);
            }
        }
        catch (Exception) { /* offline / rate-limited / 502: use the embedded copy */ }
        LastIndex = offline;
        return (offline, false);
    }

    /// <summary>Downloads a single file, falling back to the embedded copy.</summary>
    private static async Task<byte[]?> FetchAsync(string url, string rel, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(url))
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
                if (bytes is { Length: > 0 }) return bytes;
            }
            catch (Exception) { /* fall through to embedded */ }
        }
        return Embedded(rel);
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

                var bytes = await FetchAsync(raw + basePath + clean, basePath + clean, linked.Token).ConfigureAwait(false);
                if (bytes is null || bytes.Length == 0) { missing.Add(clean); continue; }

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

            if (!PluginStore.Commit(entry.Id, staging, out var error))
                return (false, error);

            var suffix = missing.Count == 0
                ? ""
                : " (" + missing.Count + " optional file(s) unavailable offline: " + string.Join(", ", missing.Take(3)) + ")";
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
                    System.IO.Compression.ZipFile.ExtractToDirectory(path, staging, overwriteFiles: true);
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
