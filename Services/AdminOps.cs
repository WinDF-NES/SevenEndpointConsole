using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Security.AccessControl;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// The operations that need administrator rights to land. Each one is invoked
/// by name from <see cref="Elevation.Run"/> and runs inside the elevated worker,
/// so everything here must be safe to call with no UI and no shell.
/// </summary>
public static class AdminOps
{
    public static Elevation.OpResult Run(string verb, string payloadJson)
    {
        try
        {
            return verb switch
            {
                "hosts" => WriteHosts(payloadJson),
                "task" => SetTask(payloadJson),
                "remove-app" => RemoveApp(payloadJson),
                "boost" => Boost(payloadJson),
                "grant-policy-access" => GrantPolicyAccess(),
                _ => Fail("unknown operation: " + verb),
            };
        }
        catch (Exception ex)
        {
            App.DevLog($"admin op '{verb}' failed — {ex.Message}");
            return Fail(ex.Message);
        }
    }

    /// <summary>
    /// One-time elevation for maximum lock mode: creates the two HKCU policy
    /// hives if missing and grants the signed-in user write/delete on them.
    /// Windows 11 defaults those hives to SYSTEM/Administrators only, without
    /// this the anti-logoff / anti-regedit policy layer cannot land in a
    /// user-level install. The elevated worker does nothing else.
    /// </summary>
    private static Elevation.OpResult GrantPolicyAccess()
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User
                  ?? throw new InvalidOperationException("no user SID");
        const RegistryRights rights =
            RegistryRights.ReadKey | RegistryRights.SetValue |
            RegistryRights.CreateSubKey | RegistryRights.Delete;

