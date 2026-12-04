using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Persistent values written by host actions such as
/// <c>set:autoCleanHours=12</c> or <c>set:bridgePort=30000</c>. Plugin
/// overlays from modification plugins are deliberately transient (disable the
/// plugin, the overlay disappears), but a value the user clicked in a plugin
/// page has to survive a restart — otherwise the "改 12 小时一次" button is a
/// lie. This tiny store is the durable counterpart to AppSettings' overlay
/// table.
/// <para>
/// Keys are case-insensitive, values are strings, file is JSON in the same
/// LOCALAPPDATA folder as the rest of the console state. Missing / corrupt
/// files degrade to an empty table.
/// </para>
/// </summary>
public static class PluginPreferences
{
    private static readonly object Gate = new();
    private static Dictionary<string, string> _values =
        new(StringComparer.OrdinalIgnoreCase);

    private static string Path =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SevenEndpoint", "plugin-prefs.json");

    static PluginPreferences() => Load();

    public static string? Get(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        lock (Gate) return _values.TryGetValue(key.Trim(), out var v) ? v : null;
    }

    public static void Set(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (Gate) _values[key.Trim()] = value ?? "";
        Save();
    }

    private static void Load()
    {
        try
        {
            if (!File.Exists(Path)) return;
            var data = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path));
            if (data is not null)
            {
                lock (Gate)
                {
                    _values.Clear();
                    foreach (var kv in data)
                        if (!string.IsNullOrWhiteSpace(kv.Key)) _values[kv.Key] = kv.Value ?? "";
                }
            }
        }
        catch (Exception) { /* corrupt prefs: empty table is a safe fallback */ }
    }

    private static void Save()
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir!);
            string json;
            lock (Gate) json = JsonSerializer.Serialize(_values);
            File.WriteAllText(Path, json);
        }
        catch (Exception ex)
        {
            App.DevLog("plugin prefs save failed: " + ex.Message);
        }
    }
}
