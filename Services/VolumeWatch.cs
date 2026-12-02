using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Decides whether a storage arrival is a USB stick or a portable drive, and
/// where its folder is.
///
/// <para>
/// The transport cannot answer that: a UASP enclosure enumerates as SCSI, just
/// like the built-in NVMe drive, so the old "does the path mention USB" guess
/// called a portable SSD a hard disk and a card reader nothing at all. The drive
/// letter can answer it. Windows mounts the volume a second or so after the
/// interface shows up, so the card waits for it and diffs the drive list against
/// the previous snapshot: the volume that was not there before is the one that
/// was just plugged in, and its <see cref="DriveType"/> separates a stick from a
/// disk.
/// </para>
/// <para>
/// Bonus: the same letter is what the card's 打开目录 button needs, so the two
/// features share one lookup.
/// </para>
/// </summary>
public static class VolumeWatch
{
    /// <summary>The mount manager needs a moment; asking immediately always
    /// returns the old list.</summary>
    private static readonly TimeSpan MountDelay = TimeSpan.FromMilliseconds(1200);

    /// <summary>One plug fires several interface arrivals (disk, volume, WPD);
    /// only the first one gets to look at the drive list.</summary>
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(2.5);

    private static HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _last = DateTime.MinValue;
    private static bool _pending;
    private static string? _fallbackName;

    public static void Start()
    {
        _seen = Snapshot();
        App.DevLog($"volume: watching {_seen.Count} drive(s): {string.Join(" ", _seen)}");
    }

    /// <summary>A disk or volume interface arrived; the drive letter does not
    /// exist yet, so look again in a moment.</summary>
    private static readonly object VolumeGate = new();

    public static void NoteArrival(string? deviceName)
    {
        var now = DateTime.UtcNow;
        string? name;
        lock (VolumeGate)
        {
            if (_pending || now - _last < Debounce) return;
            _pending = true;
            _last = now;
            name = deviceName; // per-event, not shared across overlapping arrivals
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(MountDelay);
                var snapshot = Snapshot();
                List<string> added;
                lock (VolumeGate)
                {
                    added = snapshot.Where(d => !_seen.Contains(d)).ToList();
                    _seen = snapshot;
                }
                DevicePopupHost.Post(() => Show(added, name));
            }
            catch (Exception ex)
            {
                App.DevLog("volume: mount snapshot failed — " + ex.Message);
            }
            finally
            {
                // Without this, one failed snapshot leaves _pending true and
                // every later plug-in is silently ignored for the session.
                lock (VolumeGate) _pending = false;
            }
        });
    }

    /// <summary>A drive left; the snapshot has to follow, otherwise the next
    /// plug of the same letter diffs to nothing.</summary>
    public static void NoteRemoval()
    {
        lock (VolumeGate) _seen = Snapshot();
    }

    /// <summary>Support hook: pretends the letter was not there when the watcher
    /// started, so the diff can be exercised on a machine where plugging in a
    /// stick is not an option.</summary>
    public static void Forget(string letter)
    {
        // "W", "W:" and "W:\" all mean the same drive; the snapshot stores the
        // root as DriveInfo spells it, "W:\".
        var root = letter.Trim().TrimEnd('\\');
        if (root.Length == 1) root += ":";
        root += "\\";

        if (_seen.Remove(root)) App.DevLog($"volume: forgetting {root} for the probe");
        else App.DevLog($"volume: nothing to forget for '{letter}' (have {string.Join(" ", _seen)})");
    }

    private static void Show(List<string> added, string? deviceName = null)
    {
        if (added.Count == 0)
        {
            // Nothing mounted: a BitLocker volume still locked, a card reader
            // with no card, or a disk that only enumerated an interface. A card
            // pointing at a folder that does not exist is worse than none.
            App.DevLog("volume: arrival without a new drive letter, no card");
            return;
        }

        var letter = added.OrderBy(d => d, StringComparer.OrdinalIgnoreCase).First();
        var kind = DevicePopupKind.PortableDrive;
        var text = deviceName ?? letter;

        try
        {
            var drive = new DriveInfo(letter);
            if (drive.DriveType == DriveType.Removable) kind = DevicePopupKind.UsbStick;
            if (!string.IsNullOrWhiteSpace(drive.VolumeLabel)) text = drive.VolumeLabel;
        }
        catch (Exception ex)
        {
            App.DevLog("volume: inspect failed — " + ex.Message);
        }

        var name = $"{text} ({letter.TrimEnd('\\')})";
        App.DevLog($"volume: {letter} -> {kind} '{name}'");
        DevicePopups.ShowKind(kind, name, DevicePopupState.Inserted, letter);
    }

    private static HashSet<string> Snapshot()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType is DriveType.Fixed or DriveType.Removable && drive.IsReady)
                    {
                        set.Add(drive.Name); // "E:\"
                    }
                }
                catch
                {
                    // an empty card slot throws on IsReady; not our problem
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog("volume: snapshot failed — " + ex.Message);
        }

        return set;
    }
}
