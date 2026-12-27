using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Downloads and cryptographically verifies the installer attached to a newer
/// GitHub Release, then launches it silently and lets the caller exit so the
/// installer can replace the running executable without a file lock conflict.
/// </summary>
public static class UpdateInstaller
{
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SevenEndpoint-Console");
        return http;
    }

    /// <summary>Total budget for downloading one installer, even across retries.</summary>
    private static readonly TimeSpan DownloadBudget = TimeSpan.FromMinutes(15);
    /// <summary>Per-source deadline until response headers arrive.</summary>
    private static readonly TimeSpan ConnectBudget = TimeSpan.FromSeconds(45);

    private static string CacheDir => Path.Combine(Path.GetTempPath(), "SevenEndpointUpdates");

    /// <summary>
    /// Picks the installer asset for this release. The full Inno Setup package
    /// is always preferred because it carries WebView2Loader.dll and an
    /// uninstaller; a bare EXE is never replaced in place while running.
    /// </summary>
    public static UpdateAsset? PickAsset(UpdateRelease release)
    {
        var wanted = "SevenEndpointConsole-Setup-" + release.Version + ".exe";
        return release.Assets.FirstOrDefault(a =>
                   a.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
               ?? release.Assets.FirstOrDefault(a =>
                   a.Name.StartsWith("SevenEndpointConsole-Setup-", StringComparison.OrdinalIgnoreCase)
                   && a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Downloads the verified installer into a temporary folder and returns
    /// its full path. Throws on network failure or hash mismatch, leaving no
    /// partial file behind. Separated from launching so the check can be
    /// exercised without terminating the running app.
    /// </summary>
    public static async Task<string> PrepareAsync(
        UpdateRelease release, IProgress<string>? progress, CancellationToken ct)
    {
        var asset = PickAsset(release)
                    ?? throw new InvalidOperationException("Release carries no Windows installer asset.");
        if (string.IsNullOrWhiteSpace(asset.Sha256))
            throw new InvalidOperationException("Release asset has no SHA-256 digest; refusing to execute unverified installer.");

        Directory.CreateDirectory(CacheDir);
        var target = Path.Combine(CacheDir, Path.GetFileName(asset.Name));
        var part = target + ".part";

        // Fail fast with an actionable message instead of dying at 90% of a
        // 400 MB download when the system drive is nearly full.
        var root = Path.GetPathRoot(target);
        if (!string.IsNullOrEmpty(root))
        {
            try
            {
                var free = new DriveInfo(root).AvailableFreeSpace;
                if (free < asset.Size + 64L * 1024 * 1024)
                {
                    throw new InvalidOperationException(
                        $"Not enough free space on {root}: need {asset.Size / (1024 * 1024)} MB, " +
                        $"available {free / (1024 * 1024)} MB.");
                }
            }
            catch (DriveNotFoundException) { }
        }

        // A fully downloaded, hash-verified installer from a previous attempt
        // can be reused without pulling 400 MB again.
        if (File.Exists(target) && new FileInfo(target).Length == asset.Size &&
            await VerifySha256Async(target, asset.Sha256, ct).ConfigureAwait(false))
        {
            progress?.Report("installer cached");
            progress?.Report("verified");
            return target;
        }

        var urls = CandidateUrls(release, asset.Url);
        using var overallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overallCts.CancelAfter(DownloadBudget);

        Exception? lastError = null;
        foreach (var url in urls)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                progress?.Report("downloading");
                await DownloadAsync(url, part, asset.Size, overallCts.Token, progress).ConfigureAwait(false);
                if (!await VerifySha256Async(part, asset.Sha256, overallCts.Token).ConfigureAwait(false))
                {
                    TryDelete(part);
                    throw new InvalidOperationException("SHA-256 mismatch for downloaded installer.");
                }

                File.Move(part, target, overwrite: true);
                progress?.Report("verified");
                return target;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                TryDelete(part);
                lastError = new TimeoutException("Installer download timed out.");
            }
            catch (Exception ex)
            {
                TryDelete(part);
                lastError = ex;
                App.DevLog("update: source failed " + url + " — " + ex.Message);
            }
        }

        throw new InvalidOperationException(
            "Could not download a verified installer: " + (lastError?.Message ?? "all sources failed"));
    }

    /// <summary>Launches the verified Inno Setup package silently. The caller
    /// must exit right after so the installer can close and replace the app;
    /// <c>/UPDATE</c> tells the installer to start the new build on finish.
    /// </summary>
    public static void Launch(string installerPath)
    {
        var psi = new ProcessStartInfo(installerPath)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(installerPath)!,
        };
        foreach (var arg in new[]
                 {
                     "/VERYSILENT", "/SP-", "/SUPPRESSMSGBOXES", "/NORESTART",
                     "/FORCECLOSEAPPLICATIONS", "/UPDATE=1",
                 })
        {
            psi.ArgumentList.Add(arg);
        }

        var proc = Process.Start(psi)
                   ?? throw new InvalidOperationException("Failed to start the installer.");
        proc.Dispose();
    }

    private static IEnumerable<string> CandidateUrls(UpdateRelease release, string assetUrl)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in new[]
                 {
                     UpdateService.MirrorAssetUrl(assetUrl, release.Source),
                     UpdateService.MirrorAssetUrl(assetUrl, "gh-proxy.com"),
                     UpdateService.MirrorAssetUrl(assetUrl, "gh.qninq.cn"),
                     assetUrl,
                 })
        {
            if (seen.Add(candidate)) yield return candidate;
        }
    }

    private static async Task DownloadAsync(
        string url, string partPath, long expectedSize,
        CancellationToken ct, IProgress<string>? progress)
    {
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectCts.CancelAfter(ConnectBudget);
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, connectCts.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        if (expectedSize > 0 && response.Content.Headers.ContentLength is { } actual &&
            actual > 0 && actual != expectedSize)
        {
            throw new InvalidOperationException($"Unexpected content length {actual}, expected {expectedSize}.");
        }

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dest = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None,
            1024 * 1024, useAsync: true);

        var buffer = new byte[1024 * 1024];
        long total = 0;
        var lastReport = 0L;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await dest.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            total += read;
            var pct = expectedSize > 0 ? (int)Math.Min(99, total * 100 / expectedSize) : 0;
            if (total - lastReport >= 2 * 1024 * 1024 || pct >= 99)
            {
                lastReport = total;
                progress?.Report($"downloading {pct}%");
            }
        }

        if (expectedSize > 0 && total != expectedSize)
            throw new InvalidOperationException($"Truncated download: {total} of {expectedSize} bytes.");
    }

    private static async Task<bool> VerifySha256Async(string path, string expected, CancellationToken ct)
    {
        if (expected.Length != 64) return false;
        await using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        return hash.Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { App.DevLog("update: delete failed — " + ex.Message); }
    }
}
