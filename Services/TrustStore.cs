using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SevenEndpoint.Console.Services;

/// <summary>One permanently-trusted (or permanently-denied) program.</summary>
public sealed record TrustEntry(
    string Hash, string Path, string Decision, string Behavior, DateTime Time);

/// <summary>One row of the permission-chain request log.</summary>
public sealed record RequestLogEntry(
    DateTime Time, string Program, string Behavior, string Detail, string Advice, string Decision);

/// <summary>
/// Persistent store for the behaviour-consent system: per-program decisions
/// ("allow once" is deliberately NOT stored — only the permanent verdicts are),
/// the request log the permission-chain page renders, and cached engine advice
/// so a program is model-scanned once, not on every request.
/// <para>File: %LOCALAPPDATA%\SevenEndpoint\trust-store.json — a plain JSON
/// document like settings.json, written atomically through a temp file.</para>
/// </summary>
public static class TrustStore
{
    private static readonly object Gate = new();
    // AddLog (worker thread) and SetDecision (UI thread) both persist; without
    // a separate write gate they race on the same .tmp file and lose decisions.
    private static readonly object SaveGate = new();
    private static readonly List<TrustEntry> Entries = new();
    private static readonly List<RequestLogEntry> Logs = new();
    private static readonly Dictionary<string, string> AdviceCache = new(StringComparer.OrdinalIgnoreCase);

    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SevenEndpoint", "trust-store.json");

    /// <summary>Cache-busting suffix so the JsonRoundTrip reuses the settings
    /// serializer options without coupling the two files.</summary>
    private static readonly JsonSerializerOptions JsonOpt = new() { WriteIndented = true };

    public static event Action? Changed;

    public static IReadOnlyList<TrustEntry> Trusted
    {
        get { lock (Gate) return Entries.ToList(); }
    }

    public static IReadOnlyList<RequestLogEntry> LogEntries
    {
        get { lock (Gate) return Logs.ToList(); }
    }

    public static int LogCount { get { lock (Gate) return Logs.Count; } }

    static TrustStore() => Load();

    /// <summary>SHA-256 of the full path: the store key survives file renames
    /// that keep the identity, and never leaks real paths into the JSON.</summary>
    public static string HashPath(string path)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(
            path.Trim().TrimEnd('\\').ToLowerInvariant()));
        return Convert.ToHexString(bytes)[..32];
    }

    /// <summary>The stored permanent decision for a program, or null when the
    /// program has never been judged ("ask every time" is the default).</summary>
    public static string? GetDecision(string programPath)
    {
        var hash = HashPath(programPath);
        lock (Gate)
        {
            return Entries.FirstOrDefault(e => e.Hash == hash)?.Decision;
        }
    }

    public static void SetDecision(string programPath, string decision, string behavior)
    {
        var hash = HashPath(programPath);
        lock (Gate)
        {
            Entries.RemoveAll(e => e.Hash == hash);
            Entries.Insert(0, new TrustEntry(hash, programPath, decision, behavior, DateTime.Now));
            if (Entries.Count > 500) Entries.RemoveRange(500, Entries.Count - 500);
        }
        Save();
        RaiseChanged();
    }

    public static void Remove(string hash)
    {
        lock (Gate) Entries.RemoveAll(e => e.Hash == hash);
        Save();
        RaiseChanged();
    }

    public static void ClearAll()
    {
        lock (Gate) Entries.Clear();
        Save();
        RaiseChanged();
    }

    public static void AddLog(string program, string behavior, string detail,
        string advice, string decision)
    {
        lock (Gate)
        {
            Logs.Insert(0, new RequestLogEntry(DateTime.Now, program, behavior, detail, advice, decision));
            if (Logs.Count > 300) Logs.RemoveRange(300, Logs.Count - 300);
        }
        Save();
        RaiseChanged();
    }

    public static void ClearLogs()
    {
        lock (Gate) Logs.Clear();
        Save();
        RaiseChanged();
    }

    /// <summary>Cached engine advice for one program ("deny" / "allow" /
    /// "unknown"). Prevents a model inference on every single request.</summary>
    public static string? GetAdvice(string programPath)
    {
        lock (Gate)
        {
            return AdviceCache.TryGetValue(HashPath(programPath), out var v) ? v : null;
        }
    }

    public static void SetAdvice(string programPath, string advice)
    {
        lock (Gate) AdviceCache[HashPath(programPath)] = advice;
        Save();
    }

    public static void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { App.DevLog("trust store: changed handler — " + ex.Message); }
    }

    // ============================ persistence ============================

    private static void Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(StorePath));
            var root = doc.RootElement;
            if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in entries.EnumerateArray())
                {
                    var hash = Str(e, "hash"); var path = Str(e, "path");
                    var decision = Str(e, "decision"); var behavior = Str(e, "behavior");
                    var time = e.TryGetProperty("time", out var t) && t.ValueKind == JsonValueKind.String
                        && DateTime.TryParse(t.GetString(), CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out var parsed) ? parsed : DateTime.Now;
                    if (hash.Length > 0 && path.Length > 0 && decision.Length > 0)
                        Entries.Add(new TrustEntry(hash, path, decision, behavior, time));
                }
            }
            if (root.TryGetProperty("logs", out var logs) && logs.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in logs.EnumerateArray())
                {
                    var time = e.TryGetProperty("time", out var t) && t.ValueKind == JsonValueKind.String
                        && DateTime.TryParse(t.GetString(), CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out var parsed) ? parsed : DateTime.Now;
                    Logs.Add(new RequestLogEntry(time, Str(e, "program"), Str(e, "behavior"),
                        Str(e, "detail"), Str(e, "advice"), Str(e, "decision")));
                }
            }
            if (root.TryGetProperty("advice", out var advice) && advice.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in advice.EnumerateObject())
                    AdviceCache[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : "";
            }
        }
        catch (Exception ex)
        {
            App.DevLog("trust store: load failed — " + ex.Message);
        }
    }

    private static void Save()
    {
        lock (SaveGate)
        {
        try
        {
            List<TrustEntry> entries; List<RequestLogEntry> logs;
            Dictionary<string, string> advice;
            lock (Gate)
            {
                entries = Entries.ToList(); logs = Logs.ToList(); advice = new(AdviceCache);
            }

            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteStartArray("entries");
                foreach (var e in entries)
                {
                    w.WriteStartObject();
                    w.WriteString("hash", e.Hash);
                    w.WriteString("path", e.Path);
                    w.WriteString("decision", e.Decision);
                    w.WriteString("behavior", e.Behavior);
                    w.WriteString("time", e.Time.ToString("O", CultureInfo.InvariantCulture));
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("logs");
                foreach (var l in logs)
                {
                    w.WriteStartObject();
                    w.WriteString("time", l.Time.ToString("O", CultureInfo.InvariantCulture));
                    w.WriteString("program", l.Program);
                    w.WriteString("behavior", l.Behavior);
                    w.WriteString("detail", l.Detail);
                    w.WriteString("advice", l.Advice);
                    w.WriteString("decision", l.Decision);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartObject("advice");
                foreach (var kv in advice) w.WriteString(kv.Key, kv.Value);
                w.WriteEndObject();
                w.WriteEndObject();
            }

            var tmp = StorePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, ms.ToArray());
            File.Move(tmp, StorePath, overwrite: true);
        }
        catch (Exception ex)
        {
            App.DevLog("trust store: save failed — " + ex.Message);
        }
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}

/// <summary>INotifyPropertyChanged shim for rows rendered by the permission
/// chain page without the full view-model machinery.</summary>
public sealed class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
