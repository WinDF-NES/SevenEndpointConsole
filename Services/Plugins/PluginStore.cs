using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SevenEndpoint.Console.Services;

/// <summary>The three plugin classes exposed in the store. Feature adds a page,
/// Modification overlays the host's front/back end, Resource contributes data
/// (rule packs, themes, language packs) that is merged, never overwritten.</summary>
public enum PluginKind
{
    Feature,
    Modification,
    Resource,
}

/// <summary>plugin.json — the metadata file every plugin directory must carry.</summary>
public sealed class PluginManifest
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "1.0.0";
    [JsonPropertyName("author")] public string Author { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "feature";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("homepage")] public string Homepage { get; set; } = "";
    [JsonPropertyName("homepageLabel")] public string HomepageLabel { get; set; } = "";
    [JsonPropertyName("icon")] public string Icon { get; set; } = "icon.png";
    /// <summary>Optional sidebar glyph for the injected rail row: a single
    /// Segoe Fluent Icons character (or any other font glyph / emoji). Empty
    /// falls back to the plugin's icon.png, then to the stock globe glyph.</summary>
    [JsonPropertyName("navIcon")] public string NavIcon { get; set; } = "";
    [JsonPropertyName("screenshots")] public List<string> Screenshots { get; set; } = new();
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new();
    [JsonPropertyName("minVersion")] public string MinVersion { get; set; } = "";
    [JsonPropertyName("entry")] public string Entry { get; set; } = "";

    /// <summary>Local install directory. Never serialised.</summary>
    [JsonIgnore] public string Root { get; set; } = "";
    /// <summary>False when a ".disabled" marker sits in the directory. The
    /// marker is a plain file so the crash recovery app — a separate process
    /// with its own settings — can toggle it without sharing a config store.</summary>
    [JsonIgnore] public bool Enabled { get; set; } = true;

    [JsonIgnore] public PluginKind Kind => Type?.Trim().ToLowerInvariant() switch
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

    [JsonIgnore] public string IconPath => SafePath(Icon);
    [JsonIgnore] public string[] ScreenshotPaths => Screenshots.Select(SafePath).Where(p => p.Length > 0).ToArray();
    [JsonIgnore] public string DisplayVersion => "v" + Version;
    [JsonIgnore] public string DisplayTags => Tags.Count == 0 ? "" : string.Join(" · ", Tags.Take(3));

    private string SafePath(string? rel)
    {
        if (string.IsNullOrWhiteSpace(rel)) return "";
        var full = Path.GetFullPath(Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar)));
        var root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : "";
    }
}

/// <summary>
/// The on-disk plugin store. Pure .NET with no WinUI dependency so the crash
/// recovery app can link the same file and manage plugins from outside the
/// (possibly broken) main process.
/// </summary>
public static class PluginStore
{
    /// <summary>%LOCALAPPDATA%\SevenEndpoint\Plugins</summary>
    public static readonly string RootDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SevenEndpoint", "Plugins");

    private const string Marker = ".disabled";
    private static readonly Regex IdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{1,63}$", RegexOptions.Compiled);

    public static bool IsValidId(string? id)
        => !string.IsNullOrEmpty(id)
           && IdPattern.IsMatch(id)
           && !id.Contains("..")
           && !id.Contains(Path.DirectorySeparatorChar)
           && !id.Contains(Path.AltDirectorySeparatorChar);

    public static void EnsureRoot() => Directory.CreateDirectory(RootDir);

    public static bool IsInstalled(string? id)
        => IsValidId(id) && Directory.Exists(Path.Combine(RootDir, id!));

