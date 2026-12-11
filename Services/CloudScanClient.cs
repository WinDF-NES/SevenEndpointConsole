using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

/// <summary>Verdict the SevenEngine cloud returns for one file.</summary>
public enum CloudVerdict
{
    /// <summary>Model score stayed below the threshold.</summary>
    Clean,
    /// <summary>Model score reached the threshold (85 by default).</summary>
    Malware,
    /// <summary>The server could not decide — typically a non-PE file.</summary>
    Error,
    /// <summary>Hash-only mode: the cloud has never seen this file and the
    /// configured scan mode forbids an upload, so there is no verdict at all.</summary>
    Unknown,
}

/// <summary>One entry of the cloud's recent-scan ring buffer.</summary>
public sealed record CloudHistoryItem(
    string Name,
    string Status,
    double? Score,
    long Size,
    long Ms,
    string Time);

/// <summary>Engine status banner data (the "Beta" page header card).</summary>
public sealed record CloudEngineInfo(
    string Engine,
    int FeatureDim,
    int Threshold,
    long UptimeSec);

/// <summary>Full result of one file scan.</summary>
public sealed record CloudScanResult(
    string Name,
    long Size,
    CloudVerdict Verdict,
    double? Score,
    string Label,
    long Ms,
    string Md5,
    string Sha256,
    bool Cached);

/// <summary>Result of a hash-only lookup (no upload).</summary>
public sealed record CloudHashResult(
    bool Found,
    CloudVerdict Verdict,
    double? Score);

/// <summary>
/// Thin client for the SevenEngine cloud scanner
/// (https://sevenengine-cloud.onrender.com). Every endpoint answers JSON and
/// sends permissive CORS, so a plain HttpClient is enough. The base address can
/// be redirected with SEVENENDPOINT_CLOUD_API for tests.
/// </summary>
public sealed class CloudScanClient : IDisposable
{
    /// <summary>Server refuses bodies larger than this anyway; we pre-check so
    /// a huge download never travels the wire.</summary>
    public const long MaxUploadBytes = 300L * 1024 * 1024;

    /// <summary>Files must start with this marker before anything is uploaded —
    /// the cloud only models PE images, and non-executables should not even be
    /// locked by the download guard.</summary>
    public const ushort MzSignature = 0x5A4D; // "MZ" little-endian

    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    // A configured system proxy must never intercept these calls: it would
    // send 127.0.0.1 traffic to a remote proxy and hang until timeout, and
    // the real cloud needs no proxy either.
    private readonly HttpClient _http = new(new HttpClientHandler
    {
        UseProxy = false,
    })
    {
        // Cold starts on the free Render tier can take tens of seconds; health
        // polling uses a shorter timeout of its own.
        Timeout = TimeSpan.FromSeconds(90),
    };

    /// <summary>Base address of the cloud scanner.</summary>
    public string BaseUrl { get; set; } =
        Environment.GetEnvironmentVariable("SEVENENDPOINT_CLOUD_API") is { Length: > 0 } env
            ? env.TrimEnd('/')
            : "https://sevenengine-cloud.onrender.com";

    private string Url(string path) => BaseUrl + path;

    /// <summary>True when the engine answers /api/health. Used by the page and
    /// by the download guard before it decides to lock a file.</summary>
    public async Task<CloudEngineInfo?> GetHealthAsync(TimeSpan? timeout = null,
        System.Threading.CancellationToken ct = default)
    {
        try
        {
            using var timer = timeout is TimeSpan t
                ? new System.Threading.CancellationTokenSource(t) : null;
            using var budget = System.Threading.CancellationTokenSource
                .CreateLinkedTokenSource(ct, timer?.Token ?? System.Threading.CancellationToken.None);
            using var resp = await _http.GetAsync(Url("/api/health"), budget.Token);
            return ParseHealth(await resp.Content.ReadAsStringAsync(budget.Token));
        }
        catch
        {
            return null;
        }
    }

