using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SevenEndpoint.Console.Services;

/// <summary>One file sitting in the quarantine folder.</summary>
public sealed class QuarantineEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    /// <summary>Absolute path of the stored copy inside the quarantine dir.</summary>
    public string StoredPath { get; set; } = "";
    public string Time { get; set; } = "";
    public double? Score { get; set; }
    public long Size { get; set; }
}

/// <summary>
/// Where malicious downloads go when the policy says "quarantine" instead of
/// "delete" or "keep locked". Files are MOVED into
/// %LOCALAPPDATA%\SevenEndpoint\Quarantine under a generated name — no longer
/// executable at their original location, but intact and restorable. The
/// manifest lives next to them in quarantine.json.
/// </summary>
public static class QuarantineStore
{
    private static readonly object Gate = new();
    private static readonly List<QuarantineEntry> EntriesList = new();
    private static bool _loaded;

    public static string QuarantineDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "SevenEndpoint", "Quarantine");

    /// <summary>Fired whenever the manifest changes; the quarantine page refreshes.</summary>
    public static event Action? Changed;

    public static IReadOnlyList<QuarantineEntry> Entries
    {
        get
        {
            EnsureLoaded();
            lock (Gate) return EntriesList.ToList();
        }
    }

    /// <summary>
    /// Moves a locked file (any path, typically *.sevendownload) into the
    /// quarantine folder. Returns the manifest entry, or null when the move
    /// failed — the caller then falls back to keeping the file locked.
    /// </summary>
    public static QuarantineEntry? Add(string sourcePath, string originalPath, double? score)
    {
        EnsureLoaded();
        try
        {
            Directory.CreateDirectory(QuarantineDir);
            var id = Guid.NewGuid().ToString("N").Substring(0, 12);
            var stored = Path.Combine(QuarantineDir, id + ".quar");
            File.Move(sourcePath, stored);

            var entry = new QuarantineEntry
            {
                Id = id,
                Name = Path.GetFileName(originalPath),
                OriginalPath = originalPath,
                StoredPath = stored,
                Time = DateTime.Now.ToString("HH:mm"),
                Score = score,
                Size = TrySize(stored),
            };
            lock (Gate)
            {
                EntriesList.Insert(0, entry);
            }
            Save();
            Changed?.Invoke();
            return entry;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Puts the file back where it came from. When the original spot is taken
    /// (or the folder is gone) it lands in the user's Downloads folder instead,
    /// so restore never silently fails.
    /// </summary>
    public static bool Restore(QuarantineEntry entry)
    {
        try
        {
            string target = entry.OriginalPath;
            var dir = Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || File.Exists(target))
            {
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                Directory.CreateDirectory(dir);
                target = Path.Combine(dir, entry.Name);
                // Still taken? Suffix until it is not — quarantined copies are
                // never overwritten, and neither is anything else.
                var stem = Path.GetFileNameWithoutExtension(target);
                var ext = Path.GetExtension(target);
                var n = 1;
                while (File.Exists(target))
                {
                    target = Path.Combine(dir, $"{stem} ({n}){ext}");
                    n++;
                }
            }

            File.Move(entry.StoredPath, target);
            // The user explicitly wants this file back: exempt it from the
            // guard, or the watcher would re-scan (and re-quarantine) the very
            // file that just came home.
            DownloadGuard.ExemptPath(target);
            lock (Gate) EntriesList.RemoveAll(e => e.Id == entry.Id);
            Save();
            Changed?.Invoke();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Sends the stored copy to the recycle bin and drops the entry.</summary>
    public static bool Delete(QuarantineEntry entry)
    {
        try
        {
            if (File.Exists(entry.StoredPath) && !DownloadGuard.RecycleToBin(entry.StoredPath))
            {
                return false;
            }
            lock (Gate) EntriesList.RemoveAll(e => e.Id == entry.Id);
            Save();
            Changed?.Invoke();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static long TrySize(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    // ===================== persistence =====================

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "SevenEndpoint", "quarantine.json");

    private static void EnsureLoaded()
    {
        // Loading and publishing the manifest must be one atomic operation.
        // Setting _loaded before the read allowed another thread to add and save
        // a new entry, which the slower initial load then cleared and replaced.
        lock (Gate)
        {
            if (_loaded) return;
            try
            {
                if (File.Exists(FilePath))
                {
                    var data = JsonSerializer.Deserialize<List<QuarantineEntry>>(File.ReadAllText(FilePath));
                    if (data is not null)
                    {
                        EntriesList.Clear();
                        EntriesList.AddRange(data);
                    }
                }
            }
            catch
            {
                // A broken manifest must not take the page down; orphaned files
                // stay in the folder and can be cleaned by hand.
            }
            finally
            {
                // Mark loaded even for a missing/broken manifest so every caller
                // does not retry the same disk read. The lock is released only
                // after the in-memory list has reached its final initial state.
                _loaded = true;
            }
        }
    }

    private static void Save()
    {
        try
        {
            lock (Gate)
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(EntriesList));
            }
        }
        catch
        {
            // the manifest is best-effort; the files themselves are the truth
        }
    }
}
