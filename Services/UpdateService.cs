using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

public enum UpdateStatus
{
    Latest,
    Available,
    Unreachable,
}

/// <summary>
/// Release channels served by GitHub Releases. Every channel resolves from the
/// same release list, newest first, so no channel can ever see an entry older
/// than another channel's.
/// </summary>
public enum UpdateChannel
{
    /// <summary>General Availability — stable builds only.</summary>
    Ga,
    /// <summary>Prerelease builds flagged "pre-release"; falls back to GA.</summary>
    Preview,
    /// <summary>Bleeding edge — the newest build of any state ("exp" tags first).</summary>
    Experimental,
}

/// <summary>
/// Checks the selected release channel for a newer build. The release list is
/// raced across several sources at once — the official GitHub API plus
/// community mirrors that forward api.github.com — and the fastest source that
/// returns a valid list wins, so the check is as quick as the best route the
/// network can offer and still works when GitHub itself is throttled.
/// A dedicated manifest endpoint can replace the URL table without touching
/// callers.
/// </summary>
public static class UpdateService
{
    /// <summary>One client for every mirror in the race. Creating a fresh
    /// HttpClient per source leaves sockets in TIME_WAIT and eventually starves
    /// the port pool after enough update checks in one session.</summary>
    private static readonly HttpClient SharedHttp = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient();
        // The shared race token is the real deadline; per-client timeout off.
        http.Timeout = Timeout.InfiniteTimeSpan;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SevenEndpoint-Console");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>
    /// Official API endpoint (also used by the check when no mirror wins).
    /// </summary>
    public const string ChannelUrl =
        "https://api.github.com/repos/WinDF-NES/SevenEndpointConsole/releases";

    /// <summary>
    /// Metadata sources raced in parallel. Entries after the first are
    /// community mirrors proven to forward api.github.com release JSON
    /// verbatim; they carry the check when GitHub is slow or blocked.
    /// </summary>
    private static readonly (string Name, string Url)[] Sources =
    {
        ("api.github.com", ChannelUrl),
        ("gh-proxy.com", "https://gh-proxy.com/https://api.github.com/repos/WinDF-NES/SevenEndpointConsole/releases"),
        ("gh.qninq.cn", "https://gh.qninq.cn/https://api.github.com/repos/WinDF-NES/SevenEndpointConsole/releases"),
    };

    /// <summary>
    /// Mirror host that won the last race, or null when the official API won
    /// (or nothing has been checked yet). Diagnostic only — the About page
    /// appends it to the status line so the winning route is visible.
    /// </summary>
    public static string? LastSource { get; private set; }

    /// <summary>Shared race budget across every source.</summary>
    private static readonly TimeSpan RaceBudget = TimeSpan.FromSeconds(6);

    public static async Task<(UpdateStatus Status, string? Version)> CheckAsync(UpdateChannel channel)
    {
        LastSource = null;

        var (tag2, source) = await RaceTagAsync(channel).ConfigureAwait(false);
        if (source is not null)
        {
            // Only the winning source leaves a name behind; mirrors mark
            // themselves, the official API stays anonymous.
            LastSource = source == Sources[0].Name ? null : source;
        }

        if (string.IsNullOrWhiteSpace(tag2))
        {
            return (UpdateStatus.Unreachable, null);
        }

        var version = tag2.TrimStart('v', 'V');
        return Compare(version, AppInfo.Version) > 0
            ? (UpdateStatus.Available, version)
            : (UpdateStatus.Latest, null);
    }

    /// <summary>
    /// The version the channel actually carries right now, without comparing
    /// it to the running build. The About page uses this so its version row
    /// follows the Release channel instead of the compiled assembly; null
    /// means no source answered and the caller keeps what it already has.
    /// </summary>
    public static async Task<(string? Version, string? Source)> PeekLatestAsync(UpdateChannel channel)
    {
        var (tag, source) = await RaceTagAsync(channel).ConfigureAwait(false);
        return (tag?.TrimStart('v', 'V'), source);
    }