    private static CloudEngineInfo? ParseHealth(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            {
                return null;
            }

            string engine = root.TryGetProperty("engine", out var e) && e.ValueKind == JsonValueKind.String
                ? e.GetString() ?? "" : "";
            int dim = root.TryGetProperty("feature_dim", out var fd) && fd.TryGetInt32(out var d) ? d : 0;
            int thr = root.TryGetProperty("threshold", out var th) && th.TryGetInt32(out var t) ? t : 85;
            long up = root.TryGetProperty("uptime_sec", out var up2) && up2.TryGetInt64(out var u) ? u : 0;
            return new CloudEngineInfo(engine, dim, thr, up);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Recent scans from the server-side ring buffer (max 500).</summary>
    public async Task<System.Collections.Generic.IReadOnlyList<CloudHistoryItem>?> GetHistoryAsync(
        int limit = 30, TimeSpan? timeout = null, System.Threading.CancellationToken ct = default)
    {
        try
        {
            // A cold Render instance can take tens of seconds to answer. The
            // page's history card must fail fast to "offline" rather than hold
            // the whole page load hostage.
            using var timer = timeout is TimeSpan t
                ? new System.Threading.CancellationTokenSource(t) : null;
            using var budget = System.Threading.CancellationTokenSource
                .CreateLinkedTokenSource(ct, timer?.Token ?? System.Threading.CancellationToken.None);
            using var resp = await _http.GetAsync(Url($"/api/history?limit={limit}"), budget.Token);
            if (!resp.IsSuccessStatusCode) return null;
            var body = await resp.Content.ReadAsStringAsync(budget.Token);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True ||
                !root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var list = new System.Collections.Generic.List<CloudHistoryItem>();
            foreach (var it in items.EnumerateArray())
            {
                list.Add(new CloudHistoryItem(
                    Str(it, "name"),
                    Str(it, "status"),
                    Num(it, "score"),
                    Lng(it, "size"),
                    Lng(it, "ms"),
                    Str(it, "time")));
            }
            return list;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Uploads the file for a full scan. Returns null on transport/HTTP failure.
    /// Callers must have checked the size and the MZ marker first.
    /// </summary>
    public async Task<CloudScanResult?> ScanFileAsync(string path,
        System.Threading.CancellationToken ct = default)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await ScanFileAsync(fs, Path.GetFileName(path), ct);
    }

    /// <summary>
    /// Runs the configured <paramref name="mode"/> against one seekable stream.
    /// <list type="bullet">
    /// <item>Adaptive — hash lookup, full upload only on a miss (the default).</item>
    /// <item>Quick — hash lookup only; a miss answers <see cref="CloudVerdict.Unknown"/>.</item>
    /// <item>Full — straight upload, no lookup.</item>
    /// </list>
    /// <para>
    /// A third rule overrides all three: while 隐私保护 is on, every mode behaves
    /// as <c>Quick</c>. The file itself never leaves the machine, so a miss
    /// answers "unknown" rather than "safe".
    /// </para>
    /// <paramref name="progress"/> receives 0..1 across whichever phases run.
    /// Returns null only when the transport/HTTP itself failed.
    /// </summary>
    public Task<CloudScanResult?> ScanAsync(Stream stream, string displayName,
        AppSettings.CloudScanMode mode, Action<double>? progress = null,
        System.Threading.CancellationToken ct = default)
        // Hashing a few hundred MB is CPU work, and an async method runs on its
        // caller's context until the first await that actually yields. Called
        // from a UI button, the whole SHA-256 loop used to execute on the UI
        // thread and the window went "not responding" for the entire read.
        // Hop to the pool once, up front; the progress callback marshals itself.
        => Task.Run(() => ScanAsyncCore(stream, displayName, mode, progress, ct), ct);

    private async Task<CloudScanResult?> ScanAsyncCore(Stream stream, string displayName,
        AppSettings.CloudScanMode mode, Action<double>? progress,
        System.Threading.CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            // 隐私保护 is a promise about bytes, not about the verdict: with it on
            // the engine may look at the hash and nothing else. Capping here — at
            // the single point every scan goes through — is what makes the switch
            // true. Gating it per call site would have left "完整上传" free to walk
            // straight past the promise the settings page just made.
            if (AppSettings.PrivacyOnly && mode != AppSettings.CloudScanMode.Quick)
            {
                App.DevLog($"privacy: scan mode capped to hash-only ({mode} -> Quick) for {displayName}");
                mode = AppSettings.CloudScanMode.Quick;
            }

            long length = stream.CanSeek ? stream.Length : 0;
            var sha256 = "";
            double uploadBase = 0;

            if (mode != AppSettings.CloudScanMode.Full)
            {
                sha256 = await HashSha256Async(stream, length, progress, ct);
                if (stream.CanSeek) stream.Seek(0, SeekOrigin.Begin);
                progress?.Invoke(0.25);

                var known = await LookupHashAsync(sha256, ct);
                if (known is { Found: true })
                {
                    progress?.Invoke(1.0);
                    return new CloudScanResult(
                        displayName, length, known.Verdict, known.Score,
                        known.Verdict == CloudVerdict.Malware ? "malware" : "clean", 0,
                        "", sha256, Cached: true);
                }

                if (mode == AppSettings.CloudScanMode.Quick)
                {
                    // A miss means "never seen", not "safe". The mode forbids
                    // uploading, so the only honest answer is "unknown".
                    progress?.Invoke(1.0);
                    return new CloudScanResult(displayName, length, CloudVerdict.Unknown,
                        null, "", 0, "", sha256, Cached: false);
                }

                uploadBase = 0.3;
                progress?.Invoke(uploadBase);
            }

            using var content = new MultipartFormDataContent();
            Stream body = progress is null
                ? stream
                : new ProgressStream(stream, length, f => progress(uploadBase + (1 - uploadBase) * f));
            // StreamContent disposes its stream with the request. The caller
            // owns this one and rewinds it for the next scan attempt.
            var fileContent = new StreamContent(new NonDisposingStream(body));
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(fileContent, "file", displayName);

            using var resp = await _http.PostAsync(Url("/api/scan"), content, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var parsed = ParseScan(await resp.Content.ReadAsStringAsync(ct));
            progress?.Invoke(1.0);
            // The upload answer carries no digest of its own in some builds;
            // keep the one we computed when we were allowed to hash.
            return parsed is null || sha256.Length == 0 ? parsed : parsed with { Sha256 = parsed.Sha256.Length == 0 ? sha256 : parsed.Sha256 };
        }
        catch (OperationCanceledException)
        {
            throw; // cancellation is not a transport failure
        }
        catch (Exception ex)
        {
            App.DevLog("cloud scan: upload failed — " + ex.Message);
            return null;
        }
    }

    /// <summary>Delegating stream whose Dispose leaves the underlying stream
    /// open. Only used to keep StreamContent from stealing ownership.</summary>
    private sealed class NonDisposingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
            => inner.ReadAsync(buffer, offset, count, ct);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        protected override void Dispose(bool disposing) { /* caller owns inner */ }
    }

    /// <summary>SHA-256 of the stream, reporting 0..0.25 as it reads. Leaves the
    /// position at the end; the caller rewinds before uploading.</summary>
    private static async Task<string> HashSha256Async(Stream stream, long length,
        Action<double>? progress, System.Threading.CancellationToken ct)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        var buffer = new byte[64 * 1024];
        long total = 0;
        int n;
        while ((n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            sha.TransformBlock(buffer, 0, n, null, 0);
            total += n;
            if (length > 0) progress?.Invoke(Math.Min(0.25, 0.25 * (double)total / length));
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash ?? Array.Empty<byte>()).ToLowerInvariant();
    }

    /// <summary>
    /// Uploads from a caller-owned stream. The download guard passes its
    /// exclusive handle here — the file must never be reopened from disk while
    /// it is supposed to be locked. The stream is left wherever it ends up;
    /// position it before calling.
    /// <para>
    /// Refused outright while 隐私保护 is on: there is no hash to fall back on
    /// without reading the stream again, and silently uploading "just this one"
    /// is exactly the behaviour the switch rules out. Callers that must still
    /// get an answer go through <see cref="ScanAsync"/>, which downgrades to a
    /// lookup instead.
    /// </para>
    /// </summary>
    public async Task<CloudScanResult?> ScanFileAsync(Stream stream, string displayName,
        System.Threading.CancellationToken ct = default)
    {
        if (AppSettings.PrivacyOnly)
        {
            App.DevLog($"privacy: upload refused for {displayName}");
            return null;
        }
        try
        {
            using var content = new MultipartFormDataContent();
            // Match ScanAsync: HttpContent must not take ownership of a stream
            // that belongs to the caller (the download guard keeps its lock).
            var fileContent = new StreamContent(new NonDisposingStream(stream));
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(fileContent, "file", displayName);

            using var resp = await _http.PostAsync(Url("/api/scan"), content, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return ParseScan(await resp.Content.ReadAsStringAsync(ct));
        }
        catch (OperationCanceledException)
        {
            throw; // preserve the caller's cancellation contract
        }
        catch
        {
            return null;
        }
    }

    private static CloudScanResult? ParseScan(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True) return null;

            return new CloudScanResult(
                Str(root, "name"),
                Lng(root, "size"),
                ParseVerdict(Str(root, "status")),
                Num(root, "score"),
                Str(root, "label"),
                Lng(root, "ms"),
                Str(root, "md5"),
                Str(root, "sha256"),
                root.TryGetProperty("cached", out var c) && c.ValueKind == JsonValueKind.True);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Hash-only lookup against the server's cache — no upload. A miss means
    /// "the cloud has never seen this file", not "safe"; the caller must fall
    /// back to a full scan before lifting the lock.
    /// </summary>
    public async Task<CloudHashResult?> LookupHashAsync(string hexHash,
        System.Threading.CancellationToken ct = default)
    {
        try
        {
            // The cloud validates the field name: "md5" or "sha256". A bare
            // "hash" key is rejected with 400, which used to silently disable
            // every hash-only lookup (the caller then fell through to upload).
            using var content = new StringContent(
                JsonSerializer.Serialize(new { sha256 = hexHash.ToLowerInvariant() }),
                System.Text.Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(Url("/api/scan/hash"), content, ct);
            if (!resp.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            {
                return null;
            }

            if (!root.TryGetProperty("found", out var found) || found.ValueKind != JsonValueKind.True)
            {
                return new CloudHashResult(false, CloudVerdict.Error, null);
            }

            return new CloudHashResult(
                true,
                ParseVerdict(Str(root, "status")),
                Num(root, "score"));
        }
        catch (OperationCanceledException)
        {
            // A cancelled quick/hash-only scan is not a cache miss. Swallowing
            // this exception made ScanAsync return "unknown" (or continue to an
            // upload in adaptive mode) after the user had pressed Cancel.
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reads the first two bytes and compares against "MZ". Anything
    /// unreadable counts as not-a-PE: the guard leaves such files alone.</summary>
    public static bool LooksLikeExecutable(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> buf = stackalloc byte[2];
            return fs.Read(buf) == 2 && System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(buf) == MzSignature;
        }
        catch
        {
            return false;
        }
    }

    private static CloudVerdict ParseVerdict(string status) => status switch
    {
        "malware" => CloudVerdict.Malware,
        "clean" => CloudVerdict.Clean,
        _ => CloudVerdict.Error,
    };

    private static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    private static double? Num(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
        if (v.ValueKind == JsonValueKind.Null) return null;
        return null;
    }

    private static long Lng(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)
            ? l : 0;

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// Read-only wrapper that reports how much of the underlying stream has been
/// consumed, so the upload phase of a scan can drive the progress bar. The
/// base stream stays open - the caller owns its lifetime.
/// </summary>
internal sealed class ProgressStream : Stream
{
    private readonly Stream _base;
    private readonly long _length;
    private readonly Action<double> _onProgress;
    private long _pos;

    public ProgressStream(Stream baseStream, long length, Action<double> onProgress)
    {
        _base = baseStream;
        _length = length;
        _onProgress = onProgress;
    }

    public override bool CanRead => true;
    // Seekable on purpose: without it HttpClient falls back to chunked
    // transfer, which many simple server stacks (and our test fake) refuse —
    // the upload then arrives with no length and no body at all.
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;
    public override long Position { get => _pos; set => throw new NotSupportedException(); }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _pos + offset,
            _ => _length + offset,
        };
        _base.Seek(target, SeekOrigin.Begin);
        _pos = target;
        return _pos;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = _base.Read(buffer, offset, count);
        if (n > 0)
        {
            _pos += n;
            if (_length > 0)
            {
                _onProgress(Math.Min(1.0, (double)_pos / _length));
            }
        }
        return n;
    }

    public override async System.Threading.Tasks.Task<int> ReadAsync(byte[] buffer, int offset, int count, System.Threading.CancellationToken ct)
    {
        var n = await _base.ReadAsync(buffer.AsMemory(offset, count), ct);
        if (n > 0)
        {
            _pos += n;
            if (_length > 0)
            {
                _onProgress(Math.Min(1.0, (double)_pos / _length));
            }
        }
        return n;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    // The guard's using-statement disposes the real stream; this wrapper is
    // deliberately passive so HttpClient's own disposal cannot close it early.
    protected override void Dispose(bool disposing) { }
}
