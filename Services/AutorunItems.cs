using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>Where an entry comes from — which decides how it is switched off.</summary>
public enum AutorunSource
{
    Registry,
    Folder,
    Task,
}

/// <summary>
/// One thing that runs when the user signs in or the machine boots.
/// <para>
/// Three very different mechanisms end up in the same list because from the
/// user's side they are one question. The identity fields at the bottom are how
/// the right mechanism is found again when the switch is flipped; they are never
/// shown.
/// </para>
/// </summary>
public sealed class AutorunItem : System.ComponentModel.INotifyPropertyChanged
{
    private bool _enabled;

    public string Name { get; init; } = "";
    public string Command { get; init; } = "";
    public AutorunSource Source { get; init; }
    public bool Machine { get; init; }

    /// <summary>Raises change notifications because the row shows the state as
    /// text as well as a switch: without it, flipping the switch would leave the
    /// label saying the opposite of the toggle beside it.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            Raise(nameof(Enabled));
            Raise(nameof(StateLabel));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));

    public string Hive { get; init; } = "";
    public string KeyPath { get; init; } = "";
    public string ValueName { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string TaskPath { get; init; } = "";

    /// <summary>True when the entry was read through the 32-bit registry view,
    /// which decides whether its approval record lives in Run or Run32.</summary>
    public bool View32 { get; init; }

    /// <summary>What the source column says. Read through Localization so the
    /// list follows the language like every other page.</summary>
    public string SourceLabel => Source switch
    {
        AutorunSource.Folder => Localization.T("Auto_SourceFolder"),
        AutorunSource.Task => Localization.T("Auto_SourceTask"),
        _ => Localization.T("Auto_SourceReg"),
    };

    public string StateLabel => Enabled ? Localization.T("Auto_On") : Localization.T("Auto_Off");

    /// <summary>The program the command line points at, for the tooltip.</summary>
    public string Target
    {
        get
        {
            var command = Command.Trim();
            if (command.Length == 0) return "";

            if (command[0] == '"')
            {
                var end = command.IndexOf('"', 1);
                return end > 1 ? command.Substring(1, end - 1) : command;
            }

            // Unquoted paths with spaces: take everything up to the first .exe,
            // which is how Windows itself resolves these strings.
            var exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? command.Substring(0, exe + 4) : command;
        }
    }
}

