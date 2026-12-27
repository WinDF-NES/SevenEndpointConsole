using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using SevenEndpoint.Console.Services;
using Windows.Graphics;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// Owns the lockout screen: one black window per display, a one-second timer that
/// keeps the countdown honest, and the teardown when the lockout expires.
/// <para>
/// Monitors come from <c>EnumDisplayMonitors</c> rather than
/// <c>DisplayArea.FindAll()</c>: the WinRT display API throws
/// <c>InvalidCastException</c> in this unpackaged, self-contained build, and a
/// lockout that fails to draw is worse than no lockout at all.
/// </para>
/// </summary>
public static class LockScreenHost
{
    private static readonly List<LockScreenWindow> Windows = new();
    private static DispatcherTimer? _timer;
    private static int _sanctionTick;

    /// <summary>Whether a recovery drive was already attached at the moment the
    /// screen went up. Sampled once per raise: the automatic release is meant
    /// for a stick that arrives while the screen is up, and must not fire for
    /// one that was sitting in the machine the whole time.</summary>
    private static bool _recoveryAtShow;

    public static bool IsShowing => Windows.Count > 0;

    /// <summary>True while something demands the screen — a countdown that has
    /// not run out, or the daily quiet window.</summary>
    public static bool Wanted => QuietHours.Active || AccessControl.LockRemainingSeconds > 0;

    /// <summary>Raises the screen when it is wanted and takes it down when it is
    /// not. The shell calls this on a timer so a quiet window that starts while
    /// the console sits in the tray is not missed.</summary>
    public static void Sync()
    {
        if (Wanted)
        {
            Show();
            return;
        }

        // The success page appears *after* the lockout has already been
        // released, so the very next tick lands here and — before this guard —
        // closed the screen about a second after the tick had been drawn. The
        // overlay owns its own teardown in that window: its arrow, or the
        // twelve-second watchdog behind it.
        if (Windows.Any(w => w.RecoverOverlayOpen)) return;

        if (Windows.Count > 0) Hide();
    }

    /// <summary>Shows the screen if one is demanded. Safe to call repeatedly:
    /// a second call only refreshes the text.</summary>
    public static void Show()
    {
        if (!Wanted) return;

        if (Windows.Count == 0)
        {
            var lockHwnds = new List<IntPtr>();
            var monitors = MonitorBounds();
            foreach (var bounds in monitors)
            {
                try
                {
                    var window = new LockScreenWindow();
                    window.PlaceOn(bounds);
                    window.Activate();
                    window.UnlockRequested += OnUnlockRequested;
                    window.RecoverFinished += OnRecoverFinished;
                    Windows.Add(window);
                    lockHwnds.Add(WinRT.Interop.WindowNative.GetWindowHandle(window));
                }
                catch (Exception ex)
                {
                    App.DevLog($"lock screen window failed at {bounds.X},{bounds.Y}: {ex.Message}");
                }
            }

            if (Windows.Count > 0)
            {
                // Second independent deadline store + logon-triggered watchdog.
                LockStateVault.EnsureLogonTask();
                LockStateVault.Audit("lock screen raised");
                App.DevLog($"lock screen shown on {Windows.Count} display(s)");
                // Sampled before the first tick: a key that was already there
                // must not be mistaken for one that just arrived.
                _recoveryAtShow = AccessControl.RecoveryPresent();
                if (_recoveryAtShow)
                {
                    App.DevLog("recovery drive already attached at show - waiting for it to be plugged in instead");
                }
                // The screen is only as unescapable as the shortcuts around it:
                // Win, Alt+Tab, Alt+F4, Task Manager via Ctrl+Esc all die here.
                // Each piece honours its settings rule so an owner who wants a
                // lighter lock can shed exactly one layer.
                if (AppSettings.Flag("rule_keyboard", true))
                {
                    KeyboardBlock.Start();
                }
                // Everything else too. "Every key except the escape hatches" is
                // still a keyboard that does things; a disabled PC types nowhere.
                // The verification window re-opens the gate for itself only.
                KeyboardBlock.Hard = true;
                // And the process itself: an unelevated Task Manager gets
                // access denied instead of a kill button.
                if (AppSettings.Flag("rule_selfprotect", true))
                {
                    SelfProtection.Shield();
                }
                // Policy hardening needs an elevated process; it engages when
                // the console runs elevated and logs a miss otherwise.
                if (AppSettings.Flag("rule_lockharden", true))
                {
                    LockHardening.Engage();
                }
                // Desktop perimeter: hide every taskbar, clip the cursor,
                // swallow mouse input, block capture / sign-out / sleep, wipe
                // the clipboard. Everything is reversed on recovery.
                if (AppSettings.Flag("rule_fortress", true))
                {
                    LockScreenFortress.Start(lockHwnds, monitors[0]);
                }
                // A window that was already pinned would float over the screen.
                TopmostSanction.ClearOthers();
                _sanctionTick = 0;
                // Being disabled must survive a sign-out or a reboot: the console
                // has to come back and re-arm, or the lockout ends at the first
                // logoff.
                EnsureLockAutoRun();
            }
        }

        Refresh();
        StartTimer();
    }

