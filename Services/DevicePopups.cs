using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.UI.Xaml.Media.Imaging;
using SevenEndpoint.Console.Views;

namespace SevenEndpoint.Console.Services;

/// <summary>The device events the experimental popup knows how to draw.</summary>
public enum DevicePopupKind
{
    UsbStick,
    Wifi,
    UsbOther,
    BluetoothOther,
    Gamepad,
    PortableDrive,
    Headphones,
    BtPairing,
    Keyboard,
    Speaker,
    Microphone,
    Mouse,
    Monitor,
}

/// <summary>
/// What just happened to the device — the small grey line at the top of the card
/// says which. <see cref="Inserted"/> keeps the type's own wording ("已插入" for
/// storage, "连接成功" for HID, "已接入" for Wi-Fi), because those verbs differ
/// per family; the other states are the same words for everything.
/// </summary>
public enum DevicePopupState
{
    Inserted,
    Removed,
    Disconnected,
    Paired,

    /// <summary>Still waiting for the user to answer, so the two buttons show.</summary>
    Pairing,
}

/// <summary>
/// Everything the popup needs to know about one kind of device: which asset it
/// wears, which grey status line it shows, and which words in a device name
/// identify it. <see cref="Key"/> is also the flag suffix and the PNG name, so
/// the three can never drift apart.
/// </summary>
public sealed class DevicePopupType
{
    public DevicePopupType(
        DevicePopupKind kind, string key, string statusKey, string sample,
        bool pairing, bool bluetooth, params string[] words)
    {
        Kind = kind;
        Key = key;
        StatusKey = statusKey;
        Sample = sample;
        Pairing = pairing;
        Bluetooth = bluetooth;
        Words = words;
    }

    public DevicePopupKind Kind { get; }

    /// <summary>ASCII key: asset `Assets/Notify/{Key}.png`, flag `popup_{key}`.</summary>
    public string Key { get; }

    /// <summary>Localisation key for the small grey line.</summary>
    public string StatusKey { get; }

    /// <summary>Device name used by the developer test buttons.</summary>
    public string Sample { get; }

    /// <summary>Pairing requests keep the card on screen until answered and
    /// carry the 拒绝 / 同意 buttons.</summary>
    public bool Pairing { get; }

    public bool Bluetooth { get; }

    /// <summary>Substrings (lower-case) that identify the device by name.</summary>
    public string[] Words { get; }

    public bool Enabled => DevicePopups.EnabledFor(Key);

    public override string ToString() => Key;
}

/// <summary>
/// The experimental device popups: an iOS-style portrait card that slides in
/// from the bottom-right when something is plugged in or paired.
/// <para>
/// Two gates, both stored in the generic flag map: a master switch
/// (<c>popup_enabled</c>) and one switch per type (<c>popup_headphones</c> …),
/// the latter defaulting to on so the master alone is enough to try the feature.
/// The developer test buttons bypass both — a preview that a switch can silently
/// swallow is not a preview.
/// </para>
/// </summary>
public static class DevicePopups
{
    /// <summary>Master flag. On by default: the cards are the whole point of the
    /// watcher, and a feature that does nothing until someone finds a switch on a
    /// hidden page reads as broken. Kept as a switch so it can still be turned
    /// off; files written before the default flipped are migrated once in
    /// <see cref="AppSettings.Load"/>.</summary>
    public const string MasterFlag = "popup_enabled";

    public static bool Master => AppSettings.Flag(MasterFlag, true);

    public static void SetMaster(bool on) => AppSettings.SetFlag(MasterFlag, on);

    public static string FlagFor(string key) => "popup_" + key.ToLowerInvariant();

    public static bool EnabledFor(string key) => AppSettings.Flag(FlagFor(key), true);

    public static void SetEnabled(string key, bool on) => AppSettings.SetFlag(FlagFor(key), on);

