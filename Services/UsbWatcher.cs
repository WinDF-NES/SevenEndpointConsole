using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.UI.Dispatching;

namespace SevenEndpoint.Console.Services;

/// <summary>One removable volume the tray watcher can show and scan.</summary>
/// <param name="Root">Drive root including the trailing separator, e.g. "E:\".</param>
/// <param name="Letter">Display letter, e.g. "E:".</param>
/// <param name="Label">Volume label, or the localized fallback when unnamed.</param>
/// <param name="Total">Capacity in bytes.</param>
/// <param name="Free">Free space in bytes.</param>
public sealed record UsbDrive(string Root, string Letter, string Label, long Total, long Free);

/// <summary>
/// Polls the mounted volumes for removable drives. Deliberately a poll rather
/// than WM_DEVICECHANGE: a removable drive fires the broadcast before the
/// filesystem is ready, so a message handler has to retry the very probe this
/// loop performs anyway. A 1.5 second tick is invisible to the user and makes
/// arrival/removal a plain set difference with no window procedure to own.
/// <para>
/// Both callbacks arrive on the UI dispatcher captured by <see cref="Start"/>,
/// so callers can touch XAML without re-dispatching. The class never reads the
/// popup settings itself — the shell decides whether to show a card.
/// </para>
/// </summary>
public static class UsbWatcher
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(1500);
    private static readonly Dictionary<string, UsbDrive> Known = new(StringComparer.OrdinalIgnoreCase);

    private static DispatcherQueueTimer? _timer;
    private static DispatcherQueue? _ui;

    /// <summary>A removable volume appeared. Raised once per insertion.</summary>
    public static event Action<UsbDrive>? Arrived;

    /// <summary>A previously known removable volume went away.</summary>
    public static event Action<UsbDrive>? Removed;

    public static bool Running => _timer is not null;

    /// <summary>Stops the poll timer. Called when the USB float is switched off
    /// so a closed card does not keep scanning every 1.5 seconds.</summary>
    public static void Stop()
    {
        var timer = _timer;
        _timer = null;
        if (timer is null) return;
        timer.Stop();
        _ui = null;
        Known.Clear();
        App.DevLog("usb: watcher stopped");
    }

    public static void Start()
    {
        if (_timer is not null) return;

        _ui = DispatcherQueue.GetForCurrentThread();
        if (_ui is null)
        {
            App.DevLog("usb: no dispatcher, watcher not started");
            return;
        }

        // Seed before the first tick: a drive already plugged in at launch is
        // not news, and must not raise a card the moment the shell opens.
        Seed();
        _timer = _ui.CreateTimer();
        _timer.Interval = Tick;
        _timer.Tick += (s, e) => Scan();
        _timer.Start();
        App.DevLog($"usb: watcher started ({Known.Count} drive(s) present)");
    }

    private static void Seed()
    {
        Known.Clear();
        foreach (var drive in Enumerate())
        {
            Known[drive.Root] = drive;
        }
    }

    private static void Scan()
    {
        var now = Enumerate().ToDictionary(d => d.Root, StringComparer.OrdinalIgnoreCase);

        foreach (var gone in Known.Keys.Where(k => !now.ContainsKey(k)).ToList())
        {
            var old = Known[gone];
            Known.Remove(gone);
            App.DevLog($"usb: removed {old.Letter}");
            Removed?.Invoke(old);
        }

        foreach (var added in now.Keys.Where(k => !Known.ContainsKey(k)).ToList())
        {
            var fresh = now[added];
            Known[added] = fresh;
            App.DevLog($"usb: arrived {fresh.Letter} '{fresh.Label}' {fresh.Total / (1024 * 1024)} MB");
            Arrived?.Invoke(fresh);
        }
    }

    private static IEnumerable<UsbDrive> Enumerate()
    {
        var found = new List<UsbDrive>();
        foreach (var info in DriveInfo.GetDrives())
        {
            if (info.DriveType != DriveType.Removable) continue;
            // A: has been a floppy for forty years; a card reader showing up as
            // A: is still not the volume the user just plugged in.
            if (info.Name.StartsWith("A:", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (!info.IsReady) continue;
                var root = Path.GetFullPath(info.RootDirectory.FullName);
                var label = string.IsNullOrWhiteSpace(info.VolumeLabel)
                    ? Localization.T("Usb_NoLabel")
                    : info.VolumeLabel.Trim();
                found.Add(new UsbDrive(root, info.Name.TrimEnd('\\', '/'), label,
                    info.TotalSize, info.AvailableFreeSpace));
            }
            catch (Exception ex)
            {
                App.DevLog("usb: probe failed — " + ex.Message);
            }
        }
        return found;
    }

    /// <summary>Re-reads one volume after a scan so capacity shown in the card
    /// reflects what is actually there now, not the value at insertion.</summary>
    public static UsbDrive? Refresh(UsbDrive drive)
    {
        try
        {
            var info = new DriveInfo(drive.Root);
            if (!info.IsReady) return null;
            return new UsbDrive(drive.Root, drive.Letter,
                string.IsNullOrWhiteSpace(info.VolumeLabel) ? Localization.T("Usb_NoLabel") : info.VolumeLabel.Trim(),
                info.TotalSize, info.AvailableFreeSpace);
        }
        catch
        {
            return null;
        }
    }
}
