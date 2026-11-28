using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// One installed program, as recorded by its uninstall registry entry.
/// </summary>
public sealed class InstalledApp
{
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string InstallLocation { get; init; } = "";
    public string UninstallString { get; init; } = "";
    public string QuietUninstallString { get; init; } = "";
    public long SizeKb { get; init; }

    public string Hive { get; init; } = "";
    public string KeyPath { get; init; } = "";
    public bool View32 { get; init; }

    /// <summary>EstimatedSize is stored in KB by every installer we know of.</summary>
    public string SizeLabel
    {
        get
        {
            if (SizeKb <= 0) return "";
            if (SizeKb >= 1024 * 1024) return $"{SizeKb / 1048576.0:0.#} GB";
            if (SizeKb >= 1024) return $"{SizeKb / 1024.0:0.#} MB";
            return $"{SizeKb} KB";
        }
    }

    // A DataTemplate's DataContext is the row itself, so {Binding Strings.X} only
    // resolves when the row exposes this. The singleton also raises a null-name
    // PropertyChanged on language switch, so the buttons relabel live.
    public ViewModels.StringsViewModel Strings => ViewModels.StringsViewModel.Instance;

    /// <summary>Second line of the row: version and publisher, whichever exist.</summary>
    public string Subtitle
    {
        get
        {
            var parts = new List<string>(2);
            if (Version.Length > 0) parts.Add(Version);
            if (Publisher.Length > 0) parts.Add(Publisher);
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>
/// Reads the Add/Remove Programs list and removes entries from it.
/// <para>
/// A normal uninstall runs whatever the vendor registered, which is the only
/// removal that leaves the product in a supported state. A forced removal is
/// offered for the entries whose own uninstaller is missing, broken or was
/// never there — it ends the program's processes, deletes the install folder and
/// drops the registry record, and says so before doing it.
/// </para>
/// </summary>
public static class InstalledApps
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>HKCU last: a per-user install sits beside a machine-wide one with
    /// the same name often enough that the order matters for readability.</summary>
    public static List<InstalledApp> Read()
    {
        var list = new List<InstalledApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Collect(list, seen, RegistryHive.LocalMachine, "HKLM", RegistryView.Registry64);
        Collect(list, seen, RegistryHive.LocalMachine, "HKLM", RegistryView.Registry32);
        Collect(list, seen, RegistryHive.CurrentUser, "HKCU", RegistryView.Registry64);

        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    private static void Collect(List<InstalledApp> list, HashSet<string> seen,
                                RegistryHive hive, string hiveName, RegistryView view)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var root = baseKey.OpenSubKey(UninstallKey);
            if (root is null) return;

            foreach (var subName in root.GetSubKeyNames())
            {
                try
                {
                    using var key = root.OpenSubKey(subName);
                    if (key is null) continue;

                    var name = key.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    // SystemComponent marks redistributables and patches that
                    // Programs & Features deliberately hides.
                    if (key.GetValue("SystemComponent") is int systemComponent && systemComponent == 1) continue;

                    // Updates are children of a parent product and removing the
                    // child on its own leaves a broken install.
                    if (key.GetValue("ParentKeyName") is string parent && parent.Length > 0) continue;

                    var uninstall = key.GetValue("UninstallString") as string ?? "";
                    var quiet = key.GetValue("QuietUninstallString") as string ?? "";
                    if (uninstall.Length == 0 && quiet.Length == 0) continue;

                    var identity = $"{hiveName}|{view}|{subName}";
                    if (!seen.Add(identity)) continue;

                    list.Add(new InstalledApp
                    {
                        Name = name!.Trim(),
                        Version = (key.GetValue("DisplayVersion") as string ?? "").Trim(),
                        Publisher = (key.GetValue("Publisher") as string ?? "").Trim(),
                        InstallLocation = (key.GetValue("InstallLocation") as string ?? "").Trim(),
                        UninstallString = uninstall,
                        QuietUninstallString = quiet,
                        SizeKb = key.GetValue("EstimatedSize") is int size ? size : 0,
                        Hive = hiveName,
                        KeyPath = UninstallKey + "\\" + subName,
                        View32 = view == RegistryView.Registry32,
                    });
                }
                catch (Exception ex)
                {
                    App.DevLog($"uninstall: entry '{subName}' skipped — {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog($"uninstall: {hiveName} ({view}) read failed — {ex.Message}");
        }
    }

    /// <summary>
    /// Runs the vendor's uninstaller. Returns null when it was started (the user
    /// is then talking to the vendor's own wizard), otherwise why it was not.
    /// </summary>
    public static string? LaunchUninstall(InstalledApp app)
    {
        var command = app.QuietUninstallString.Length > 0
            ? app.QuietUninstallString
            : app.UninstallString;

        if (command.Length == 0) return "no uninstall command";

        try
        {
            // UninstallString is a full command line, not a path: keep it intact
            // and let the shell split it, otherwise "MsiExec.exe /X{...}" breaks.
            var info = new ProcessStartInfo("cmd.exe")
            {
                Arguments = "/c " + command,
                UseShellExecute = true,
                WorkingDirectory = Environment.SystemDirectory,
            };

            Process.Start(info);
            return null;
        }
        catch (Exception ex)
        {
            App.DevLog($"uninstall: launch '{app.Name}' failed — {ex.Message}");
            return ex.Message;
        }
    }

    /// <summary>
    /// Ends the program, deletes its folder and drops its registry record, in an
    /// elevated worker. Returns null on success, or the failure report.
    /// </summary>
    public static string? ForceRemove(InstalledApp app)
    {
        return Elevation.Run("remove-app", new
        {
            app.KeyPath,
            app.Hive,
            app.View32,
            app.InstallLocation,
        });
    }

    /// <summary>
    /// True when the install path looks like a real program folder. Removing an
    /// empty or drive-root path would delete half the disk, so the button that
    /// calls this stays disabled otherwise.
    /// </summary>
    public static bool HasSafeLocation(InstalledApp app)
    {
        var folder = app.InstallLocation;
        if (string.IsNullOrWhiteSpace(folder)) return false;

        try
        {
            var full = Path.GetFullPath(folder).TrimEnd('\\');
            if (full.Length < 4) return false;                     // C:\
            if (full.EndsWith(":\\Windows", StringComparison.OrdinalIgnoreCase)) return false;
            if (full.IndexOf("\\Windows\\", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (full.EndsWith(":\\Program Files", StringComparison.OrdinalIgnoreCase)) return false;
            if (full.EndsWith(":\\Program Files (x86)", StringComparison.OrdinalIgnoreCase)) return false;
            return Directory.Exists(full);
        }
        catch
        {
            return false;
        }
    }
}
