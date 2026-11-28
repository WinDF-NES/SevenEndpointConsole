using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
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
/// Checks the selected release channel for a newer build. The channel is GitHub
/// Releases for now. A dedicated manifest endpoint can replace the URL without
/// touching callers.
/// </summary>
public static class UpdateService
{
    public const string ChannelUrl =
        "https://api.github.com/repos/max257026-svg/SevenEndpointConsole/releases";

    public static async Task<(UpdateStatus Status, string? Version)> CheckAsync(UpdateChannel channel)
    {
        try
        {
            using var http = new HttpClient();
            http.Timeout = TimeSpan.FromSeconds(6);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("SevenEndpoint-Console");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            using var response = await http.GetAsync($"{ChannelUrl}?per_page=20");
            if (!response.IsSuccessStatusCode)
            {
                return (UpdateStatus.Unreachable, null);
            }

            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return (UpdateStatus.Unreachable, null);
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

            if (string.IsNullOrWhiteSpace(tag2))
            {
                return (UpdateStatus.Unreachable, null);
            }

            var version = tag2.TrimStart('v', 'V');
            return Compare(version, AppInfo.Version) > 0
                ? (UpdateStatus.Available, version)
                : (UpdateStatus.Latest, null);
        }
        catch
        {
            // offline, DNS failure, 404, bad JSON — all read as "cannot check",
            // never as "you are up to date".
            return (UpdateStatus.Unreachable, null);
        }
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
