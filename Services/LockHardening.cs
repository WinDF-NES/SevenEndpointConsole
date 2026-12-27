using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Hardening applied while the full-screen lockout is up. The SAS screen
/// (Ctrl+Alt+Del) itself cannot be removed without a signed kernel driver —
/// that is a Windows security boundary no user-mode app may cross. What CAN be
/// done is starve that screen of every escape: the System policy keys strip
/// Task Manager, password change, lock, fast user switching, Registry Editor
/// and the command prompt; the Explorer policy keys remove Logoff and Shut Down
/// as well as Run, Search and task-bar context menus.
/// <para>
/// These keys live under HKCU Policies, which by default grants WriteKey only
/// to SYSTEM and Administrators — an unelevated process gets
/// UnauthorizedAccessException even though the account is an administrator. So
/// this layer engages only when the console runs elevated or when policy write
/// access has been granted once through <see cref="GrantPolicyAccess"/>;
/// otherwise it logs a miss and the lockout leans on the keyboard/mouse hooks,
/// ShutdownBlockReason, the process DACL and the mirrored deadline vault.
/// </para>
/// <para>
/// Pre-existing values are remembered and restored on release; a process killed
/// mid-lockout leaves them set, so the next launch cleans up before deciding
/// whether the lock is still armed.
/// </para>
/// </summary>
public static class LockHardening
{
    internal const string SystemPolicies =
        @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    internal const string ExplorerPolicies =
        @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    private static readonly (string Path, string Name, string Meaning)[] Keys =
    {
        // ---- Ctrl+Alt+Del / System ----
        (SystemPolicies, "DisableTaskMgr", "Task Manager — the process-killer"),
        (SystemPolicies, "DisableChangePassword", "Change a password"),
        (SystemPolicies, "DisableLockWorkstation", "Lock — pointless while our screen is up"),
        (SystemPolicies, "HideFastUserSwitching", "Switch user"),
        (SystemPolicies, "DisableRegistryTools", "Registry Editor — policy rollback"),
        (SystemPolicies, "DisableCMD", "Command prompt / batch rollback"),
        (SystemPolicies, "NoDispSettingsPage", "Display settings page"),
        // ---- Start / Explorer / SAS power menu ----
        (ExplorerPolicies, "NoLogoff", "Logoff from SAS, Start and command line"),
        (ExplorerPolicies, "NoClose", "Shut down from Start / SAS power menu"),
        (ExplorerPolicies, "NoRun", "Run dialog"),
        (ExplorerPolicies, "NoFind", "Search"),
        (ExplorerPolicies, "NoSetTaskbar", "Task bar settings"),
        (ExplorerPolicies, "NoTrayContextMenu", "Task bar context menu"),
    };

    private static readonly Dictionary<string, int?> _saved = new();
    private static bool _engaged;

    /// <summary>True when HKCU policy values can be written by this process.</summary>
    public static bool CanWritePolicies()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ExplorerPolicies, writable: true);
            return key is not null;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// One-time elevation: creates the policy keys if missing and grants the
    /// current user WriteKey/SetValue on both HKCU policy hives. Called from the
    /// "maximum lock" setup action, never implicitly during a lockout. Without
    /// this, HKCU Policies is admin-only on Windows 11 and the policy layer
    /// silently stays off in a user-level install.
    /// </summary>
    public static string? GrantPolicyAccess()
    {
        return Elevation.Run("grant-policy-access", new { });
    }

    /// <summary>Turns the SAS and Start menus into dead ends.</summary>
    public static void Engage()
    {
        if (_engaged) return;
        _engaged = true;

        var applied = 0;
        foreach (var (path, name, _) in Keys)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(path, writable: true);
                if (key is null) continue;
                var id = path + "\\" + name;
                _saved[id] = key.GetValue(name) is int v ? v : null;
                key.SetValue(name, 1, RegistryValueKind.DWord);
                applied++;
            }
            catch (UnauthorizedAccessException)
            {
                // Expected on an unelevated, ungranted install: log once below.
            }
            catch (Exception ex)
            {
                App.DevLog("lock hardening set " + name + " failed: " + ex.Message);
            }
        }

        if (applied > 0)
        {
            App.DevLog($"lock hardening engaged: {applied}/{Keys.Length} policy values applied");
            LockStateVault.Audit($"policy engaged {applied}/{Keys.Length}");
        }
        else
        {
            App.DevLog("lock hardening skipped: HKCU Policies needs elevation or GrantPolicyAccess()");
        }
    }

    /// <summary>Restores whatever the machine had before. Safe to call at any
    /// time, including at startup to clean up after a killed run.</summary>
    public static void Relax()
    {
        if (!_engaged)
        {
            ClearAll();
            return;
        }

        _engaged = false;
        var restored = 0;
        foreach (var (path, name, _) in Keys)
        {
            var id = path + "\\" + name;
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(path, writable: true);
                if (key is null) continue;
                if (_saved.TryGetValue(id, out var previous) && previous is int restore)
                {
                    key.SetValue(name, restore, RegistryValueKind.DWord);
                }
                else
                {
                    key.DeleteValue(name, throwOnMissingValue: false);
                }
                restored++;
            }
            catch (Exception ex)
            {
                App.DevLog("lock hardening restore " + name + " failed: " + ex.Message);
            }
        }
        _saved.Clear();
        App.DevLog($"lock hardening released ({restored}/{Keys.Length})");
    }

    /// <summary>Deletes the hardening values outright, forgetting any saved
    /// originals. Used at startup when nothing is armed.</summary>
    private static void ClearAll()
    {
        var cleared = 0;
        foreach (var (path, name, _) in Keys)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(path, writable: true);
                if (key is null) continue;
                // Only delete what looks like ours: a machine that genuinely
                // had the group policies enabled keeps them.
                if (key.GetValue(name) is int v && v == 1)
                {
                    key.DeleteValue(name, throwOnMissingValue: false);
                    cleared++;
                }
            }
            catch (UnauthorizedAccessException)
            {
                // Nothing to do without policy write access.
            }
            catch (Exception ex)
            {
                App.DevLog("lock hardening cleanup failed: " + ex.Message);
            }
        }
        if (cleared > 0)
        {
            App.DevLog($"lock hardening cleaned up {cleared} stale policy value(s)");
            LockStateVault.Audit($"policy cleanup {cleared}");
        }
    }
}
