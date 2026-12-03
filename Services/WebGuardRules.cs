using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// One blockable category: a bundled offline sample, one or more public feeds to
/// refresh it from, and whether the user has switched it on.
/// </summary>
public sealed class GuardCategory
{
    public string Key { get; init; } = "";

    /// <summary>Localisation key for the row title and its one-line description.</summary>
    public string NameKey { get; init; } = "";
    public string DescKey { get; init; } = "";

    /// <summary>Where the list comes from, shown under the name so the user can
    /// judge the source instead of trusting an opaque "更新".</summary>
    public string Source { get; init; } = "";

    public string[] Feeds { get; init; } = System.Array.Empty<string>();

    /// <summary>Feeds used only as a baseline: anything they list is dropped from
    /// this category. StevenBlack's themed alternates are "the full list plus
    /// gambling", so without this every category would start with the same
    /// 77 000 ad hosts and the counts would all look alike.</summary>
    public string[] Exclude { get; init; } = System.Array.Empty<string>();

    public int Builtin { get; internal set; }
    public int Total { get; internal set; }
    public bool Enabled { get; internal set; }

    /// <summary>False for a category that has no public feed (Silver Fox has no
    /// maintained list), so the row does not offer an Update button that can
    /// only fail.</summary>
    public bool CanRefresh => Feeds.Length > 0;

    /// <summary>True when the ceiling, not the feed, decided the count. The page
    /// says "80 000+" instead of pretending the list really ends there.</summary>
    public bool AtCeiling => Total >= WebGuardRules.MaxPerCategory;

    /// <summary>ISO timestamp of the last successful refresh, empty when the
    /// bundled sample is what is in use.</summary>
    public string Updated { get; internal set; } = "";
}

/// <summary>
/// The category lists behind <see cref="WebGuard"/>. Bundled samples live as
/// embedded resources so a fresh install can block something before it has ever
/// been online; refreshing replaces them with a downloaded file that is kept
/// under %LOCALAPPDATA%.
/// </summary>
public static class WebGuardRules
{
    /// <summary>Per-list ceiling. A hosts file is parsed by every lookup on the
    /// machine, so a runaway feed must not be allowed to turn into a 5 MB file.
    /// Sized just above the biggest real feed in use (StevenBlack porn, ~77 000
    /// after the ad subset is removed) so the numbers on the page are the feed's
    /// own numbers rather than ours.</summary>
    public const int MaxPerCategory = 80_000;

    /// <summary>Ceiling for everything switched on at once: the five lists land
    /// near 241 000 hosts, so this sits just above them. Reaching it would make
    /// the last category quietly smaller than the number on its row.</summary>
    private const int MaxTotal = 300_000;

    private static readonly object Gate = new();

    private static List<GuardCategory>? _categories;
    private static readonly Dictionary<string, HashSet<string>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static HashSet<string>? _merged;

    private static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SevenEndpoint", "rules");

    private static string StatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SevenEndpoint", "webguard-rules.json");

    private sealed class State
    {
        public List<string> Enabled { get; set; } = new();
        public Dictionary<string, string> Stamp { get; set; } = new();
    }

    private static State _state = new();
    private static bool _loaded;

    private static State Load()
    {
        if (_loaded) return _state;
        try
        {
            if (File.Exists(StatePath))
            {
                _state = JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new State();
            }
        }
        catch (Exception ex)
        {
            App.DevLog("rules: state unreadable — " + ex.Message);
            _state = new State();
        }

        _loaded = true;
        return _state;
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(_state,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            App.DevLog("rules: save failed — " + ex.Message);
        }
    }

    // ===================== catalogue =====================

