using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

/// <summary>One thing the scanner found: a file, or a folder's whole content.</summary>
public sealed class CleanupItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool _selected;

    /// <summary>Absolute path of the file.</summary>
    public string Path { get; init; } = "";

    /// <summary>The folder the file lives in. Deletion is only allowed while the
    /// file is still under this root — that is the guard that keeps a stray
    /// path from turning a cleanup into data loss.</summary>
    public string Root { get; init; } = "";

    public long Size { get; init; }

    public DateTime Modified { get; init; }

    /// <summary>Which application this file belongs to, in display form.</summary>
    public string Owner { get; init; } = "";

    /// <summary>Selected for cleaning. Off by default for anything that is a
    /// user file rather than a cache.</summary>
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
        }
    }

    public string SizeLabel
    {
        get
        {
            if (Size >= 1073741824) return $"{Size / 1073741824.0:0.#} GB";
            if (Size >= 1048576) return $"{Size / 1048576.0:0.#} MB";
            if (Size >= 1024) return $"{Size / 1024.0:0} KB";
            return $"{Size} B";
        }
    }

    /// <summary>The owning application, or a dash when nothing claimed it.</summary>
    public string OwnerLabel =>
        string.IsNullOrWhiteSpace(Owner) ? "—" : Owner;

    /// <summary>Last-write time, for the table.</summary>
    public string ModifiedLabel =>
        Modified == default ? "" : Modified.ToString("yyyy-MM-dd HH:mm");

    /// <summary>Label for the row's open-in-Explorer link. Item templates bind
    /// against the item, not the page, so the page-level Strings source is out
    /// of reach and the label travels with the row.</summary>
    public string OpenLocationLabel => Localization.T("Clean_OpenLocation");
}

/// <summary>One cleanup category: a family of files that can go together.</summary>
public sealed class CleanupCategory : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public CleanupCategory()
    {
        // The title and the explanation are localization keys, so they have to
        // follow the language the shell is in right now, not the one it was
        // in when the scan ran.
        Localization.Changed += (_, _) =>
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        };
    }

    private bool _selected;

    public string Id { get; init; } = "";

    /// <summary>Localization key for the category title.</summary>
    public string TitleKey { get; init; } = "";

    /// <summary>Localization key for the one-line explanation.</summary>
    public string DescKey { get; init; } = "";

    public string Title => Localization.T(TitleKey);

    public string Description => Localization.T(DescKey);

    /// <summary>Set for anything that needs administrator rights to remove.</summary>
    public bool NeedsAdmin { get; init; }

    /// <summary>Caches are safe to clear, so they come selected. Junk and user
    /// files do not.</summary>
    public bool SelectedByDefault { get; init; }

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
        }
    }

    public List<CleanupItem> Items { get; } = new();

    public long Size => Items.Sum(i => i.Size);

    public int FileCount => Items.Count;

    /// <summary>"1,234 个文件" — the count as it is shown next to the size.</summary>
    public string FileCountLabel =>
        string.Format(Localization.T("Clean_FileCount"), FileCount);

    /// <summary>Shown under the size when the category needs administrator
    /// rights to remove.</summary>
    public string NeedsAdminLabel =>
        NeedsAdmin ? Localization.T("Clean_NeedsAdmin") : "";

    public string SizeLabel
    {
        get
        {
            if (Size >= 1073741824) return $"{Size / 1073741824.0:0.#} GB";
            if (Size >= 1048576) return $"{Size / 1048576.0:0.#} MB";
            if (Size >= 1024) return $"{Size / 1024.0:0} KB";
            return $"{Size} B";
        }
    }
}

/// <summary>The outcome of one scan.</summary>
public sealed class CleanupScan
{
    public List<CleanupCategory> Categories { get; } = new();

    /// <summary>Big files found in the user's own folders. Never selected by
    /// default — the user picks the ones they are done with.</summary>
    public List<CleanupItem> BigFiles { get; } = new();

