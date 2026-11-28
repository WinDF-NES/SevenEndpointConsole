using System;
using System.IO;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// "Start with Windows" through the per-user Run key.
///
/// No shortcut file and no installer: HKCU\...\Run is the lightest mechanism
/// available to an unpackaged app, needs no elevation, and shows up in Task
/// Manager's startup list so the user can also switch it off there.
///
/// The entry always carries --startup so the console knows the launch came from
/// logon and can stay in the tray instead of popping a window over the desktop.
/// </summary>
public static class Autorun
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SevenEndpointConsole";

    /// <summary>Command line written to the Run key.</summary>
    public static string Command =>
        $"\"{Environment.ProcessPath}\" --startup";

    public static bool IsEnabled =>
        ReadValue() is { Length: > 0 };

    /// <summary>What the Run key currently holds (null when absent).</summary>
    public static string? CurrentValue => ReadValue();

    public static bool Enable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null) return false;
            key.SetValue(ValueName, Command, RegistryValueKind.String);
            App.DevLog($"autorun enabled: {Command}");
            return true;
        }
        catch (Exception ex)
        {
            App.DevLog("autorun enable failed: " + ex.Message);
            return false;
        }
    }

    public static bool Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key?.GetValue(ValueName) is null) return true;
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            App.DevLog("autorun disabled");
            return true;
        }
        catch (Exception ex)
        {
            App.DevLog("autorun disable failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Re-points the entry when the console was moved (or re-published under a
    /// new path) — a stale value would silently launch an old copy at logon.
    /// </summary>
    public static bool EnsureCurrentPath()
    {
        if (!IsEnabled) return false;

        var current = ReadValue();
        if (string.Equals(current, Command, StringComparison.OrdinalIgnoreCase))
        {
            return false; // already correct
        }

        App.DevLog($"autorun path refresh: [{current}] -> [{Command}]");
        return Enable();
    }

    private static string? ReadValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) as string;
        }
        catch
        {
            return null;
        }
    }
}