    /// <summary>The five buckets the user asked for, in the order the page shows
    /// them: annoyances first, then the things a parent actually cares about.
    /// <para>
    /// StevenBlack's themed alternates are the master list <em>plus</em> a theme,
    /// so gambling and adult reuse the master list as an exclusion baseline —
    /// otherwise all three would be the same 77 000 ad hosts and the row counts
    /// would be identical, which is exactly what looked fake.
    /// </para></summary>
    private static readonly (string Key, string Name, string Desc, string Source,
        string[] Feeds, string[] Exclude)[] Blueprint =
    {
        ("ads", "Web_CatAds", "Web_CatAdsDesc",
            "StevenBlack/hosts",
            new[]
            {
                // jsDelivr first: raw.githubusercontent is the same file but is
                // routinely throttled to a crawl from here (measured ~17 KB/s),
                // and a 2 MB feed then takes minutes.
                "https://cdn.jsdelivr.net/gh/StevenBlack/hosts@master/hosts",
                "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts",
            },
            System.Array.Empty<string>()),

        ("gambling", "Web_CatGambling", "Web_CatGamblingDesc",
            "StevenBlack/hosts · gambling subset",
            new[]
            {
                "https://cdn.jsdelivr.net/gh/StevenBlack/hosts@master/alternates/gambling/hosts",
                "https://raw.githubusercontent.com/StevenBlack/hosts/master/alternates/gambling/hosts",
            },
            new[]
            {
                "https://cdn.jsdelivr.net/gh/StevenBlack/hosts@master/hosts",
                "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts",
            }),

        ("adult", "Web_CatAdult", "Web_CatAdultDesc",
            "StevenBlack/hosts · porn subset",
            new[]
            {
                "https://cdn.jsdelivr.net/gh/StevenBlack/hosts@master/alternates/porn/hosts",
                "https://raw.githubusercontent.com/StevenBlack/hosts/master/alternates/porn/hosts",
            },
            new[]
            {
                "https://cdn.jsdelivr.net/gh/StevenBlack/hosts@master/hosts",
                "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts",
            }),

        // Phishing Army answers in 90 s from here and never finishes inside a
        // sane timeout, so the scam bucket is served by Block List Project over
        // jsDelivr, which is a CDN and returns in seconds.
        ("scam", "Web_CatScam", "Web_CatScamDesc",
            "Block List Project · fraud + phishing",
            new[]
            {
                "https://cdn.jsdelivr.net/gh/blocklistproject/Lists@master/fraud.txt",
                "https://cdn.jsdelivr.net/gh/blocklistproject/Lists@master/phishing.txt",
            },
            System.Array.Empty<string>()),

        // No maintained public feed exists for this campaign: the one that did
        // (Detect-DefenseLab/silverfox-icc) is gone. Offering an Update button
        // that downloads somebody else's phishing list would be a lie, so the
        // row ships with the bundled sample and says so.
        ("silverfox", "Web_CatSilverfox", "Web_CatSilverfoxDesc",
            "Bundled IOC",
            System.Array.Empty<string>(),
            System.Array.Empty<string>()),
    };

    public static IReadOnlyList<GuardCategory> Categories
    {
        get
        {
            lock (Gate)
            {
                EnsureCategories();
                return _categories!;
            }
        }
    }

    private static void EnsureCategories()
    {
        if (_categories is not null) return;

        var state = Load();
        _categories = new List<GuardCategory>(Blueprint.Length);

        foreach (var entry in Blueprint)
        {
            var category = new GuardCategory
            {
                Key = entry.Key,
                NameKey = entry.Name,
                DescKey = entry.Desc,
                Source = entry.Source,
                Feeds = entry.Feeds,
                Exclude = entry.Exclude,
                Builtin = CountLines(BundledText(entry.Key)) + PluginRuntime.RuleCountFor(entry.Key),
                Enabled = state.Enabled.Contains(entry.Key, StringComparer.OrdinalIgnoreCase),
                Updated = state.Stamp.TryGetValue(entry.Key, out var stamp) ? stamp : "",
            };

            category.Total = DomainsFor(category).Count;
            _categories.Add(category);
        }
    }