    /// <summary>Order is the order of the developer rows; roughly from "storage"
    /// to "audio", with the pairing request last because it is the only one that
    /// waits for an answer.</summary>
    public static IReadOnlyList<DevicePopupType> Types { get; } = new[]
    {
        new DevicePopupType(DevicePopupKind.UsbStick, "UsbStick",
            "Popup_StatusInserted", "SanDisk Ultra 64GB", false, false,
            "u盘", "u 盘", "usb drive", "usb stick", "flash drive", "闪存盘", "datatraveler"),
        new DevicePopupType(DevicePopupKind.PortableDrive, "PortableDrive",
            "Popup_StatusInserted", "WD My Passport 2TB", false, false,
            "移动硬盘", "portable", "my passport", "elements", "expansion", "外置硬盘"),
        new DevicePopupType(DevicePopupKind.UsbOther, "UsbOther",
            "Popup_StatusInserted", "USB 打印机", false, false,
            "usb", "打印机", "printer", "串口", "serial"),

        new DevicePopupType(DevicePopupKind.Wifi, "Wifi",
            "Popup_StatusJoined", "NewEra-5G", false, false,
            "wi-fi", "wifi", "无线", "wlan", "ssid", "网络"),

        // Right after Wi-Fi: both are "things that just appeared on a cable or a
        // radio", and a monitor sitting with the storage rows would read oddly.
        new DevicePopupType(DevicePopupKind.Monitor, "Monitor",
            "Popup_StatusConnected", "DELL U2723QE", false, false,
            "monitor", "显示器", "display", "屏幕", "投影仪", "projector"),

        new DevicePopupType(DevicePopupKind.Keyboard, "Keyboard",
            "Popup_StatusConnected", "Keychron K3", false, true,
            "键盘", "keyboard", "kbd", "keychron", "magic keyboard"),
        new DevicePopupType(DevicePopupKind.Mouse, "Mouse",
            "Popup_StatusConnected", "Logitech MX Master 3S", false, true,
            "鼠标", "mouse", "trackpad", "trackball", "触控板"),
        new DevicePopupType(DevicePopupKind.Gamepad, "Gamepad",
            "Popup_StatusConnected", "Xbox Wireless Controller", false, true,
            "手柄", "controller", "gamepad", "xbox", "dualsense", "dualshock", "joy-con"),
        new DevicePopupType(DevicePopupKind.Headphones, "Headphones",
            "Popup_StatusConnected", "AirPods Pro", false, true,
            "耳机", "airpod", "headphone", "headset", "buds", "earbud", "wh-", "wf-", "漫步者"),
        new DevicePopupType(DevicePopupKind.Speaker, "Speaker",
            "Popup_StatusConnected", "HomePod mini", false, true,
            "音响", "音箱", "speaker", "soundbar", "homepod", "jbl", "bose"),
        new DevicePopupType(DevicePopupKind.Microphone, "Microphone",
            "Popup_StatusConnected", "Blue Yeti", false, false,
            "麦克风", "话筒", "microphone", "mic", "yeti", "snowball"),
        new DevicePopupType(DevicePopupKind.BluetoothOther, "BluetoothOther",
            "Popup_StatusConnected", "蓝牙适配器", false, true,
            "蓝牙", "bluetooth", "ble"),

        // Last on purpose: the only type that waits for the user.
        new DevicePopupType(DevicePopupKind.BtPairing, "BtPairing",
            "Popup_StatusPairing", "Galaxy Buds2 Pro", true, true,
            "配对", "pairing", "pair"),
    };

    public static DevicePopupType For(DevicePopupKind kind) =>
        Types.First(t => t.Kind == kind);

    /// <summary>
    /// Picks the type from the device name alone — the caller never has to say
    /// what it plugged in. Pairing wins over everything else, then the most
    /// specific product names, and anything left over falls back to the generic
    /// USB / Bluetooth card depending on the transport.
    /// </summary>
    public static DevicePopupType Match(string? deviceName, bool bluetooth = false)
    {
        var name = (deviceName ?? string.Empty).ToLowerInvariant();

        var pairing = For(DevicePopupKind.BtPairing);
        if (name.Contains("配对") || name.Contains("pairing") || name.Contains("pair")) return pairing;

        foreach (var type in Types)
        {
            if (type.Pairing) continue;
            if (type.Words.Any(w => name.Contains(w))) return type;
        }

        return For(bluetooth ? DevicePopupKind.BluetoothOther : DevicePopupKind.UsbOther);
    }

    /// <summary>
    /// The real path: a device showed up. Honours both gates. Returns false when
    /// a switch (or the master) swallowed it, which is what the caller logs.
    /// </summary>
    public static bool Show(string? deviceName, bool bluetooth = false) =>
        ShowKind(Match(deviceName, bluetooth).Kind, deviceName);

    /// <summary>
    /// Same gates, but the kind and the event are already known — the device
    /// watcher reads the driver class and tells us whether the device arrived or
    /// left, which is more reliable than guessing from a name.
    /// <para>
    /// <paramref name="folder"/> is the drive root to offer under the artwork;
    /// only storage cards carry it, and the button opens Explorer there.
    /// </para>
    /// </summary>
    public static bool ShowKind(
        DevicePopupKind kind, string? deviceName,
        DevicePopupState state = DevicePopupState.Inserted,
        string? folder = null)
    {
        var type = For(kind);
        if (!Master)
        {
            App.DevLog($"popup: {type.Key} suppressed (master off)");
            return false;
        }

        if (!type.Enabled)
        {
            App.DevLog($"popup: {type.Key} suppressed (type off)");
            return false;
        }

        // The type's own name, never its sample: "Keychron K3" is a stand-in for
        // the developer preview, and a removal that falls back to it reads as a
        // test card in the middle of the user's own hardware.
        var name = string.IsNullOrWhiteSpace(deviceName)
            ? Localization.T("Popup_Type_" + type.Key)
            : deviceName!;
        DevicePopupHost.Add(type, name, state, folder);
        // Only after the gates passed: a swallowed card must not chime.
        PopupSounds.PlayFor(state);
        return true;
    }