    public long CacheBytes => Categories.Where(c => c.SelectedByDefault).Sum(c => c.Size);

    public long TotalBytes =>
        Categories.Sum(c => c.Size) + BigFiles.Sum(f => f.Size);

    public int TotalCount =>
        Categories.Sum(c => c.FileCount) + BigFiles.Count;

    public string TotalLabel
    {
        get
        {
            if (TotalBytes >= 1073741824) return $"{TotalBytes / 1073741824.0:0.#} GB";
            if (TotalBytes >= 1048576) return $"{TotalBytes / 1048576.0:0.#} MB";
            if (TotalBytes >= 1024) return $"{TotalBytes / 1024.0:0} KB";
            return $"{TotalBytes} B";
        }
    }
}

/// <summary>What a clean pass actually managed to remove.</summary>
public sealed class CleanupOutcome
{
    public long FreedBytes { get; set; }
    public int RemovedFiles { get; set; }
    public int FailedFiles { get; set; }
    public int CategoriesCleaned { get; set; }

    public string FreedLabel
    {
        get
        {
            if (FreedBytes >= 1073741824) return $"{FreedBytes / 1073741824.0:0.#} GB";
            if (FreedBytes >= 1048576) return $"{FreedBytes / 1048576.0:0.#} MB";
            if (FreedBytes >= 1024) return $"{FreedBytes / 1024.0:0} KB";
            return $"{FreedBytes} B";
        }
    }
}

/// <summary>
/// Finds what can be removed from this machine: system caches, application
/// caches, browser caches, leftover junk, and the big files sitting in the
/// user's own folders.
/// <para>
/// Two rules shape everything here. First, nothing is deleted that the scanner
/// did not put in a category with a known root — the clean pass re-checks that
/// every file is still under its root before it touches it. Second, caches are
/// selected for cleaning and user files are not: the user is told what a file
/// is and decides about it, the shell never decides for them.
/// </para>
/// </summary>
public static class CleanupScanner
{
    // ===================== tunables =====================

    /// <summary>Files larger than this count as "big" when scanning user folders.</summary>
    private const long BigFileBytes = 200L * 1024 * 1024;

    /// <summary>How many big files the page shows.</summary>
    private const int BigFileLimit = 60;

    /// <summary>An installer older than this many days is leftover clutter.</summary>
    private const int InstallerAgeDays = 30;

    /// <summary>Ceiling on files read from one root, so a runaway folder cannot
    /// stall the scan.</summary>
    private const int MaxFilesPerRoot = 20000;

    // ===================== public API =====================

