using System;
using System.Globalization;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// The daily "disabled" window: while the clock sits inside it the console puts
/// the same full-screen screen up as a lockout, but for a stated schedule rather
/// than a countdown that started with a wrong password.
/// <para>
/// Deliberately computed from the wall clock on every query — no timer state to
/// keep in sync, no "did we already fire today" flag to get wrong across a
/// suspend, a clock change or a time-zone hop. The cost is a couple of parses
/// per second, which is nothing next to a wrong answer.
/// </para>
/// </summary>
public static class QuietHours
{
    /// <summary>True while the console is inside the configured window.</summary>
    public static bool Active => RemainingSeconds > 0;

    /// <summary>Length of the whole window in seconds — the denominator for the
    /// progress bar. Zero when the window is disabled.</summary>
    public static int TotalSeconds
    {
        get
        {
            if (!TryWindow(out var start, out var end)) return 0;
            var span = end - start;
            if (span <= TimeSpan.Zero) span += TimeSpan.FromDays(1);
            return (int)Math.Round(span.TotalSeconds);
        }
    }

    /// <summary>
    /// Seconds left in the current window, 0 when outside it. Also 0 when the
    /// administrator has skipped this occurrence: a snooze must lift the screen
    /// immediately, not merely stop a new one from appearing.
    /// </summary>
    public static int RemainingSeconds
    {
        get
        {
            if (!AppSettings.QuietEnabled) return 0;
            if (!TryWindow(out var start, out var end)) return 0;

            var now = DateTime.Now.TimeOfDay;
            var span = end - start;
            if (span <= TimeSpan.Zero)
            {
                // start == end is a zero-length window: treat it as "off" rather
                // than as all day, which is the opposite of what it looks like.
                if (span == TimeSpan.Zero) return 0;
                span += TimeSpan.FromDays(1); // wraps midnight
            }

            TimeSpan left;
            if (start < end)
            {
                if (now < start || now >= end) return 0;
                left = end - now;
            }
            else
            {
                // Wrapping window: either late at night (until end) or early in
                // the morning (until end, on the same day clock).
                if (now >= start) left = TimeSpan.FromDays(1) - now + end;
                else if (now < end) left = end - now;
                else return 0;
            }

            if (SnoozedFor(left)) return 0;
            return Math.Max(0, (int)Math.Round(left.TotalSeconds));
        }
    }

    /// <summary>End of the current window as a local time of day, for the
    /// "until HH:mm" line. Null when nothing is running.</summary>
    public static DateTime? EndsAt
    {
        get
        {
            var left = RemainingSeconds;
            return left <= 0 ? null : DateTime.Now.AddSeconds(left);
        }
    }

    /// <summary>
    /// Skips the rest of the window that is running now. Used by the
    /// administrator escape hatch on the screen itself — a schedule the owner can
    /// no longer get out of is a bug, not a feature.
    /// </summary>
    public static void Snooze()
    {
        var left = RemainingSeconds;
        if (left <= 0) return;
        // A few seconds past the window end, not exactly on it: the deadline and
        // the countdown are both recomputed from the clock every second, and a
        // snooze that expires a tick before the window does would put the screen
        // back up for one frame — long enough to look like a bug.
        AppSettings.SetQuietSnooze(DateTime.UtcNow.AddSeconds(left + 5).ToString("o"));
        App.DevLog($"quiet hours snoozed for {left}s");
    }

    /// <summary>Drops a stored snooze once its window is over, so the next day's
    /// occurrence is not skipped by a stale deadline.</summary>
    private static bool SnoozedFor(TimeSpan windowLeft)
    {
        var raw = AppSettings.QuietSnoozeUtc;
        if (string.IsNullOrEmpty(raw)) return false;

        if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                               DateTimeStyles.RoundtripKind, out var until))
        {
            AppSettings.SetQuietSnooze(null);
            return false;
        }

        if (until.ToUniversalTime() <= DateTime.UtcNow)
        {
            AppSettings.SetQuietSnooze(null);
            return false;
        }

        // The deadline only covers the occurrence it was given in: once the
        // remaining time of a *new* window is longer than what is left of the
        // snooze, this is tomorrow's window and the snooze no longer applies.
        return windowLeft <= until.ToUniversalTime() - DateTime.UtcNow + TimeSpan.FromMinutes(1);
    }

    private static bool TryWindow(out TimeSpan start, out TimeSpan end)
    {
        start = end = TimeSpan.Zero;
        return TimeSpan.TryParse(AppSettings.QuietStart, out start)
               & TimeSpan.TryParse(AppSettings.QuietEnd, out end);
    }

    /// <summary>"22:00–07:00" — the row summary in Settings.</summary>
    public static string Window => $"{AppSettings.QuietStart}–{AppSettings.QuietEnd}";
}