    /// <summary>
    /// Races every metadata source and resolves the channel's newest tag.
    /// Returns the tag and the winning source's name (null when nothing
    /// answered within the shared budget).
    /// </summary>
    private static async Task<(string? Tag, string? Source)> RaceTagAsync(UpdateChannel channel)
    {
        using var cts = new CancellationTokenSource(RaceBudget);

        // Every source runs at once; the first one that produces a parseable
        // release list wins the race and the rest are cancelled mid-flight.
        var winner = new TaskCompletionSource<(string Name, List<(string Tag, bool Prerelease)> Releases)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var racerTasks = Sources.Select(source => Task.Run(async () =>
        {
            try
            {
                var releases = await FetchReleasesAsync(source.Url, cts.Token).ConfigureAwait(false);
                if (releases is not null &&
                    winner.TrySetResult((source.Name, releases)))
                {
                    await cts.CancelAsync().ConfigureAwait(false);
                }
            }
            catch
            {
                // this source lost the race: network error, bad payload or
                // cancelled after someone else won
            }
        })).ToArray(); // materialise once: deferred Select was enumerated twice

        // Observe every racer so no unobserved task exception is left behind.
        _ = Task.WhenAll(racerTasks); // every racer catches its own failures

        // Either a winner emerges or every source has failed; the shared
        // token also aborts the whole race at the budget.
        var done = await Task.WhenAny(winner.Task, Task.WhenAll(racerTasks)).ConfigureAwait(false);
        if (done != winner.Task || !winner.Task.IsCompletedSuccessfully)
        {
            return (null, null);
        }

        var releases = winner.Task.Result.Releases;
        string? tag2 = channel switch
        {
            // newest prerelease; without any, degrade to stable rather than
            // dead-ending the button on a repo that has no previews yet
            UpdateChannel.Preview => releases.Find(r => r.Prerelease).Tag
                                     ?? releases.Find(r => !r.Prerelease).Tag,
            // newest of anything, preferring tags that self-identify as "exp"
            UpdateChannel.Experimental => releases.Find(r =>
                                              r.Tag.Contains("exp", StringComparison.OrdinalIgnoreCase)).Tag
                                          ?? (releases.Count > 0 ? releases[0].Tag : null),
            // General Availability: stable builds only
            _ => releases.Find(r => !r.Prerelease).Tag,
        };

        return (tag2, winner.Task.Result.Name);
    }

    /// <summary>
    /// Fetches and parses the release list from one source. Returns null on
    /// anything that is not a genuine GitHub release array — mirrors are
    /// community infrastructure, so a wrong-content answer must never win.
    /// </summary>
    private static async Task<List<(string Tag, bool Prerelease)>?> FetchReleasesAsync(
        string url, CancellationToken token)
    {
        using var response = await SharedHttp.GetAsync($"{url}?per_page=20", token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || !doc.RootElement.EnumerateArray().Any())
        {
            return null;
        }

        // The API returns releases newest-first; drafts are never included.
        var releases = new List<(string Tag, bool Prerelease)>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var tag = el.TryGetProperty("tag_name", out var value) ? value.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag))
            {
                continue;
            }

            var pre = el.TryGetProperty("prerelease", out var preVal)
                      && preVal.ValueKind == JsonValueKind.True;
            releases.Add((tag, pre));
        }

        return releases.Count > 0 ? releases : null;
    }

    private static int Compare(string? left, string? right)
    {
        var (aMain, aSuffix) = Split(left);
        var (bMain, bSuffix) = Split(right);
        var a = aMain.Split('.');
        var b = bMain.Split('.');
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            int x = i < a.Length && int.TryParse(a[i], out var xi) ? xi : 0;
            int y = i < b.Length && int.TryParse(b[i], out var yi) ? yi : 0;
            if (x != y) return x.CompareTo(y);
        }

        // Same numbers: the plain release outranks its own prerelease suffixes.
        return Rank(aSuffix).CompareTo(Rank(bSuffix));
    }

    private static (string Main, string Suffix) Split(string? version)
    {
        if (string.IsNullOrEmpty(version))
        {
            return ("", "");
        }

        var dash = version.IndexOf('-');
        return dash < 0
            ? (version, "")
            : (version[..dash], version[(dash + 1)..]);
    }

    private static int Rank(string suffix)
        => suffix.Length == 0 ? 2
         : suffix.StartsWith("preview", StringComparison.OrdinalIgnoreCase) ? 1
         : 0; // "exp…" and anything unrecognised sit below previews
}