/// <summary>
/// Reads and toggles everything that starts with Windows.
/// <para>
/// "Off" is the same state Task Manager produces, not a deletion: registry and
/// startup-folder entries are flagged in <c>StartupApproved</c>, scheduled tasks
/// get their Enabled bit cleared. Nothing is removed from disk, so the switch is
/// always reversible — which is the only behaviour acceptable in a control that
/// sits one click away from a user's logon.
/// </para>
/// </summary>
public static class AutorunItems
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string ApprovedRun = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32 = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string ApprovedFolder = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    // ===================== read =====================

    public static List<AutorunItem> Read()
    {
        var list = new List<AutorunItem>();

        ReadHive(list, RegistryHive.CurrentUser, "HKCU");
        ReadHive(list, RegistryHive.LocalMachine, "HKLM");

        ReadFolder(list,
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            RegistryHive.CurrentUser, machine: false);
        ReadFolder(list,
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            RegistryHive.LocalMachine, machine: true);

        ReadTasks(list);

        list.Sort((a, b) =>
        {
            if (a.Machine != b.Machine) return a.Machine ? 1 : -1;
            var byName = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            return byName != 0 ? byName : string.CompareOrdinal(a.Command, b.Command);
        });

        return list;
    }

    private static void ReadHive(List<AutorunItem> list, RegistryHive hive, string hiveName)
    {
        // Both views: a 32-bit installer writes its Run entry under Wow6432Node
        // and the 64-bit view never sees it.
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            foreach (var (path, approved) in new[]
                     {
                         (RunKey, ApprovedRun),
                         (RunOnceKey, ApprovedRun),
                     })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var key = baseKey.OpenSubKey(path);
                    if (key is null) continue;

                    using var approvedKey = baseKey.OpenSubKey(view == RegistryView.Registry32 ? ApprovedRun32 : approved);

                    foreach (var name in key.GetValueNames())
                    {
                        if (string.IsNullOrEmpty(name)) continue;

                        var command = key.GetValue(name)?.ToString() ?? "";
                        if (command.Length == 0) continue;

                        // Run and RunOnce share one approval key: the value name
                        // is the identity, not the key it sits in.
                        list.Add(new AutorunItem
                        {
                            Name = name,
                            Command = command,
                            Source = AutorunSource.Registry,
                            Machine = hive == RegistryHive.LocalMachine,
                            Enabled = IsApproved(approvedKey, name),
                            Hive = hiveName,
                            KeyPath = path,
                            ValueName = name,
                            View32 = view == RegistryView.Registry32,
                        });
                    }
                }
                catch (Exception ex)
                {
                    App.DevLog($"autorun: {hiveName}\\{path} ({view}) read failed — {ex.Message}");
                }
            }
        }
    }

    private static void ReadFolder(List<AutorunItem> list, string folder,
                                   RegistryHive hive, bool machine)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;

        RegistryKey? approvedKey = null;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            approvedKey = baseKey.OpenSubKey(ApprovedFolder);
        }
        catch (Exception ex)
        {
            App.DevLog("autorun: StartupApproved\\StartupFolder read failed — " + ex.Message);
        }

        try
        {
            foreach (var file in Directory.GetFiles(folder))
            {
                var name = Path.GetFileName(file);

                // desktop.ini is the folder's own decoration, not an entry.
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                list.Add(new AutorunItem
                {
                    Name = Path.GetFileNameWithoutExtension(file),
                    Command = file,
                    Source = AutorunSource.Folder,
                    Machine = machine,
                    Enabled = IsApproved(approvedKey, name),
                    Hive = machine ? "HKLM" : "HKCU",
                    FilePath = file,
                });
            }
        }
        catch (Exception ex)
        {
            App.DevLog("autorun: startup folder scan failed — " + ex.Message);
        }
        finally
        {
            approvedKey?.Dispose();
        }
    }

    /// <summary>
    /// StartupApproved stores twelve bytes per entry; only the low bit of the
    /// first byte matters (even = on). An entry with no record at all has never
    /// been switched off, so it counts as on.
    /// </summary>
    private static bool IsApproved(RegistryKey? key, string name)
    {
        if (key is null) return true;

        try
        {
            if (key.GetValue(name) is not byte[] { Length: > 0 } raw) return true;
            return (raw[0] & 1) == 0;
        }
        catch
        {
            return true;
        }
    }

    // ===================== toggle =====================

    /// <summary>
    /// Applies the requested state. Returns null on success, or a message to
    /// show when the machine refused (usually: needs administrator).
    /// </summary>
    public static string? SetEnabled(AutorunItem item, bool on)
    {
        try
        {
            switch (item.Source)
            {
                case AutorunSource.Registry:
                    return WriteApproval(item, on, item.View32 ? ApprovedRun32 : ApprovedRun);

                case AutorunSource.Folder:
                    return WriteApproval(item, on, ApprovedFolder,
                        folder: true);

                case AutorunSource.Task:
                    return SetTask(item.TaskPath, on);

                default:
                    return "unsupported source";
            }
        }
        catch (Exception ex)
        {
            App.DevLog($"autorun: toggle '{item.Name}' failed — {ex.Message}");
            return ex.Message;
        }
    }

    private static string? WriteApproval(AutorunItem item, bool on, string approvedPath, bool folder = false)
    {
        var hive = item.Hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = baseKey.CreateSubKey(approvedPath, writable: true);
        if (key is null) return "cannot open StartupApproved";

        var value = new byte[12];
        if (on)
        {
            value[0] = 0x02;
        }
        else
        {
            value[0] = 0x03;
            var stamp = BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc());
            Array.Copy(stamp, 0, value, 4, 8);
        }

        var valueName = folder ? Path.GetFileName(item.FilePath) : item.ValueName;
        key.SetValue(valueName, value, RegistryValueKind.Binary);
        item.Enabled = on;
        return null;
    }

    // ===================== scheduled tasks =====================
    /// <summary>
    /// TASK_TRIGGER_BOOT and TASK_TRIGGER_LOGON from the Task Scheduler type
    /// library. Only these two make a task an autorun entry; a task that runs
    /// every hour is a scheduled job, not something that starts with Windows.
    /// </summary>
    private const int TriggerBoot = 8;
    private const int TriggerLogon = 9;

    private static void ReadTasks(List<AutorunItem> list)
    {
        object? service = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return;

            service = Activator.CreateInstance(type);
            if (service is null) return;

            dynamic svc = service;
            svc.Connect();
            WalkFolder(svc, svc.GetFolder("\\"), list, depth: 0);
        }
        catch (Exception ex)
        {
            App.DevLog("autorun: task enumeration failed — " + ex.Message);
        }
        finally
        {
            if (service is not null && System.Runtime.InteropServices.Marshal.IsComObject(service))
            {
                System.Runtime.InteropServices.Marshal.ReleaseComObject(service);
            }
        }
    }

    private static void WalkFolder(dynamic service, dynamic folder, List<AutorunItem> list, int depth)
    {
        if (depth > 4) return;

        try
        {
            foreach (var task in folder.GetTasks(1))
            {
                try
                {
                    if (!IsStartupTask(task)) continue;

                    list.Add(new AutorunItem
                    {
                        Name = (string)task.Name,
                        Command = TaskAction(task),
                        Source = AutorunSource.Task,
                        Machine = true,
                        Enabled = (bool)task.Enabled,
                        TaskPath = (string)task.Path,
                    });
                }
                catch (Exception ex)
                {
                    App.DevLog("autorun: task row failed — " + ex.Message);
                }
            }

            foreach (var child in folder.GetFolders(0))
            {
                WalkFolder(service, child, list, depth + 1);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("autorun: task folder failed — " + ex.Message);
        }
    }

    private static bool IsStartupTask(dynamic task)
    {
        try
        {
            foreach (var trigger in task.Definition.Triggers)
            {
                var type = (int)trigger.Type;
                if (type == TriggerLogon || type == TriggerBoot) return true;
            }
        }
        catch
        {
            // A task whose definition cannot be read is not offered: toggling it
            // would be guesswork.
        }

        return false;
    }

    private static string TaskAction(dynamic task)
    {
        try
        {
            foreach (var action in task.Definition.Actions)
            {
                if ((int)action.Type != 0) continue;   // 0 = exec
                var path = (string)action.Path;
                var arguments = (string)action.Arguments;
                return string.IsNullOrWhiteSpace(arguments) ? path : path + " " + arguments;
            }
        }
        catch
        {
        }

        return "";
    }

    /// <summary>Public entry for the elevated worker, which toggles a task with
    /// no list and no item around it.</summary>
    public static string? SetTaskEnabled(string taskPath, bool on) => SetTask(taskPath, on);

    private static string? SetTask(string taskPath, bool on)    {
        object? service = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return "task scheduler unavailable";

            service = Activator.CreateInstance(type);
            if (service is null) return "task scheduler unavailable";

            dynamic svc = service;
            svc.Connect();

            var cut = taskPath.LastIndexOf('\\');
            var folderPath = cut <= 0 ? "\\" : taskPath.Substring(0, cut);
            var name = taskPath.Substring(cut + 1);

            dynamic folder = svc.GetFolder(folderPath);
            dynamic task = folder.GetTask(name);
            task.Enabled = on;
            return null;
        }
        catch (Exception ex)
        {
            App.DevLog($"autorun: task '{taskPath}' toggle failed — {ex.Message}");
            return ex.Message;
        }
        finally
        {
            if (service is not null && System.Runtime.InteropServices.Marshal.IsComObject(service))
            {
                System.Runtime.InteropServices.Marshal.ReleaseComObject(service);
            }
        }
    }
}
