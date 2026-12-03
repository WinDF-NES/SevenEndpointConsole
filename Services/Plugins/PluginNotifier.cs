using System;
using System.Collections.Generic;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Local notification sink for host-side services (auto-clean, the Bridge,
/// plugin actions) and — transitively — for plugins themselves. Notifications
/// land in the same feed the engine's notices fill, so a cleanup that freed
/// 900 MB shows up exactly like any other event.
/// <para>
/// Everything is capped and de-duplicated by signature; nothing is written to
/// disk (a crashed run re-notifies on the next run, which is correct).
/// </para>
/// </summary>
public static class PluginNotifier
{
    private static readonly object Gate = new();
    private static readonly List<Models.NotificationItem> Pending = new();

    /// <summary>Raised on the pushing thread; ConsoleViewModel subscribes and
    /// re-renders the feed on the UI thread via its own merge.</summary>
    public static event Action? Changed;

    public static void Push(string title, string body, string? source = null)
    {
        lock (Gate)
        {
            Pending.Insert(0, new Models.NotificationItem
            {
                Title = title,
                Body = body,
                Name = source ?? "SevenEndpoint",
                Time = DateTime.Now.ToString("HH:mm:ss"),
            });
            if (Pending.Count > 50) Pending.RemoveRange(50, Pending.Count - 50);
        }
        try { Changed?.Invoke(); }
        catch (Exception) { /* a dead subscriber must not break the pusher */ }
    }

    /// <summary>Snapshot for the feed merge, newest first.</summary>
    public static List<Models.NotificationItem> Snapshot()
    {
        lock (Gate) return new List<Models.NotificationItem>(Pending);
    }

    public static void Clear()
    {
        lock (Gate) Pending.Clear();
        try { Changed?.Invoke(); }
        catch (Exception) { }
    }
}