        foreach (var path in new[] { LockHardening.SystemPolicies, LockHardening.ExplorerPolicies })
        {
            using var key = Registry.CurrentUser.CreateSubKey(path, writable: true)
                            ?? throw new InvalidOperationException("cannot create " + path);
            var sec = key.GetAccessControl();
            sec.AddAccessRule(new RegistryAccessRule(sid, rights,
                InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
            key.SetAccessControl(sec);
        }
        App.DevLog("policy access granted to current user");
        LockStateVault.Audit("policy access granted");
        return Ok("policy access granted");
    }

    private static Elevation.OpResult Ok(string message = "") =>
        new() { Ok = true, Message = message };

    private static Elevation.OpResult Fail(string message) =>
        new() { Ok = false, Message = message };

    // ===================== boost =====================

    /// <summary>
    /// The two boost operations that need administrator rights: the power
    /// plan and the disk trim.
    /// <para>
    /// The payload names the operation, never the command. The worker builds
    /// the command line itself, so nothing that arrives from the outside can
    /// become an argument: an elevated process that runs whatever it is told
    /// to is the worst possible shape for this code.
    /// </para>
    /// </summary>
    private static Elevation.OpResult Boost(string payloadJson)
    {
        var payload = JsonSerializer.Deserialize<BoostPayload>(payloadJson);
        if (payload is null) return Fail("empty payload");

        string file;
        string[] args;

        switch (payload.Op)
        {
            case "power":
                // The plan is hidden by default on a stock machine; duplicate
                // it once, then switch to it.
                RunTool("powercfg", "/duplicatescheme",
                        "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
                file = "powercfg";
                args = new[] { "/setactive", "e9a42b02-d5df-448d-aa00-03f14749eb61" };
                break;

            case "trim":
                var drive = (payload.Drive ?? "C:").Trim();
                // A drive letter and nothing else.
                if (drive.Length != 2 || !char.IsLetter(drive[0]) || drive[1] != ':')
                {
                    return Fail("bad drive");
                }
                file = "defrag";
                args = new[] { drive, "/L" };
                break;

            default:
                return Fail("unknown boost operation: " + payload.Op);
        }

        var result = RunTool(file, args);
        return result.Ok ? Ok(result.Message) : Fail(result.Message);
    }

    /// <summary>Runs a console tool and collects what it said.</summary>
    private static Elevation.OpResult RunTool(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            var result = ConsoleProcess.Run(psi, 120_000);
            if (!result.TimedOut && result.ExitCode == 0)
            {
                return Ok(result.StdOut.Trim());
            }

            if (result.TimedOut) return Fail(file + " timed out");
            var message = result.StdErr.Trim();
            if (message.Length == 0) message = result.StdOut.Trim();
            if (message.Length == 0) message = file + " exited with " + result.ExitCode;
            return Fail(message);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    private sealed class BoostPayload
    {
        public string Op { get; set; } = "";
        public string Drive { get; set; } = "C:";
    }

    // ===================== hosts =====================

    private static string HostsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    private static Elevation.OpResult WriteHosts(string payloadJson)
    {
        var payload = JsonSerializer.Deserialize<HostsPayload>(payloadJson);
        if (payload is null) return Fail("empty payload");

        var path = HostsPath;
        var directory = Path.GetDirectoryName(path);
        if (directory is null || !Directory.Exists(directory)) return Fail("hosts folder missing");

        // Write beside the original, then swap: a half-written hosts file is a
        // machine with no name resolution, and that is not a state to risk.
        var temp = path + ".se_new";
        var text = payload.Content ?? "";
        File.WriteAllText(temp, text);

        if (!File.Exists(path))
        {
            File.Move(temp, path);
            return Ok();
        }

        // Clear the read-only bit some security tools set on hosts.
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }

        // Three ways to land the same bytes, tried in order of atomicity. On a
        // machine with an aggressive AV the first two can both come back with
        // ERROR_SHARING_VIOLATION — an open handle that allows reading but not
        // writing — while a rename still succeeds, because that only needs
        // delete access. Reporting which one worked (or all three failures) is
        // the difference between a working block and "the guard is broken".
        var attempts = new List<string>();

        try
        {
            File.Replace(temp, path, path + ".se_bak", ignoreMetadataErrors: true);
            try { File.Delete(path + ".se_bak"); } catch { }
            return Ok();
        }
        catch (Exception ex)
        {
            attempts.Add("replace: " + ex.Message);
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                OverwriteInPlace(path, text);
                try { File.Delete(temp); } catch { }
                return Ok();
            }
            catch (Exception ex)
            {
                attempts.Add($"in-place #{attempt + 1}: {ex.Message}");
                System.Threading.Thread.Sleep(250);
            }
        }

        try
        {
            var old = path + ".se_old";
            try { File.Delete(old); } catch { }
            File.Move(path, old);
            File.Move(temp, path);
            try { File.Delete(old); } catch { }
            return Ok();
        }
        catch (Exception ex)
        {
            attempts.Add("rename: " + ex.Message);
        }

        try { File.Delete(temp); } catch { }
        return Fail(string.Join(" | ", attempts));
    }

    /// <summary>Truncate-then-write on the existing file, with the sharing mode
    /// other readers use so a concurrent read does not block the write.</summary>
    private static void OverwriteInPlace(string path, string content)
    {
        var bytes = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        stream.SetLength(0);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
    }

    private sealed class HostsPayload
    {
        public string? Content { get; set; }
    }

    // ===================== scheduled task =====================

    private static Elevation.OpResult SetTask(string payloadJson)
    {
        var payload = JsonSerializer.Deserialize<TaskPayload>(payloadJson);
        if (payload?.Path is null) return Fail("empty payload");

        var error = AutorunItems.SetTaskEnabled(payload.Path, payload.On);
        return error is null ? Ok() : Fail(error);
    }

    private sealed class TaskPayload
    {
        public string? Path { get; set; }
        public bool On { get; set; }
    }

    private sealed class RemovePayload
    {
        public string? KeyPath { get; set; }
        public string? Hive { get; set; }
        public bool View32 { get; set; }
        public string? InstallLocation { get; set; }
    }

    // ===================== forced removal =====================

    private static Elevation.OpResult RemoveApp(string payloadJson)
    {
        var payload = JsonSerializer.Deserialize<RemovePayload>(payloadJson);
        if (payload?.KeyPath is null) return Fail("empty payload");

        var report = new List<string>();

        if (!string.IsNullOrWhiteSpace(payload.InstallLocation))
        {
            report.Add(KillInside(payload.InstallLocation!));
            report.Add(DeleteTree(payload.InstallLocation!));
        }

        // The uninstall record itself, last: once it is gone the entry vanishes
        // from this page and there is nothing left to retry with.
        try
        {
            var hive = payload.Hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
            var view = payload.View32 ? RegistryView.Registry32 : RegistryView.Registry64;

            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            baseKey.DeleteSubKeyTree(payload.KeyPath, throwOnMissingSubKey: false);
            report.Add("registry key removed");
        }
        catch (Exception ex)
        {
            report.Add("registry: " + ex.Message);
            return Fail(string.Join("; ", report));
        }

        return Ok(string.Join("; ", report));
    }

    /// <summary>Ends every process running from inside the install folder —
    /// deleting a folder under a live process only half works.</summary>
    private static string KillInside(string folder)
    {
        var killed = 0;
        var root = folder.TrimEnd('\\') + "\\";

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (path is null || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;

                process.Kill(entireProcessTree: true);
                process.WaitForExit(4000);
                killed++;
            }
            catch
            {
                // Access denied on a protected process: not ours to kill.
            }
            finally
            {
                process.Dispose();
            }
        }

        return killed == 0 ? "no processes were running" : $"{killed} process(es) ended";
    }

    private static string DeleteTree(string folder)
    {
        if (!Directory.Exists(folder)) return "install folder already gone";

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                ClearReadOnly(folder);
                Directory.Delete(folder, recursive: true);
                return "install folder removed";
            }
            catch (Exception ex) when (attempt < 2)
            {
                App.DevLog($"remove-app: retry {attempt + 1} on '{folder}' — {ex.Message}");
                System.Threading.Thread.Sleep(400);
            }
            catch (Exception ex)
            {
                return "install folder: " + ex.Message;
            }
        }

        return "install folder: unknown failure";
    }

    private static void ClearReadOnly(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            try
            {
                var attributes = File.GetAttributes(file);
                if (attributes.HasFlag(FileAttributes.ReadOnly))
                {
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
            }
            catch
            {
            }
        }
    }
}