    private static string BundledText(string key)
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream("Rule." + key + ".txt");
            if (stream is null) return "";
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception ex)
        {
            App.DevLog($"rules: bundled '{key}' unreadable — {ex.Message}");
            return "";
        }
    }

    private static int CountLines(string text)
    {
        if (text.Length == 0) return 0;
        var count = 0;
        foreach (var line in text.Split('\n'))
        {
            if (ParseHost(line).Length > 0) count++;
        }

        return count;
    }

    /// <summary>Downloaded list when one exists, bundled sample otherwise.</summary>
    private static HashSet<string> DomainsFor(GuardCategory category)
    {
        if (Cache.TryGetValue(category.Key, out var cached)) return cached;

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in SourceLines(category.Key))
        {
            var host = ParseHost(line);
            if (host.Length == 0) continue;

            set.Add(host);
            if (set.Count >= MaxPerCategory) break;
        }

        Cache[category.Key] = set;
        return set;
    }

    /// <summary>Lines of the list in use, streamed rather than read whole: the
    /// downloaded lists run to several megabytes and the page only needs the
    /// first 80 000 usable names.</summary>
    private static IEnumerable<string> SourceLines(string key)
    {
        string? path = null;
        try
        {
            var candidate = Path.Combine(Folder, key + ".txt");
            if (File.Exists(candidate)) path = candidate;
        }
        catch (Exception ex)
        {
            App.DevLog($"rules: '{key}' download unreadable — {ex.Message}");
        }

        if (path is not null)
        {
            IEnumerable<string>? streamed = null;
            try
            {
                streamed = File.ReadLines(path);
            }
            catch (Exception ex)
            {
                App.DevLog($"rules: '{key}' download unreadable — {ex.Message}");
            }

            if (streamed is not null) return streamed.Concat(PluginRuntime.ExtraRuleLines(key));
        }

        return BundledText(key).Split('\n').Concat(PluginRuntime.ExtraRuleLines(key));
    }

    /// <summary>
    /// Accepts hosts format ("0.0.0.0 ads.example.com"), a bare domain, and the
    /// "# comment" line every feed starts with. Adblock syntax is rejected rather
    /// than half-parsed: "||example.com^" is not a host.
    /// </summary>
    private static string ParseHost(string raw)
    {
        var line = raw.Trim();
        if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("!") || line.StartsWith("[")) return "";
        if (line.StartsWith("||") || line.Contains('^') || line.Contains('/')) return "";

        var space = line.LastIndexOfAny(new[] { ' ', '\t' });
        if (space >= 0)
        {
            var tail = line.Substring(space + 1).Trim();
            line = tail.Length > 0 ? tail : line;
        }

        // keepWww: a feed lists real host names, and "www.x.com" is a different
        // name from "x.com" to a hosts file. Folding them cost 20 000 entries on
        // the master list and silently left www.* unblocked.
        var host = WebGuard.Normalize(line, keepWww: true);
        if (host.Length == 0) return "";

        // A feed that ships wildcards cannot be expressed in a hosts file.
        if (host.Contains('*')) return "";

        // Every hosts feed starts with a header like
        // "127.0.0.1 localhost.localdomain" and "0.0.0.0 0.0.0.0". Those are not
        // sites: blocking them would take out localhost.
        if (host.Contains("localhost")) return "";
        if (System.Net.IPAddress.TryParse(host, out _)) return "";

        return host;
    }

    // ===================== merged view =====================

    /// <summary>Rebuilds the category view after a resource plugin is enabled or
    /// disabled. Without this DomainsFor keeps serving its cached set and the
    /// contributed rules never reach the hosts writer.</summary>
    public static void InvalidatePluginRules()
    {
        lock (Gate)
        {
            Cache.Clear();
            _merged = null;
            _categories = null;
            EnsureCategories();
        }
    }

    /// <summary>Every domain from the enabled categories. Cached until a toggle
    /// or a refresh invalidates it — the hosts writer asks for this twice per
    /// apply and the sets run to tens of thousands of entries.</summary>
    public static HashSet<string> EnabledDomains()
    {
        lock (Gate)
        {
            EnsureCategories();
            if (_merged is not null) return _merged;

            var merged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var category in _categories!)
            {
                if (!category.Enabled) continue;
                foreach (var host in DomainsFor(category))
                {
                    merged.Add(host);
                    if (merged.Count >= MaxTotal) break;
                }

                if (merged.Count >= MaxTotal) break;
            }

            _merged = merged;
            return merged;
        }
    }

    public static int EnabledCount
    {
        get
        {
            lock (Gate) return EnabledDomains().Count;
        }
    }

    public static void SetEnabled(string key, bool on)
    {
        lock (Gate)
        {
            EnsureCategories();
            var category = _categories!.FirstOrDefault(c => c.Key == key);
            if (category is null) return;

            category.Enabled = on;
            var state = Load();
            state.Enabled.RemoveAll(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (on) state.Enabled.Add(key);
            Save();

            _merged = null;
        }
    }

    public static void Reload()
    {
        lock (Gate)
        {
            Cache.Clear();
            _merged = null;
            _categories = null;
            EnsureCategories();
        }
    }

    // ===================== refresh =====================

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        // No proxy on purpose. On a machine with a local VPN/proxy client the
        // system proxy happily answers for the feed host and returns a cut-down
        // or rewritten body — the master list came back at 1 MB instead of
        // 2.3 MB, which is how every category ended up with the same count.
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        };

        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(120) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SevenEndpointConsole/1.0");
        return client;
    }

    /// <summary>
    /// A single feed may not answer at all: jsDelivr occasionally stalls for
    /// minutes on a cold edge. One stalled feed must not hold the whole sync
    /// hostage, so each request is capped instead of relying on the client-wide
    /// timeout alone.
    /// </summary>
    private static readonly TimeSpan FeedTimeout = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Pulls every feed of one category and replaces its downloaded list.
    /// Returns the number of hosts now in effect, or throws with the reason the
    /// last feed failed — a partial success still keeps what it fetched.
    /// <para>
    /// Everything here runs off the caller's thread (ConfigureAwait(false)) and
    /// <paramref name="stage"/> reports progress, because a sync that takes
    /// minutes with a frozen UI is indistinguishable from a hang.
    /// </para>
    /// </summary>
    public static async Task<int> RefreshAsync(string key, CancellationToken token = default,
                                               Action<string>? stage = null)
    {
        var category = Categories.FirstOrDefault(c => c.Key == key)
            ?? throw new InvalidOperationException("unknown category: " + key);

        if (!category.CanRefresh)
        {
            throw new InvalidOperationException(Localization.T("Web_NoFeedError"));
        }

        // Baseline first: everything the theme list shares with the master list
        // is advertising we already cover, so it is dropped here and the count
        // becomes "how many gambling sites this feed actually adds".
        HashSet<string> baseline;
        if (category.Exclude.Length > 0)
        {
            stage?.Invoke(Localization.T("Web_StageBaseline"));
            baseline = await LoadBaselineAsync(category, token).ConfigureAwait(false);

            if (baseline.Count == 0)
            {
                App.DevLog($"rules: no baseline for '{key}' — the themed list will include the shared ads");
            }
        }
        else
        {
            baseline = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var collected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();
        var done = 0;

        foreach (var feed in category.Feeds)
        {
            token.ThrowIfCancellationRequested();
            done++;

            stage?.Invoke(string.Format(Localization.T("Web_StageFeed"), done, category.Feeds.Length));

            using var feedCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            feedCts.CancelAfter(FeedTimeout);

            try
            {
                var text = await Http.GetStringAsync(feed, feedCts.Token).ConfigureAwait(false);

                foreach (var line in text.Split('\n'))
                {
                    var host = ParseHost(line);
                    if (host.Length == 0) continue;
                    if (baseline.Contains(host)) continue;
                    collected.Add(host);
                    if (collected.Count >= MaxPerCategory) break;
                }

                if (collected.Count >= MaxPerCategory) break;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                failures.Add($"{new Uri(feed).Host} timed out after {FeedTimeout.TotalSeconds:0} s");
                App.DevLog($"rules: feed timed out for '{key}' — {feed}");
            }
            catch (Exception ex)
            {
                failures.Add(ex.Message);
                App.DevLog($"rules: feed failed for '{key}' — {ex.Message}");
            }
        }

        if (collected.Count == 0)
        {
            throw new InvalidOperationException(failures.Count > 0
                ? failures[0]
                : "the feed returned nothing usable");
        }

        stage?.Invoke(Localization.T("Web_StageParse"));

        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, key + ".txt");
        var body = new StringBuilder();
        body.Append("# ").Append(key).Append(" — refreshed from:\n");
        foreach (var feed in category.Feeds) body.Append("# ").Append(feed).Append('\n');
        body.Append('\n');
        foreach (var host in collected) body.Append(host).Append('\n');
        File.WriteAllText(path, body.ToString());

        lock (Gate)
        {
            var state = Load();
            state.Stamp[key] = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            Save();

            Cache.Remove(key);
            _merged = null;
            _categories = null;
        }

        Reload();
        return collected.Count;
    }

    /// <summary>
    /// The exclusion baseline is the same ~77 000-name master list for every
    /// themed category, so it is cached on disk for half a day: otherwise each
    /// refresh downloads 2.3 MB just to subtract names it already subtracted.
    /// </summary>
    private static async Task<HashSet<string>> LoadBaselineAsync(GuardCategory category, CancellationToken token)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cache = Path.Combine(Folder, "_baseline.txt");

        // The ads category is the master list. When it has been refreshed, that
        // file is the exact baseline, already on disk — no second 2.3 MB
        // download and no way for the two to disagree.
        var master = Path.Combine(Folder, "ads.txt");
        try
        {
            if (File.Exists(master))
            {
                foreach (var line in File.ReadAllLines(master))
                {
                    var host = ParseHost(line);
                    if (host.Length > 0) set.Add(host);
                }

                if (set.Count > 0)
                {
                    App.DevLog($"rules: baseline taken from the ads list ({set.Count} names)");
                    return set;
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog("rules: ads list unreadable as baseline — " + ex.Message);
        }

        try
        {
            if (File.Exists(cache) && File.GetLastWriteTimeUtc(cache) > DateTime.UtcNow.AddHours(-12))
            {
                foreach (var line in File.ReadAllLines(cache))
                {
                    if (line.Length > 0) set.Add(line);
                }

                if (set.Count > 0)
                {
                    App.DevLog($"rules: baseline reused from cache ({set.Count} names)");
                    return set;
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog("rules: baseline cache unreadable — " + ex.Message);
        }

        foreach (var feed in category.Exclude)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var text = await Http.GetStringAsync(feed, token);
                foreach (var line in text.Split('\n'))
                {
                    var host = ParseHost(line);
                    if (host.Length > 0) set.Add(host);
                }

                if (set.Count > 0) break;
            }
            catch (Exception ex)
            {
                App.DevLog($"rules: baseline feed failed for '{category.Key}' — {ex.Message}");
            }
        }

        if (set.Count > 0)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllLines(cache, set);
            }
            catch (Exception ex)
            {
                App.DevLog("rules: baseline cache write failed — " + ex.Message);
            }
        }

        return set;
    }

    /// <summary>Rows the page shows: enabled state, counts and refresh status.</summary>
    public static string Summary()
    {
        var categories = Categories;
        var on = categories.Count(c => c.Enabled);
        return $"{on}/{categories.Count}";
    }
}
