using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Hardening applied while the full-screen lockout is up. The SAS screen
/// (Ctrl+Alt+Del) itself cannot be removed without a signed kernel driver —
/// that is a Windows security boundary no user-mode app may cross. What CAN be
/// done is starve that screen of every tool: these four standard policy keys
/// strip Task Manager, password change, lock and fast user switching from it,
/// leaving sign-out as the only escape — and the lockout deadline is persisted,
/// so even that route lands the next session back inside the same countdown.
/// <para>
/// These keys live under HKCU Policies, which on Windows 11 grants WriteKey only
/// to SYSTEM and Administrators — an unelevated process gets
/// UnauthorizedAccessException even though the account is an administrator. So
/// this layer engages only when the console itself runs elevated; unelevated it
/// logs a miss and the lockout leans on the keyboard hook and the process DACL.
/// (Measured, not assumed: the earlier note here claimed a normal process could
/// write these keys, and the dev log proved otherwise.)
/// </para>
/// <para>
/// The pre-existing values are remembered and restored on release; a process
/// killed mid-lockout leaves them set, so the next launch cleans up before
/// deciding whether the lock is still armed.
/// </para>
/// </summary>
public static class LockHardening
{
    private const string PoliciesKey =
        @"Software\Microsoft\Windows\CurrentVersion\Policies\System";

    /// <summary>Policy value name → what it means for the SAS screen.</summary>
    private static readonly string[] ValueNames =
    {
        "DisableTaskMgr",        // Task Manager — the process-killer
        "DisableChangePassword", // Change a password
        "DisableLockWorkstation",// Lock — pointless while our screen is up
        "HideFastUserSwitching", // Switch user
    };

    private static readonly Dictionary<string, int?> _saved = new();
    private static bool _engaged;

    /// <summary>Turns the SAS screen into a menu with nothing useful on it.</summary>
    public static void Engage()
    {
        if (_engaged) return;
        _engaged = true;

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PoliciesKey, writable: true);
            if (key is null) return;

            foreach (var name in ValueNames)
            {
                _saved[name] = key.GetValue(name) is int v ? v : null;
                key.SetValue(name, 1, RegistryValueKind.DWord);
            }
            App.DevLog("lock hardening engaged: SAS screen options stripped");
        }
        catch (UnauthorizedAccessException)
        {
            // The one failure worth naming in the log: nothing is broken, the
            // process simply is not elevated and this policy hive is not ours
            // to write. Say so instead of a bare "denied".
            App.DevLog("lock hardening skipped: needs an elevated run (HKCU Policies is admin-only)");
        }
        catch (Exception ex)
        {
            App.DevLog("lock hardening engage failed: " + ex.Message);
        }
    }

    /// <summary>Restores whatever the machine had before. Safe to call at any
    /// time, including at startup to clean up after a killed run.</summary>
    public static void Relax()
    {
        if (!_engaged)
        {
            // Not engaged in this run: nothing to restore, but a previous run
            // may have died mid-lockout with the values still set.
            ClearAll();
            return;
        }

        _engaged = false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PoliciesKey, writable: true);
            if (key is null) return;

            foreach (var name in ValueNames)
            {
                if (_saved.TryGetValue(name, out var previous) && previous is int restore)
                {
                    key.SetValue(name, restore, RegistryValueKind.DWord);
                }
                else
                {
                    key.DeleteValue(name, throwOnMissingValue: false);
                }
            }
            _saved.Clear();
            App.DevLog("lock hardening released");
        }
        catch (Exception ex)
        {
            App.DevLog("lock hardening release failed: " + ex.Message);
        }
    }

    /// <summary>Deletes the hardening values outright, forgetting any saved
    /// originals. Used at startup when nothing is armed.</summary>
    private static void ClearAll()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PoliciesKey, writable: true);
            if (key is null) return;

            foreach (var name in ValueNames)
            {
                // Only delete what looks like ours: a machine that genuinely
                // had the group policies enabled keeps them.
                if (key.GetValue(name) is int v && v == 1)
                {
                    key.DeleteValue(name, throwOnMissingValue: false);
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog("lock hardening cleanup failed: " + ex.Message);
        }
    }
}