    private static void StartTimer()
    {
        if (_timer is not null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (s, e) => Refresh();
        _timer.Start();
    }

    private static void Refresh()
    {
        LockScreenFortress.Tick();

        // Recovery beats a lockout: a drive carrying the recovery marker lifts
        // the countdown the moment it is seen, no password. It does not lift the
        // daily quiet window on its own — a drive left in a port all day is not
        // a request — but the overlay being open is, so a drive that appears
        // while it is up finishes the job without a second click.
        //
        // Only a drive seen arriving counts. A stick that was already in the
        // machine when the screen went up would otherwise release the lockout
        // within one tick of it appearing, which reads as "the disabled screen
        // flashes and disappears" — the screen never had a chance to be read,
        // and the owner has no idea their own recovery key did it. For that
        // stick the screen offers the recovery action explicitly instead.
        var overlayOpen = Windows.Any(w => w.RecoverOverlayOpen);
        // Test seam: the overlay flow needs the drive to still carry its marker
        // while the screen is up, but the auto-release would lift the lockout
        // within the first tick. The variable pauses only the automatic path.
        var holdAutoRecovery = Environment.GetEnvironmentVariable("SEVENENDPOINT_HOLD_RECOVERY") is not null;
        if (!overlayOpen && !holdAutoRecovery && !_recoveryAtShow
            && AccessControl.RecoveryPresent() && AccessControl.LockRemainingSeconds > 0)
        {
            AccessControl.ForceRelease();
        }

        var lockLeft = AccessControl.LockRemainingSeconds;
        var quietLeft = QuietHours.RemainingSeconds;
        if (lockLeft <= 0 && quietLeft <= 0)
        {
            // The success page shows itself after the lockout is already gone;
            // a refresh tick here would tear it down before it is readable.
            if (!overlayOpen) Hide();
            return;
        }

        // Re-sweep every other second: a window pinned while the screen was up
        // would otherwise sit on top of it for the rest of the lockout.
        if (++_sanctionTick % 2 == 0)
        {
            TopmostSanction.ClearOthers();
        }

        var title = AuthStrings.T("LockTitle");
        string body;
        string retry;
        double progress;
        // Quiet hours first, because it lasts longer by definition: showing the
        // "wrong password" copy while the machine is simply inside its disabled
        // window would explain the wrong thing.
        var quiet = quietLeft > 0;
        var permanent = !quiet && AccessControl.LockPermanent;
        if (quiet)
        {
            body = AuthStrings.T("LockQuietBody");
            retry = FormatRetry(quietLeft);
            progress = quietLeft / (double)Math.Max(1, QuietHours.TotalSeconds);
        }
        else if (permanent)
        {
            // One sentence, and it is the headline: "此 Windows PC 已永久停用".
            // No deadline to count down to, no second line explaining what a
            // permanent disable means, no bar sitting at full — a permanent
            // state has nothing to report, only something to state.
            title = AuthStrings.T("LockTitleForever");
            body = "";
            retry = "";
            progress = 1;
        }
        else
        {
            body = AuthStrings.T("LockBody");
            retry = FormatRetry(lockLeft);
            progress = lockLeft / (double)AccessControl.LockTotalSeconds;
        }
        var footer = string.Format(AuthStrings.T("LockFooter"), SupportUrl);

        foreach (var window in Windows.ToArray())
        {
            // The administrator prompt belongs to the scheduled window, where a
            // wrong schedule could otherwise shut the owner out. A permanent
            // disable is not a schedule: it is a decision, and the only way back
            // is the recovery drive — offering a password box there would just
            // be a second lock on the same door.
            window.SetText(title, body, retry, footer, progress, canUnlock: quiet);
            // A permanent disable is meant to feel like one: wallpaper all but
            // gone, only the message left on screen.
            window.SetDimmed(permanent);
        }

        // Keep the lock screen in front. Ctrl+Alt+Del opens the system's own
        // secure desktop, which no user-mode app may draw over — but the moment
        // that screen closes (or the machine is unlocked again) this wins the
        // foreground back within a second, before the desktop is usable.
        //
        // Not while a verification window is up: pulling the foreground here
        // would take the caret out of the password box once a second.
        try
        {
            if (Windows.Count > 0 && !AuthWindow.IsOpen)
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(Windows[0]);
                if (GetForegroundWindow() != hwnd)
                {
                    _ = SetForegroundWindow(hwnd);
                }
            }
        }
        catch
        {
            // losing the foreground race for one tick is not fatal
        }
    }

