using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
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
                "offline-probe" => OfflineProbe(),
                "offline-bitlocker" => EnableBitLocker(payloadJson),
                "offline-safeboot" => SafeBootGuard(payloadJson),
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

    // ===================== offline / Safe Mode protection =====================

    private static Elevation.OpResult OfflineProbe()
    {
        var status = OfflineGuard.ProbeElevated();
        return Ok(JsonSerializer.Serialize(status));
    }

    /// <summary>Enables BitLocker on C: with a TPM+PIN protector and exports
    /// the 48-digit recovery password to a file chosen by the owner. Run
    /// elevated; every argument is validated before it reaches a command line.
    /// </summary>
    private static Elevation.OpResult EnableBitLocker(string payloadJson)
    {
        var payload = JsonSerializer.Deserialize<BitLockerPayload>(payloadJson);
        if (payload is null) return Fail("empty payload");

        var pin = (payload.Pin ?? "").Trim();
        if (!Regex.IsMatch(pin, @"^[0-9]{4,20}$"))
            return Fail("PIN must be 4-20 digits");

        var recoveryPath = (payload.RecoveryPath ?? "").Trim();
        if (recoveryPath.Length < 8) return Fail("recovery file path required");
        recoveryPath = Path.GetFullPath(recoveryPath);
        var dir = Path.GetDirectoryName(recoveryPath);
        if (string.IsNullOrEmpty(dir)) return Fail("bad recovery file path");
        Directory.CreateDirectory(dir);

        var status = OfflineGuard.ProbeElevated();
        if (status.ProtectionOn && status.PinProtector)
        {
            if (PinVault.Load() != pin) PinVault.Save(pin);
            return Ok("already protected with TPM+PIN; recovery password unchanged");
        }

        // 1. Numerical password protector and offline export of the 48 digits.
        var protectors = RunTool("manage-bde", "-protectors", "-get", "C:");
        var recovery = ExtractRecoveryPassword(protectors.Message);
        if (string.IsNullOrEmpty(recovery))
        {
            var add = RunTool("manage-bde", "-protectors", "-add", "C:", "-RecoveryPassword");
            if (!add.Ok) return Fail("add recovery protector: " + add.Message);
            recovery = ExtractRecoveryPassword(add.Message);
            if (string.IsNullOrEmpty(recovery))
                recovery = ExtractRecoveryPassword(RunTool("manage-bde", "-protectors", "-get", "C:").Message);
        }
        if (string.IsNullOrEmpty(recovery))
            return Fail("could not read the 48-digit recovery password");

        var text = "SevenEndpoint Console — BitLocker recovery password\r\n" +
                   "Volume: C:\r\n" +
                   $"Computer: {Environment.MachineName}\r\n" +
                   $"Created (UTC): {DateTime.UtcNow:o}\r\n" +
                   $"48-digit recovery password: {recovery}\r\n\r\n" +
                   "Store this file OFFLINE (another device or printed paper).\r\n" +
                   "Do not keep it on the encrypted drive.\r\n";
        File.WriteAllText(recoveryPath, text, new System.Text.UTF8Encoding(false));
        RestrictRecoveryFile(recoveryPath);

        // 2. Replace TPM-only with TPM+PIN so Safe Mode and WinRE also demand
        //    pre-boot authentication. The PIN goes over stdin, never argv.
        if (!status.PinProtector)
        {
            if (status.TpmProtector)
            {
                var del = RunTool("manage-bde", "-protectors", "-delete", "C:", "-type", "tpm");
                if (!del.Ok) return Fail("remove TPM-only protector: " + del.Message);
            }
            var pinResult = AddTpmAndPinViaStdin(pin);
            if (!pinResult.Ok) return Fail("add TPM+PIN protector: " + pinResult.Message);
        }

        // 3. Start encryption / re-enable protection.
        if (!status.Encrypted)
        {
            var on = RunTool("manage-bde", "-on", "C:", "-SkipHardwareTest");
            if (!on.Ok) return Fail("start BitLocker encryption: " + on.Message);
        }
        else if (!status.ProtectionOn)
        {
            var resume = RunTool("manage-bde", "-protectors", "-enable", "C:");
            if (!resume.Ok) return Fail("enable BitLocker protection: " + resume.Message);
        }

        PinVault.Save(pin);
        LockStateVault.Audit("bitlocker tpm+pin enabled");
        return Ok("BitLocker TPM+PIN enabled. Recovery password exported to " + recoveryPath);
    }

    private static string? ExtractRecoveryPassword(string text)
    {
        var m = Regex.Match(text, @"\b\d{6}(?:-\d{6}){7}\b");
        return m.Success ? m.Value : null;
    }

    private static Elevation.OpResult AddTpmAndPinViaStdin(string pin)
    {
        var command =
            "$p = [Console]::In.ReadLine() | ConvertTo-SecureString -AsPlainText -Force; " +
            "Add-BitLockerKeyProtector -MountPoint 'C:' -TPMAndPINProtector -Pin $p -ErrorAction Stop";
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(command);

        using var p = Process.Start(psi)
                      ?? throw new InvalidOperationException("cannot start powershell");
        p.StandardInput.WriteLine(pin);
        p.StandardInput.Flush();
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(120_000))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return Fail("timed out");
        }
        return p.ExitCode == 0 ? Ok(stdout.Trim()) : Fail((stderr + "\n" + stdout).Trim());
    }

    private static void RestrictRecoveryFile(string path)
    {
        try
        {
            var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            RunTool("icacls.exe", path, "/inheritance:r",
                "/grant:r", user + ":R", "SYSTEM:F", "BUILTIN\\Administrators:F");
        }
        catch (Exception ex)
        {
            App.DevLog("recovery file ACL failed: " + ex.Message);
        }
    }

    /// <summary>Installs or removes the SYSTEM service that keeps the lock
    /// state alive in Safe Boot and strips a bcdedit safeboot flag.</summary>
    private static Elevation.OpResult SafeBootGuard(string payloadJson)
    {
        var payload = JsonSerializer.Deserialize<SafeBootPayload>(payloadJson);
        if (payload is null) return Fail("empty payload");

        if (payload.On)
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return Fail("cannot locate executable");
            var binPath = $"\"{exe}\" --guard-service";
            var created = RunTool("sc.exe", "create", OfflineGuard.GuardServiceName,
                $"binPath= {binPath}", "start= auto",
                "DisplayName= SevenEndpoint SafeBoot Guard");
            if (!created.Ok &&
                !created.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
            {
                return Fail("create service: " + created.Message);
            }
            RunTool("sc.exe", "description", OfflineGuard.GuardServiceName,
                "Protects the lock state, policies and BitLocker across Safe Mode and logons");

            // Restart automatically if the service is crashed or killed.
            RunTool("sc.exe", "failure", OfflineGuard.GuardServiceName,
                "reset=", "0", "actions=", "restart/5000/restart/5000/restart/5000");
            using (var guard = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\SevenEndpoint\Guard", true))
            {
                guard?.SetValue("AllowStop", 0, RegistryValueKind.DWord);
            }

            foreach (var profile in new[] { "Minimal", "Network" })
            {
                using var key = Registry.LocalMachine.CreateSubKey(
                    $@"SYSTEM\CurrentControlSet\Control\SafeBoot\{profile}\{OfflineGuard.GuardServiceName}");
                key?.SetValue("", "Service");
            }

            var start = RunTool("sc.exe", "start", OfflineGuard.GuardServiceName);
            LockStateVault.Audit("safeboot guard installed");
            return Ok("SafeBoot guard installed" + (start.Ok ? "" : " (start: " + start.Message + ")"));
        }
        else
        {
            // The service refuses ad-hoc STOP; grant one-time stop permission
            // through the HKLM uninstall flag before issuing sc stop.
            using (var guard = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\SevenEndpoint\Guard", true))
            {
                guard?.SetValue("AllowStop", 1, RegistryValueKind.DWord);
            }
            RunTool("sc.exe", "stop", OfflineGuard.GuardServiceName);
            foreach (var profile in new[] { "Minimal", "Network" })
            {
                using var baseKey = Registry.LocalMachine.OpenSubKey(
                    $@"SYSTEM\CurrentControlSet\Control\SafeBoot\{profile}", writable: true);
                baseKey?.DeleteSubKeyTree(OfflineGuard.GuardServiceName, throwOnMissingSubKey: false);
            }
            var del = RunTool("sc.exe", "delete", OfflineGuard.GuardServiceName);
            PinVault.Clear();
            using (var guard = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\SevenEndpoint\Guard", writable: true))
            {
                guard?.DeleteValue("AllowStop", throwOnMissingValue: false);
            }
            LockStateVault.Audit("safeboot guard removed");
            return del.Ok ? Ok("SafeBoot guard removed") : Fail("delete service: " + del.Message);
        }
    }

    private sealed class BitLockerPayload
    {
        public string? Pin { get; set; }
        public string? RecoveryPath { get; set; }
    }

    private sealed class SafeBootPayload
    {
        public bool On { get; set; }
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
