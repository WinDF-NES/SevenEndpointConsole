using System;
using System.IO;
using System.Reflection;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Sound for the device-popup cards: one setting per event (insert / removal),
/// each either the built-in default (embedded wav), the literal "off", or a
/// path to the user's own file.
/// <para>
/// One <see cref="MediaPlayer"/> is kept for the process. Constructing a player
/// spins up the media stack — several hundred milliseconds the first time — and
/// doing that inside the click handler is exactly what made a new card feel
/// stuck. <see cref="Warmup"/> creates it at idle priority during start-up, and
/// <see cref="Play"/> only swaps the source from then on.
/// </para>
/// <para>
/// The embedded wav is read once and kept as bytes; only a fresh in-memory
/// stream is created per playback. The stream outlives the call (the media stack
/// opens it asynchronously) and is disposed on the next swap or when playback
/// ends, never while it is still the player's source.
/// </para>
/// </summary>
public static class PopupSounds
{
    /// <summary>Stored values of <see cref="AppSettings.PopupSoundInsert"/> /
    /// <see cref="AppSettings.PopupSoundRemove"/> when they are not a path.</summary>
    public const string Default = "default";
    public const string Off = "off";

    private const string InsertResource = "Sound.Insert.wav";

    private static MediaPlayer? _player;
    private static MediaSource? _source;
    private static IRandomAccessStream? _stream;
    private static byte[]? _wav;
    private static readonly object Gate = new();

    /// <summary>
    /// Creates the player before anyone can click a device row. Safe to call
    /// more than once; must run on the UI thread that owns the dispatcher.
    /// </summary>
    public static void Warmup()
    {
        try
        {
            EnsurePlayer();
            App.DevLog("sound: player warmed at idle");
        }
        catch (Exception ex)
        {
            App.DevLog("sound: warmup failed — " + ex.Message);
        }
    }

    private static MediaPlayer EnsurePlayer()
    {
        lock (Gate)
        {
            if (_player is not null) return _player;

            var player = new MediaPlayer { Volume = 1.0, AutoPlay = false };
            player.MediaEnded += (_, _) => ReleaseFinished();
            player.MediaFailed += (_, e) =>
            {
                App.DevLog($"sound: media failed — {e.Error} {e.ErrorMessage}");
                ReleaseFinished();
            };
            player.MediaOpened += (_, _) => App.DevLog("sound: opened");
            _player = player;
            return player;
        }
    }

    /// <summary>Picks the sound for a card being shown. Arrival-ish states play
    /// the insert sound, departures the removal one. A pairing request stays
    /// silent on purpose.</summary>
    public static void PlayFor(DevicePopupState state)
    {
        switch (state)
        {
            case DevicePopupState.Inserted:
            case DevicePopupState.Paired:
                Play(removal: false);
                break;
            case DevicePopupState.Removed:
            case DevicePopupState.Disconnected:
                Play(removal: true);
                break;
        }
    }

    /// <summary>Plays whichever sound is configured for one direction. Never
    /// throws, never blocks on player construction: a missing file or a broken
    /// codec is logged and skipped, because a popup that fails to chime must
    /// still pop.</summary>
    public static void Play(bool removal)
    {
        var src = removal ? AppSettings.PopupSoundRemove : AppSettings.PopupSoundInsert;
        var which = removal ? "remove" : "insert";
        if (src == Off) return;

        try
        {
            var player = EnsurePlayer();
            MediaSource source;
            IRandomAccessStream? stream = null;

            if (src == Default)
            {
                var wav = DefaultWav();
                if (wav is null) return;
                stream = new MemoryStream(wav, writable: false).AsRandomAccessStream();
                source = MediaSource.CreateFromStream(stream, "audio/wav");
            }
            else if (File.Exists(src))
            {
                source = MediaSource.CreateFromUri(new Uri(src));
            }
            else
            {
                // A file the user picked and later moved or deleted. Fall back
                // to silence and say so — silently playing the default instead
                // would make the setting look broken in a subtler way.
                App.DevLog($"sound: {which} file missing '{src}'");
                return;
            }

            lock (Gate)
            {
                // A notification chime is allowed to cut off its predecessor:
                // the alternative is a queue of stale sounds piling up behind a
                // dock that enumerated six interfaces at once.
                player.Pause();

                var oldSource = _source;
                var oldStream = _stream;
                _source = source;
                _stream = stream;
                player.Source = source;

                // Nothing owns the previous source now; dispose one step behind
                // so the media stack has definitely let go of it.
                try { oldSource?.Dispose(); } catch { }
                try { oldStream?.Dispose(); } catch { }
            }

            player.Play();
            App.DevLog($"sound: playing {which} ({(src == Default ? "default" : src)})");
        }
        catch (Exception ex)
        {
            App.DevLog($"sound: {which} failed — {ex.Message}");
        }
    }

    /// <summary>Reads the embedded wav once. A missing resource is logged once
    /// per process rather than on every card.</summary>
    private static byte[]? DefaultWav()
    {
        lock (Gate)
        {
            if (_wav is not null) return _wav;

            using var managed = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream(InsertResource);
            if (managed is null)
            {
                App.DevLog($"sound: {InsertResource} not embedded");
                return null;
            }

            using var buffer = new MemoryStream();
            managed.CopyTo(buffer);
            _wav = buffer.ToArray();
            return _wav;
        }
    }

    /// <summary>Playback ended (or failed): drop the current source/stream but
    /// keep the warmed player for the next card.</summary>
    private static void ReleaseFinished()
    {
        lock (Gate)
        {
            var source = _source;
            var stream = _stream;
            _source = null;
            _stream = null;
            try { source?.Dispose(); } catch { }
            try { stream?.Dispose(); } catch { }
        }
    }
}
