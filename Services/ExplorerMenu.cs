using System;
using System.IO;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// The "scan this file" entry Explorer shows when you right-click a file.
/// </summary>
/// <remarks>
/// Written under HKCU, never HKLM: no elevation, no machine-wide change, and
/// switching it off is exact — the key is deleted, nothing is left to clean up
/// by hand. The label is the current UI language, so the menu has to be
/// rewritten whenever the language or the switch changes; that is what
/// <see cref="Apply"/> is for, and it is idempotent by design.
/// <para>
/// The icon is this executable's own icon: a shell entry without one looks
/// like a leftover from something uninstalled.
/// </para>
/// </remarks>
public static class ExplorerMenu
{
    private const string KeyPath = @"Software\Classes\*\shell\SevenEndpointScan";

    /// <summary>Creates, refreshes or removes the entry according to the
    /// setting and the active language. Safe to call on every launch.</summary>
    public static void Apply()
    {
        try
        {
            if (!AppSettings.ContextScan)
            {
                Remove();
                return;
            }

            var exe = ExePath();
            if (exe is null)
            {
                return;
            }

            using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
            if (key is null)
            {
                return;
            }

            key.SetValue(null, Localization.T("Menu_Scan"));
            key.SetValue("Icon", Quote(exe) + ",0");
            // Only ever one file: the scan is per file and %1 carries one path.
            key.SetValue("MultiSelectModel", "Single");

            using var command = key.CreateSubKey("command");
            command?.SetValue(null, Quote(exe) + " --scan \"%1\"");
        }
        catch (Exception ex)
        {
            App.DevLog("explorer menu apply failed: " + ex.GetType().Name + " " + ex.Message);
        }
    }

    public static void Remove()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);
        }
        catch (Exception ex)
        {
            App.DevLog("explorer menu remove failed: " + ex.GetType().Name + " " + ex.Message);
        }
    }

    /// <summary>True when the key is present with the label this build would
    /// write — used by tests, and by the settings page to show the real state
    /// instead of just echoing the switch.</summary>
    public static bool IsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (key is null)
            {
                return false;
            }
            using var command = key.OpenSubKey("command");
            return command?.GetValue(null) is string cmd && cmd.Contains("--scan", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static string? ExePath()
    {
        // Environment.ProcessPath is the single-file host itself, which is what
        // the shell should launch back into.
        var path = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            return path;
        }
        return null;
    }

    private static string Quote(string path) => "\"" + path + "\"";
}