    /// <summary>Reads every installed plugin. A directory with a corrupt or
    /// missing manifest is still returned as a disabled placeholder so the
    /// recovery environment can delete it instead of silently hiding it.</summary>
    public static List<PluginManifest> Scan()
    {
        var list = new List<PluginManifest>();
        try
        {
            EnsureRoot();
            foreach (var dir in Directory.EnumerateDirectories(RootDir)
                         .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
            {
                var id = Path.GetFileName(dir);
                if (!IsValidId(id)) continue;
                var manifestPath = Path.Combine(dir, "plugin.json");
                PluginManifest? m = null;
                try
                {
                    if (File.Exists(manifestPath))
                        m = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestPath));
                }
                catch { /* broken manifest: fall through to the placeholder */ }

                if (m is null || !IsValidId(m.Id) || !string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    m = new PluginManifest
                    {
                        Id = id,
                        Name = id,
                        Version = "?",
                        Author = "—",
                        Type = "feature",
                        Description = "plugin.json is missing or unreadable",
                    };
                }

                m.Root = dir;
                m.Enabled = !File.Exists(Path.Combine(dir, Marker));
                list.Add(m);
            }
        }
        catch (Exception) { /* volume unavailable: empty list */ }
        return list;
    }

    /// <summary>Enables/disables by writing or removing the marker file. The
    /// write is atomic (GUID temp + move) so a killed process cannot leave a
    /// half-written marker that flips state on the next launch.</summary>
    public static bool SetEnabled(string? id, bool enabled)
    {
        if (!IsValidId(id) || !Directory.Exists(Path.Combine(RootDir, id!))) return false;
        var marker = Path.Combine(RootDir, id!, Marker);
        try
        {
            if (!enabled)
            {
                var tmp = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tmp, "disabled by user / recovery environment");
                File.Move(tmp, marker, overwrite: true);
            }
            else if (File.Exists(marker))
            {
                File.Delete(marker);
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Deletes exactly one validated plugin directory. No wildcard
    /// and no recursive parent wipe: the id is checked against the id regex and
    /// the resolved path is asserted to stay inside RootDir.</summary>
    public static bool Delete(string? id)
    {
        if (!IsValidId(id)) return false;
        var dir = Path.GetFullPath(Path.Combine(RootDir, id!));
        var root = Path.GetFullPath(RootDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!dir.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(dir)) return false;
        try
        {
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Reads a text file inside a plugin directory with a strict
    /// path-traversal guard. Returns null when missing or escaping the root.</summary>
    public static string? ReadText(string? id, string rel)
    {
        if (!IsValidId(id) || string.IsNullOrWhiteSpace(rel)) return null;
        try
        {
            var full = Path.GetFullPath(Path.Combine(RootDir, id!, rel.Replace('/', Path.DirectorySeparatorChar)));
            var root = Path.GetFullPath(Path.Combine(RootDir, id!)).TrimEnd(Path.DirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;
            return File.ReadAllText(full);
        }
        catch (Exception) { return null; }
    }

    /// <summary>All files under a plugin's body/rules directory, guarded the
    /// same way as ReadText. Used by the runtime to merge resource plugins.</summary>
    public static string[] RuleFiles(string? id)
    {
        if (!IsValidId(id)) return Array.Empty<string>();
        try
        {
            var dir = Path.GetFullPath(Path.Combine(RootDir, id!, "body", "rules"));
            var root = Path.GetFullPath(Path.Combine(RootDir, id!)).TrimEnd(Path.DirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
            return Directory.Exists(dir) && dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? Directory.EnumerateFiles(dir, "*.txt").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();
        }
        catch (Exception) { return Array.Empty<string>(); }
    }

    /// <summary>Installs a staged directory as a plugin, preserving a previous
    /// disabled state so a repair/reinstall does not silently re-enable a plugin
    /// the recovery environment switched off.</summary>
    public static bool Commit(string? id, string stagingDir, out string error)
    {
        error = "";
        if (!IsValidId(id)) { error = "invalid plugin id"; return false; }
        string? freshDir = null;
        string? targetDir = null;
        try
        {
            EnsureRoot();
            var target = Path.Combine(RootDir, id!);
            targetDir = target;
            var wasDisabled = Directory.Exists(target) && File.Exists(Path.Combine(target, Marker));
            var fresh = Path.Combine(RootDir, ".staging-" + Guid.NewGuid().ToString("N"));
            Directory.Move(stagingDir, fresh);
            freshDir = fresh;

            // Move the old copy aside instead of deleting it first. On Windows
            // a locked file (antivirus scan, running plugin asset) makes both
            // delete and move fail — but a failed delete leaves a half-wiped
            // plugin, while a failed move leaves the original intact. Swapping
            // back on the way out keeps "升级失败" from also meaning "插件没了".
            string? backup = null;
            if (Directory.Exists(target))
            {
                backup = Path.Combine(RootDir, ".backup-" + Guid.NewGuid().ToString("N"));
                Directory.Move(target, backup);
            }
            try
            {
                Directory.Move(fresh, target);
            }
            catch
            {
                try
                {
                    if (backup is not null && !Directory.Exists(target)) Directory.Move(backup, target);
                }
                catch { /* restore failed too: the .backup- dir is recoverable by hand */ }
                throw;
            }
            if (backup is not null)
            {
                try { Directory.Delete(backup, recursive: true); } catch { /* hidden leftover */ }
            }
            if (wasDisabled) SetEnabled(id, false);
            return true;
        }
        catch (Exception ex)
        {
            error = "无法替换插件目录（可能仍被占用）：" + ex.Message;
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
            // Only drop the staged copy when the target is back in place; if the
            // restore failed too, keep both so nothing is lost for good.
            try
            {
                if (freshDir is not null && targetDir is not null
                    && Directory.Exists(targetDir) && Directory.Exists(freshDir))
                    Directory.Delete(freshDir, recursive: true);
            }
            catch { }
            return false;
        }
    }
}