    /// <summary>
    /// Walks the machine and returns everything it found. Runs off the UI
    /// thread; the progress string is the category being worked on.
    /// </summary>
    public static async Task<CleanupScan> ScanAsync(
        CancellationToken ct = default,
        IProgress<string>? progress = null)
    {
        return await Task.Run(() =>
        {
            var scan = new CleanupScan();

            foreach (var (id, titleKey, descKey, admin, selected, roots) in Roots())
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(titleKey);

                var cat = new CleanupCategory
                {
                    Id = id,
                    TitleKey = titleKey,
                    DescKey = descKey,
                    NeedsAdmin = admin,
                    SelectedByDefault = selected,
                    Selected = selected,
                };

                foreach (var (root, owner) in roots)
                {
                    ct.ThrowIfCancellationRequested();
                    Collect(cat, root, owner, ct, id == "junk-installer" ? IsLeftoverInstaller : null);
                }

                if (cat.FileCount > 0)
                {
                    scan.Categories.Add(cat);
                }
            }

            // The recycle bin is a single special folder: it is emptied, not
            // walked, so it gets its own category with a synthetic size.
            var bin = RecycleBinSize();
            if (bin > 0)
            {
                scan.Categories.Add(new CleanupCategory
                {
                    Id = "sys-recycle",
                    TitleKey = "Clean_CatRecycle",
                    DescKey = "Clean_CatRecycleDesc",
                    SelectedByDefault = true,
                    Selected = true,
                });
                scan.Categories[^1].Items.Add(new CleanupItem
                {
                    Path = "RecycleBin",
                    Root = "RecycleBin",
                    Size = bin,
                    Owner = "Windows",
                });
            }

            ct.ThrowIfCancellationRequested();
            progress?.Report("Clean_ScanBigFiles");

            foreach (var item in FindBigFiles(ct))
            {
                scan.BigFiles.Add(item);
            }

            return scan;
        }, ct).ConfigureAwait(false);
        // ConfigureAwait(false): the continuation only hands the result back
        // and touches no UI. Callers such as AutoCleanService block on this
        // task with GetAwaiter().GetResult(); capturing the caller's UI
        // SynchronizationContext here would deadlock that caller outright.
    }

    /// <summary>
    /// Removes the selected items. Anything not selected is left alone, and a
    /// file that cannot be removed (locked by a running app) is counted and
    /// skipped rather than aborting the pass.
    /// </summary>
    public static async Task<CleanupOutcome> CleanAsync(
        IEnumerable<CleanupCategory> categories,
        IEnumerable<CleanupItem> extraItems,
        CancellationToken ct = default,
        IProgress<string>? progress = null)
    {
        return await Task.Run(() =>
        {
            var outcome = new CleanupOutcome();

            foreach (var cat in categories.Where(c => c.Selected))
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(cat.TitleKey);

                if (cat.Id == "sys-recycle")
                {
                    if (EmptyRecycleBin())
                    {
                        outcome.FreedBytes += cat.Size;
                        outcome.CategoriesCleaned++;
                    }
                    continue;
                }

                foreach (var item in cat.Items.Where(i => i.Selected))
                {
                    ct.ThrowIfCancellationRequested();
                    if (TryDelete(item, out var freed))
                    {
                        outcome.FreedBytes += freed;
                        outcome.RemovedFiles++;
                    }
                    else
                    {
                        outcome.FailedFiles++;
                    }
                }

                // Remove the folders the emptied files left behind, so the
                // cleanup does not leave a tree of empty directories.
                PruneEmptyDirs(cat.Items.Where(i => i.Selected).ToList(), ct);
                outcome.CategoriesCleaned++;
            }

            foreach (var item in extraItems.Where(i => i.Selected))
            {
                ct.ThrowIfCancellationRequested();
                if (TryDelete(item, out var freed))
                {
                    outcome.FreedBytes += freed;
                    outcome.RemovedFiles++;
                }
                else
                {
                    outcome.FailedFiles++;
                }
            }

            return outcome;
        }, ct).ConfigureAwait(false);
        // Same deadlock rationale as ScanAsync above.
    }

    // ===================== scan roots =====================

    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string UserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static string Windows => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>
    /// Every category with its roots. A root is a folder plus the application
    /// that owns it — the owner is what the big-file table shows.
    /// </summary>
    private static IEnumerable<(string Id, string Title, string Desc, bool Admin,
                                 bool Selected, (string Path, string Owner)[] Roots)> Roots()
    {
        var temp = Path.GetTempPath();

        yield return ("sys-temp", "Clean_CatSysTemp", "Clean_CatSysTempDesc", true, true, new[]
        {
            (Path.Combine(Windows, "Temp"), "Windows"),
            (Path.Combine(Windows, "Prefetch"), "Windows"),
            (Path.Combine(Windows, "Logs", "CBS"), "Windows"),
            (Path.Combine(Windows, "Minidump"), "Windows"),
            (Path.Combine(Windows, "LiveKernelReports"), "Windows"),
            (Path.Combine(Windows, "Downloaded Program Files"), "Windows"),
        });

        yield return ("sys-update", "Clean_CatUpdate", "Clean_CatUpdateDesc", true, true, new[]
        {
            (Path.Combine(Windows, "SoftwareDistribution", "Download"), "Windows Update"),
        });

        yield return ("sys-do", "Clean_CatDelivery", "Clean_CatDeliveryDesc", true, true, new[]
        {
            (Path.Combine(Path.GetPathRoot(Windows) ?? "C:\\", "ProgramData",
                          "Microsoft", "Windows", "DeliveryOptimization", "Cache"), "Windows"),
        });

        yield return ("sys-err", "Clean_CatErrorRep", "Clean_CatErrorRepDesc", true, true, new[]
        {
            (Path.Combine(Path.GetPathRoot(Windows) ?? "C:\\", "ProgramData",
                          "Microsoft", "Windows", "WER"), "Windows"),
            (Path.Combine(Local, "Microsoft", "Windows", "WER"), "Windows"),
        });

        yield return ("user-temp", "Clean_CatUserTemp", "Clean_CatUserTempDesc", false, true, new (string Path, string Owner)[]
        {
            (temp, Localization.T("Clean_OwnerSystem")),
            (Path.Combine(Local, "Temp"), Localization.T("Clean_OwnerSystem")),
        }.DistinctBy(x => x.Path).ToArray());

        yield return ("sys-cache", "Clean_CatSysCache", "Clean_CatSysCacheDesc", false, true, new[]
        {
            (Path.Combine(Local, "D3DSCache"), "Windows"),
            (Path.Combine(Local, "Microsoft", "Windows", "INetCache"), "Windows"),
            (Path.Combine(Local, "NVIDIA", "DXCache"), "NVIDIA"),
            (Path.Combine(Local, "NVIDIA", "GLCache"), "NVIDIA"),
            (Path.Combine(Local, "AMD", "DxCache"), "AMD"),
            (Path.Combine(Local, "AMD", "GLCache"), "AMD"),
        });

        // One category per family, many roots inside it: the page shows
        // "browser caches" as one row with a total, not one row per folder.
        yield return ("browser-cache", "Clean_CatBrowser", "Clean_CatBrowserDesc", false, true,
                      BrowserCaches().ToArray());

        yield return ("app-cache", "Clean_CatAppCache", "Clean_CatAppCacheDesc", false, true,
                      AppCaches().ToArray());

        yield return ("junk-logs", "Clean_CatJunkLog", "Clean_CatJunkLogDesc", false, true, new[]
        {
            (Path.Combine(Local, "CrashDumps"), "Windows"),
        });

        yield return ("junk-installer", "Clean_CatInstaller", "Clean_CatInstallerDesc", false, false, new[]
        {
            (Path.Combine(UserProfile, "Downloads"), Localization.T("Clean_OwnerDownload")),
        });
    }

    /// <summary>
    /// The cache folders of the browsers people actually use. Each browser
    /// keeps one folder per profile, so the profile level is the wildcard.
    /// </summary>
    private static IEnumerable<(string Path, string Owner)> BrowserCaches()
    {
        var edges = new[]
        {
            Path.Combine(Local, "Microsoft", "Edge", "User Data"),
            Path.Combine(Local, "Google", "Chrome", "User Data"),
            Path.Combine(Local, "BraveSoftware", "Brave-Browser", "User Data"),
            Path.Combine(Local, "Vivaldi", "User Data"),
        };

        foreach (var root in edges)
        {
            foreach (var profile in Profiles(root))
            {
                yield return (Path.Combine(profile, "Cache"), OwnerOf(profile));
                yield return (Path.Combine(profile, "Code Cache"), OwnerOf(profile));
                yield return (Path.Combine(profile, "GPUCache"), OwnerOf(profile));
                yield return (Path.Combine(profile, "Service Worker", "CacheStorage"), OwnerOf(profile));
            }
        }

        foreach (var profile in Profiles(Path.Combine(Local, "Mozilla", "Firefox", "Profiles")))
        {
            yield return (Path.Combine(profile, "cache2"), "Mozilla Firefox");
        }

        foreach (var path in new[]
                 {
                     Path.Combine(Roaming, "Opera Software", "Opera Stable", "Cache"),
                     Path.Combine(Local, "Microsoft", "Windows", "INetCacheIE"),
                     Path.Combine(Local, "Packages", "Microsoft.MicrosoftEdge_8wekyb3d8bbwe", "AC"),
                 })
        {
            yield return (path, OwnerOf(path));
        }
    }

    /// <summary>
    /// The cache folders of the desktop applications that hoard the most:
    /// the Electron family, the game platforms and the developer toolchains.
    /// </summary>
    private static IEnumerable<(string Path, string Owner)> AppCaches()
    {
        // Electron apps all keep the same four folder names under their own
        // roaming folder, so one sweep covers the whole family.
        string[] electron = { "Cache", "Code Cache", "GPUCache", "blob_storage", "DawnCache" };
        string[] electronApps =
        {
            "discord", "slack", "Microsoft", "Spotify", "Telegram Desktop",
            "obsidian", "Notion", "Postman", "insomnia", "DBeaver",
            "Code", "Code - Insiders", "Cursor", "VSCodium", "Steam",
            "WeChat", "Weixin", "QQ", "sunloginclient", "ToDesk",
            "JDownloader", "Thunder", "Everything", "7zip", "Bandizip",
        };

        foreach (var app in electronApps)
        {
            foreach (var root in new[] { Path.Combine(Roaming, app), Path.Combine(Local, app) })
            {
                if (!Directory.Exists(root)) continue;
                foreach (var sub in electron)
                {
                    yield return (Path.Combine(root, sub), OwnerOf(root));
                }
            }
        }

        // Developer toolchains: these are caches by every definition — the
        // packages come back on the next install.
        var dev = new (string Path, string Owner)[]
        {
            (Path.Combine(Local, "npm-cache"), "npm"),
            (Path.Combine(UserProfile, ".npm"), "npm"),
            (Path.Combine(Local, "pip", "Cache"), "pip"),
            (Path.Combine(UserProfile, ".cache", "pip"), "pip"),
            (Path.Combine(Local, "Yarn", "Cache"), "Yarn"),
            (Path.Combine(UserProfile, ".cache", "yarn"), "Yarn"),
            (Path.Combine(Local, "pnpm", "store"), "pnpm"),
            (Path.Combine(UserProfile, ".gradle", "caches"), "Gradle"),
            (Path.Combine(UserProfile, ".m2", "repository"), "Maven"),
            (Path.Combine(Local, "Microsoft", "VisualStudio"), "Visual Studio"),
            (Path.Combine(Local, "JetBrains"), "JetBrains"),
            (Path.Combine(Local, "Godot"), "Godot"),
            (Path.Combine(UserProfile, ".nuget", "packages"), "NuGet"),
        };

        foreach (var entry in dev)
        {
            yield return (entry.Path, entry.Owner);
        }
    }

    /// <summary>The profile folders under a browser user-data root, plus the
    /// root itself when the browser puts its cache there directly.</summary>
    private static IEnumerable<string> Profiles(string root)
    {
        if (!Directory.Exists(root)) yield break;

        yield return root;

        string[] dirs;
        try { dirs = Directory.GetDirectories(root); }
        catch { yield break; }

        foreach (var dir in dirs)
        {
            var name = Path.GetFileName(dir);
            // Chromium keeps the real profile in "Default" and "Profile N";
            // everything else in that folder is system data, not a profile.
            if (name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
            {
                yield return dir;
            }
        }
    }

    // ===================== collection =====================

    /// <summary>
    /// Adds every file under a root to the category. A filter, when given,
    /// narrows the category to the files that match it — the leftover-installer
    /// category uses it to pick archives and setup files out of the downloads
    /// folder without touching anything else in there.
    /// </summary>
    private static void Collect(
        CleanupCategory cat, string root, string owner, CancellationToken ct,
        Func<CleanupItem, bool>? filter = null)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;

        foreach (var file in EnumerateFiles(root, ct))
        {
            ct.ThrowIfCancellationRequested();

            long size;
            DateTime modified;
            try
            {
                var info = new FileInfo(file);
                size = info.Length;
                modified = info.LastWriteTime;
            }
            catch
            {
                continue;
            }

            var item = new CleanupItem
            {
                Path = file,
                Root = root,
                Size = size,
                Modified = modified,
                Owner = owner,
            };

            if (filter is not null && !filter(item)) continue;

            cat.Items.Add(item);
        }
    }

    /// <summary>
    /// A setup file or archive that has been sitting in the downloads folder
    /// for a month and has not been touched since. Anything newer is still
    /// probably in use, and anything smaller is not worth the user's time.
    /// </summary>
    private static bool IsLeftoverInstaller(CleanupItem item)
    {
        if (item.Size < 20L * 1024 * 1024) return false;
        if (DateTime.Now - item.Modified < TimeSpan.FromDays(InstallerAgeDays)) return false;

        var ext = Path.GetExtension(item.Path).ToLowerInvariant();
        return ext is ".exe" or ".msi" or ".msix" or ".msixbundle" or ".iso" or
               ".zip" or ".rar" or ".7z" or ".cab" or ".img";
    }

    /// <summary>
    /// The big files in the user's own folders, with the application each one
    /// belongs to. The folders are the ones where a file that nobody wants
    /// ends up; the system tree is deliberately left out of this list because
    /// a file under Program Files is somebody's program, not litter.
    /// </summary>
    private static IEnumerable<CleanupItem> FindBigFiles(CancellationToken ct)
    {
        var folders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };

        var found = new List<CleanupItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) continue;

            foreach (var file in EnumerateFiles(folder, ct, 60000))
            {
                ct.ThrowIfCancellationRequested();

                string name = Path.GetFileName(file);
                long size;
                DateTime modified;
                try
                {
                    var info = new FileInfo(file);
                    size = info.Length;
                    modified = info.LastWriteTime;
                }
                catch
                {
                    continue;
                }

                if (size < BigFileBytes) continue;
                if (!seen.Add(file)) continue;

                found.Add(new CleanupItem
                {
                    Path = file,
                    Root = folder,
                    Size = size,
                    Modified = modified,
                    Owner = OwnerOf(file),
                });
            }
        }

        return found
            .OrderByDescending(f => f.Size)
            .Take(BigFileLimit)
            .ToList();
    }

    /// <summary>
    /// Walks a folder without following junctions, so a self-referential link
    /// cannot turn the scan into an infinite loop.
    /// </summary>
    private static IEnumerable<string> EnumerateFiles(
        string root, CancellationToken ct, int maxFiles = MaxFilesPerRoot)
    {
        var stack = new Stack<string>();
        stack.Push(root);

        var count = 0;
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();

            string[] subdirs;
            try { subdirs = Directory.GetDirectories(dir); }
            catch { subdirs = Array.Empty<string>(); }

            foreach (var sub in subdirs)
            {
                try
                {
                    var info = new DirectoryInfo(sub);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    stack.Push(sub);
                }
                catch
                {
                    // unreadable junction: skip it
                }
            }

            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch { files = Array.Empty<string>(); }

            foreach (var file in files)
            {
                if (count++ >= maxFiles) yield break;
                yield return file;
            }
        }
    }

    // ===================== owner detection =====================

    /// <summary>
    /// Works out which application a path belongs to. The signature table is
    /// checked first because it is the only way to tell "Chrome" from
    /// "Google" from "Google Drive"; after that the top folder under the
    /// app-data roots is a good enough guess for everything else.
    /// </summary>
    public static string OwnerOf(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";

        foreach (var (needle, app) in Signatures)
        {
            if (path.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return app;
            }
        }

        var local = Local;
        var roaming = Roaming;
        var programFiles = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "");

        if (path.StartsWith(local, StringComparison.OrdinalIgnoreCase))
        {
            return Pretty(FirstSegment(path, local));
        }
        if (path.StartsWith(roaming, StringComparison.OrdinalIgnoreCase))
        {
            return Pretty(FirstSegment(path, roaming));
        }
        if (path.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase))
        {
            return Pretty(FirstSegment(path, programFiles.TrimEnd('\\')));
        }
        if (path.StartsWith(Path.Combine(local, "Packages"), StringComparison.OrdinalIgnoreCase))
        {
            return Pretty(FirstSegment(path, Path.Combine(local, "Packages")));
        }

        // A file inside a known installed program's folder belongs to it.
        var installed = InstalledApps.Read();
        foreach (var app in installed)
        {
            if (app.InstallLocation.Length > 0 &&
                path.StartsWith(app.InstallLocation, StringComparison.OrdinalIgnoreCase))
            {
                return app.Name;
            }
        }

        // The user's own folders: name the folder, not the file. These are the
        // ones the shell must not decide about, so the owner column says where
        // the file came from rather than which program it belongs to.
        var profile = UserProfile;
        if (path.StartsWith(profile, StringComparison.OrdinalIgnoreCase))
        {
            var rel = path[profile.Length..].TrimStart('\\', '/');
            var slash = rel.IndexOfAny(new[] { '\\', '/' });
            var folder = slash < 0 ? rel : rel[..slash];

            return folder.ToLowerInvariant() switch
            {
                "downloads" => Localization.T("Clean_OwnerDownloads"),
                "desktop" => Localization.T("Clean_OwnerDesktop"),
                "videos" => Localization.T("Clean_OwnerVideos"),
                "pictures" => Localization.T("Clean_OwnerPictures"),
                "documents" => Localization.T("Clean_OwnerDocuments"),
                // Any other folder under the profile: name it. "Workbuddy" is
                // more use to the reader than "user folder", and the path
                // column right next to it still shows the whole path.
                _ => folder.Length > 0
                    ? Pretty(folder)
                    : Localization.T("Clean_OwnerUserFolder"),
            };
        }

        return "";
    }

    private static string FirstSegment(string path, string root)
    {
        var rest = path[root.Length..].TrimStart('\\', '/');
        var slash = rest.IndexOfAny(new[] { '\\', '/' });
        return slash < 0 ? rest : rest[..slash];
    }

    /// <summary>Turns a folder name into something a person would recognise.</summary>
    private static string Pretty(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var name = raw;

        if (KnownNames.TryGetValue(name, out var friendly))
        {
            return friendly;
        }

        var dot = name.IndexOf('.');
        if (dot > 0) name = name[..dot];

        return char.ToUpperInvariant(name[0]) + name[1..];
    }

    private static readonly Dictionary<string, string> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["discord"] = "Discord",
        ["slack"] = "Slack",
        ["Code"] = "Visual Studio Code",
        ["Cursor"] = "Cursor",
        ["Spotify"] = "Spotify",
        ["steam"] = "Steam",
        ["steamapps"] = "Steam",
        ["Microsoft"] = "Microsoft",
        ["NVIDIA"] = "NVIDIA",
        ["AMD"] = "AMD",
        ["Google"] = "Google",
        ["Temp"] = Localization.T("Clean_OwnerSystem"),
        ["TempState"] = Localization.T("Clean_OwnerSystem"),
        ["Cache"] = Localization.T("Clean_OwnerSysCache"),
        ["INetCache"] = Localization.T("Clean_OwnerSysCache"),
        ["Packages"] = Localization.T("Clean_OwnerPackages"),
        ["node_modules"] = Localization.T("Clean_OwnerNodeModules"),
        ["npm-cache"] = "npm",
        ["pip"] = "pip",
        ["pnpm"] = "pnpm",
        ["yarn"] = "Yarn",
        [".nuget"] = "NuGet",
        [".gradle"] = "Gradle",
        [".m2"] = "Maven",
        [".npm"] = "npm",
    };

    /// <summary>
    /// The path fragments that identify an application unambiguously. Ordered
    /// from the most specific to the least, because the first hit wins.
    /// </summary>
    private static readonly (string Needle, string App)[] Signatures =
    {
        (@"Microsoft\Edge\User Data", "Microsoft Edge"),
        (@"Google\Chrome\User Data", "Google Chrome"),
        (@"BraveSoftware\Brave-Browser", "Brave"),
        (@"Vivaldi\User Data", "Vivaldi"),
        (@"Opera Software", "Opera"),
        (@"Mozilla\Firefox", "Mozilla Firefox"),
        (@"Microsoft\Edge", "Microsoft Edge"),
        (@"Google\Chrome", "Google Chrome"),
        (@"Discord", "Discord"),
        (@"Spotify", "Spotify"),
        (@"Steam", "Steam"),
        (@"JetBrains", "JetBrains"),
        (@"VisualStudio", "Visual Studio"),
        (@"npm-cache", "npm"),
        (@"\pip\Cache", "pip"),
        (@"\.nuget\packages", "NuGet"),
        (@"\.gradle\caches", "Gradle"),
        (@"\node_modules", Localization.T("Clean_OwnerNodeModules")),
        (@"AppData\Local\Temp", Localization.T("Clean_OwnerSystem")),
        (@"AppData\Local\NVIDIA", "NVIDIA"),
        (@"AppData\Local\AMD", "AMD"),
        (@"CrashDumps", "Windows"),
        (@"DeliveryOptimization", "Windows"),
        (@"SoftwareDistribution", "Windows Update"),
    };

    // ===================== deleting =====================

    /// <summary>
    /// Deletes one file, but only when it is still inside the root the scanner
    /// gave it. That check is the whole safety story of this page.
    /// </summary>
    private static bool TryDelete(CleanupItem item, out long freed)
    {
        freed = 0;

        if (string.IsNullOrWhiteSpace(item.Root) ||
            !item.Path.StartsWith(item.Root, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            var info = new FileInfo(item.Path);
            if (!info.Exists) return false;

            var size = info.Length;

            // A read-only file still has to go; the attribute is what the
            // installer left behind, not a reason to keep it.
            if ((info.Attributes & FileAttributes.ReadOnly) != 0)
            {
                info.Attributes &= ~FileAttributes.ReadOnly;
            }

            info.Delete();
            freed = size;
            return true;
        }
        catch
        {
            // Locked by a running application, or already gone. Counted as a
            // failure by the caller; the rest of the pass continues.
            return false;
        }
    }

    /// <summary>Removes the folders a clean pass emptied, bottom-up.</summary>
    private static void PruneEmptyDirs(IEnumerable<CleanupItem> items, CancellationToken ct)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            var dir = Path.GetDirectoryName(item.Path);
            if (!string.IsNullOrEmpty(dir)) dirs.Add(dir);
        }

        foreach (var dir in dirs.OrderByDescending(d => d.Length))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                }
            }
            catch
            {
                // not empty, or not ours to remove
            }
        }
    }

    // ===================== recycle bin =====================

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShQueryRbInfo
    {
        public long Size;
        public long ItemCount;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern long SHQueryRecycleBin(string? root, ref ShQueryRbInfo info);

    [DllImport("shell32.dll")]
    private static extern long SHEmptyRecycleBin(IntPtr window, string? root, uint flags);

    private const uint SherbNoConfirmation = 0x00000001;
    private const uint SherbNoProgressUi = 0x00000002;
    private const uint SherbNoSound = 0x00000004;

    /// <summary>How much sits in the recycle bin right now.</summary>
    public static long RecycleBinSize()
    {
        try
        {
            var info = new ShQueryRbInfo();
            var hr = SHQueryRecycleBin(null, ref info);
            return hr == 0 ? info.Size : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>Empties the recycle bin without a system dialog.</summary>
    private static bool EmptyRecycleBin()
    {
        try
        {
            return SHEmptyRecycleBin(IntPtr.Zero, null,
                                     SherbNoConfirmation | SherbNoProgressUi | SherbNoSound) == 0;
        }
        catch
        {
            return false;
        }
    }
}