    /// <summary>Developer preview: ignores both gates on purpose.</summary>
    public static void ShowTest(DevicePopupKind kind)
    {
        var type = For(kind);
        App.DevLog($"popup: test {type.Key}");
        DevicePopupHost.Add(type, type.Sample,
            type.Pairing ? DevicePopupState.Pairing : DevicePopupState.Inserted, null);
        // A preview that stays quiet reads as "the sound is broken". Pairing
        // previews keep their request-card silence.
        if (!type.Pairing) PopupSounds.Play(removal: false);
    }
}

/// <summary>
/// Keeps the live cards stacked in the corner, newest at the bottom. Three at a
/// time is plenty: a fourth push drops the oldest, so a machine that enumerates
/// a whole dock at once cannot paper over the screen.
/// </summary>
internal static class DevicePopupHost
{
    private const int MaxLive = 3;

    private static readonly List<DevicePopupWindow> Live = new();

    /// <summary>Dismissed cards are hidden, never closed: Window.Close() costs
    /// ~570 ms of UI-thread time in WinUI 3. Reusing them makes a fourth card
    /// as cheap as the first.</summary>
    private static readonly Stack<DevicePopupWindow> Pool = new();

    /// <summary>Build the first pooled window at idle priority during start-up,
    /// so even the very first device card never pays for creating a XAML island.</summary>
    public static void Warmup()
    {
        // One window per live slot, each queued separately at idle priority so
        // start-up is never blocked by three XAML islands in one callback.
        var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        for (var i = 0; i < MaxLive; i++)
        {
            queue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () =>
                {
                    try
                    {
                        var window = new DevicePopupWindow();
                        window.HideForPool();
                        Pool.Push(window);
                        App.DevLog($"popup perf: pool warmed ({Pool.Count}/{MaxLive}) at idle");
                    }
                    catch (Exception ex)
                    {
                        App.DevLog("popup perf: pool warmup failed — " + ex.Message);
                    }
                });
        }
    }

    /// <summary>The UI thread's queue, captured when the watcher starts. Storage
    /// cards are resolved a second later — after the volume has a drive letter —
    /// and that continuation lands on a worker thread, while XAML will only take
    /// a new window from the thread that owns the dispatcher.</summary>
    public static Microsoft.UI.Dispatching.DispatcherQueue? Ui { get; set; }

    public static void Post(Action action)
    {
        var queue = Ui;
        if (queue is null || !queue.TryEnqueue(() => UiSafe.Run("DevicePopups.cs:311", () => action())))
        {
            App.DevLog("popup: no dispatcher, card dropped");
        }
    }

    public static void Add(DevicePopupType type, string deviceName,
                           DevicePopupState state = DevicePopupState.Inserted,
                           string? folder = null)
    {
        try
        {
            var perf = Stopwatch.StartNew();

            // Evict FIRST: the oldest window hides and goes back into the pool,
            // so the newcomer can reuse it instead of constructing another XAML
            // island. Hide is cheap; this is also where the old code called
            // Window.Close() and stalled the UI thread for ~570 ms.
            while (Live.Count >= MaxLive)
            {
                var oldest = Live[^1];
                Live.RemoveAt(Live.Count - 1);
                oldest.Dismiss(quiet: true);
            }
            App.DevLog($"popup perf: evict {perf.ElapsedMilliseconds} ms");

            var window = Pool.Count > 0 ? Pool.Pop() : new DevicePopupWindow();
            window.Dismissed -= OnDismissed;
            window.Dismissed += OnDismissed;
            window.Configure(type, deviceName, state, folder);
            App.DevLog($"popup perf: acquire+configure {perf.ElapsedMilliseconds} ms");

            Live.Insert(0, window);

            // The cards already on screen move up one slot; the newcomer slides
            // in at the bottom, closest to the corner.
            for (var i = 1; i < Live.Count; i++)
            {
                Live[i].PlaceAt(i, animate: true);
            }
            App.DevLog($"popup perf: relayout {perf.ElapsedMilliseconds} ms");

            window.Enter(0);
            App.DevLog($"popup perf: enter {perf.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            // A popup is decoration: never let it take the shell down.
            App.DevLog("popup: failed — " + ex.Message);
        }
    }

    /// <summary>A card left (clock, button, or eviction): take it out of the
    /// stack, relayout what is still on screen, and keep the window for the
    /// next device instead of destroying it.</summary>
    private static void OnDismissed(object? sender, EventArgs e)
    {
        if (sender is not DevicePopupWindow window) return;

        // Not there any more means the eviction path already took it out;
        // relayouting again would fight the animation already running.
        if (Live.Remove(window)) Relayout(animate: true);
        if (!Pool.Contains(window)) Pool.Push(window);
    }

    private static void Relayout(bool animate)
    {
        for (var i = 0; i < Live.Count; i++)
        {
            Live[i].PlaceAt(i, animate);
        }
    }
}
