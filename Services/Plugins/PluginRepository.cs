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
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("files")] public List<string> Files { get; set; } = new();
    [JsonPropertyName("size")] public long Size { get; set; }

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
                return (idx, true);
            }
        }
        catch (Exception) { /* offline / rate-limited / 502: use the embedded copy */ }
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
}