    /// <summary>"3 分钟" / "07 秒" — minutes while there is more than a minute
    /// left, seconds after that. Two fixed digits: the centered line stops
    /// wobbling as the ones digit cycles.</summary>
    private static string FormatRetry(int remaining) =>
        remaining >= 60
            ? string.Format(AuthStrings.T("LockRetryM"), (int)Math.Ceiling(remaining / 60.0))
            : string.Format(AuthStrings.T("LockRetryS"), remaining.ToString("00"));

    /// <summary>
    /// The administrator way out of a quiet window. A schedule the owner can no
    /// longer get out of is a bug, not a feature — so the screen offers one
    /// low-emphasis action, and it asks for the same proof as everything else.
    /// </summary>
    private static async void OnUnlockRequested()
    {
        // async void on a host that draws a full-screen window: anything thrown
        // after an await goes to the global handler, which exits the process.
        // A verification window that fails to open must leave the disabled
        // screen standing, not take the console down with it.
        try
        {
            var outcome = await AuthDialogs.VerifyAsync(null, AuthLevel.Admin);
            switch (outcome)
            {
                case AuthOutcome.Ok:
                    AccessControl.ResetFailures();
                    QuietHours.Snooze();
                    Hide();
                    break;
                case AuthOutcome.Failed:
                    // Already counted, and the screen stays up either way: a wrong
                    // password may not be a way out of the disabled window.
                    App.DevLog("lock screen: unlock rejected");
                    break;
                default:
                    break;
            }
        }
        catch (Exception ex)
        {
            App.DevLog("lock screen unlock failed: " + ex);
        }
    }

    /// <summary>
    /// The overlay's success page has had its moment: the arrow was pressed (or
    /// the watchdog closed the page). Everything is already released — this is
    /// just the teardown.
    /// </summary>
    private static void OnRecoverFinished()
    {
        App.DevLog("recovery flow finished");
        Hide();
    }

    // ---- logon autostart while disabled ----

    /// <summary>Turning the console off is pointless if a reboot brings it back
    /// on: while the screen is up, "start with Windows" is forced on and the
    /// decision is remembered so it can be undone afterwards.</summary>
    private static void EnsureLockAutoRun()
    {
        if (AppSettings.LockAutoRun) return;
        // Already on for its own reasons: leave it, and never claim it.
        if (AppSettings.AutoRun || Autorun.IsEnabled) return;

        if (AppSettings.SetAutoRun(true))
        {
            AppSettings.SetLockAutoRun(true);
            App.DevLog("lockout enabled logon autostart");
        }
    }

    /// <summary>Undoes <see cref="EnsureLockAutoRun"/> — only when the lockout was
    /// the one that switched it on.</summary>
    private static void RestoreLockAutoRun()
    {
        if (!AppSettings.LockAutoRun) return;
        AppSettings.SetAutoRun(false);
        AppSettings.SetLockAutoRun(false);
        App.DevLog("lockout restored logon autostart to off");
    }

    /// <summary>Where users are sent when the screen says something they cannot
    /// argue with.</summary>
    public const string SupportUrl = "newera2625.top";

    public static void Hide()
    {
        _timer?.Stop();
        _timer = null;
        LockScreenFortress.Stop();
        KeyboardBlock.Stop();
        SelfProtection.Unshield();
        LockHardening.Relax();
        LockStateVault.Audit("lock screen lowered");

        var wasShowing = Windows.Count > 0;
        foreach (var window in Windows.ToArray())
        {
            window.Dismiss();
        }
        Windows.Clear();

        if (wasShowing)
        {
            RestoreLockAutoRun();
        }
    }

    // ===================== monitors =====================

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref NativeRect rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>Physical-pixel bounds of every display, in the same coordinate
    /// space <c>AppWindow.MoveAndResize</c> expects.</summary>
    private static IReadOnlyList<RectInt32> MonitorBounds()
    {
        var list = new List<RectInt32>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr hdc, ref NativeRect rect, IntPtr data) =>
            {
                list.Add(new RectInt32(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top));
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            App.DevLog("monitor enumeration failed: " + ex.Message);
        }

        // Never leave the screen uncovered because enumeration came back empty.
        if (list.Count == 0)
        {
            list.Add(new RectInt32(0, 0, 1280, 800));
        }
        return list;
    }
}
