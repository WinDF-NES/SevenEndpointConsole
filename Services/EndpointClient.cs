using System.Net.Http;
using System.Text;
using System.Text.Json;
using SevenEndpoint.Console.Models;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Thin client for the SevenEndpoint local console API (127.0.0.1 only),
/// mirroring the endpoints the web console calls: /api/state, /api/settings, /api/proc.
/// </summary>
public sealed class EndpointClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(4),
    };

    /// <summary>Base address of the local SevenEndpoint console server.</summary>
    public string BaseUrl { get; set; } = "http://127.0.0.1:8787";

    /// <summary>
    /// The engine binds its local console server to 127.0.0.1 starting at
    /// <c>_CONSOLE_PORT_BASE</c> (26080) and walks forward until a port is
    /// free — ten ports, so 26080..26089. A hard-coded 8787 never answers,
    /// which is why the dashboard kept saying "engine not connected" while the
    /// engine was running right there.
    /// <para>
    /// Discovery probes the range once and remembers the winner, so the poll
    /// loop does not pay for ten failed requests every 1.5 seconds.
    /// </para>
    /// </summary>
    /// <summary>Shared probe client. Discovery can run every ten seconds for
    /// the lifetime of the process; a fresh HttpClient per sweep burned a
    /// connection pool (and its sockets) each time for no benefit.</summary>
    private static readonly HttpClient ProbeHttp = new()
    {
        Timeout = TimeSpan.FromMilliseconds(900),
    };

    public static async Task<string?> DiscoverAsync(string? preferred = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(preferred)) candidates.Add(preferred.TrimEnd('/'));
        for (var p = 26080; p <= 26089; p++) candidates.Add("http://127.0.0.1:" + p);
        // The legacy port, in case an older engine build is still around.
        candidates.Add("http://127.0.0.1:8787");

        foreach (var url in candidates)
        {
            try
            {
                using var resp = await ProbeHttp.GetAsync(url + "/api/state");
                if (!resp.IsSuccessStatusCode) continue;

                await using var stream = await resp.Content.ReadAsStreamAsync();
                using var doc = await JsonDocument.ParseAsync(stream);
                var root = doc.RootElement;
                // A real engine answers with the state object; anything else on
                // the port is not our engine.
                if (root.ValueKind != JsonValueKind.Object) continue;
                if (!root.TryGetProperty("settings", out _) &&
                    !root.TryGetProperty("stats", out _))
                {
                    continue;
                }
                return url;
            }
            catch
            {
                // Port closed, refused or too slow: try the next one.
            }
        }

        return null;
    }

    private string Url(string path) => BaseUrl.TrimEnd('/') + path;

    public async Task<ApiState?> GetStateAsync()
    {
        using var resp = await _http.GetAsync(Url("/api/state"));
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync<ApiState>(stream, JsonOpt);
    }

    public async Task<bool> SetFlagAsync(string key, bool value)
    {
        var payload = JsonSerializer.Serialize(new Dictionary<string, object> { [key] = value });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(Url("/api/settings"), content);
        if (!resp.IsSuccessStatusCode) return false;

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
        {
            return false;
        }
        return root.TryGetProperty("applied", out var applied)
            && applied.ValueKind == JsonValueKind.Object
            && applied.TryGetProperty(key, out var v)
            && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            && v.GetBoolean() == value;
    }

    public async Task<bool> SetScanModelAsync(string model)
    {
        var payload = JsonSerializer.Serialize(new Dictionary<string, object> { ["scan_model"] = model });
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(Url("/api/settings"), content);
        if (!resp.IsSuccessStatusCode) return false;

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
        {
            return false;
        }
        return root.TryGetProperty("scan_model", out var v)
            && v.ValueKind == JsonValueKind.String
            && v.GetString() == model;
    }

    public async Task<ProcInfo?> GetProcAsync(long pid)
    {
        using var resp = await _http.GetAsync(Url("/api/proc?pid=" + pid));
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync();
        return await JsonSerializer.DeserializeAsync<ProcInfo>(stream, JsonOpt);
    }

    public void Dispose() => _http.Dispose();
}
