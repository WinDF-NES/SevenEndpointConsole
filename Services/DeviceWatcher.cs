using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Watches devices actually arriving, so the popups stop being a developer toy
/// that only the preview buttons can trigger.
///
/// <para>
/// A hidden message-only window receives <c>WM_DEVICECHANGE</c>; the shell
/// reports every device interface (we ask for all of them, not a hand-picked
/// list of class GUIDs, because the interesting ones differ per machine). The
/// interface path is then asked for its friendly name and driver class through
/// CfgMgr32, and that pair decides the popup kind.
/// </para>
/// <para>
/// Deliberately a plain Win32 window rather than a hook on the shell window:
/// WinUI 3 does not expose its WndProc, and subclassing it to sniff messages is
/// the kind of thing that breaks on the next Windows App SDK update.
/// </para>
/// </summary>
public static class DeviceWatcher
{
    private const int WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVNODES_CHANGED = 0x0007;
    private const int DBT_DEVTYP_DEVICEINTERFACE = 5;
    private const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0;
    private const uint DEVICE_NOTIFY_ALL_INTERFACE_CLASSES = 4;

    private const int HWND_MESSAGE = -3;

    /// <summary>One card per kind per few seconds: plugging a dock enumerates
    /// half a dozen interfaces of the same device, and three stacked "USB 设备"
    /// cards would be noise rather than information.</summary>
    private static readonly TimeSpan SameKindWindow = TimeSpan.FromSeconds(4);

    private static readonly Dictionary<DevicePopupKind, DateTime> LastShown = new();

    private static readonly WndProcDelegate Proc = WndProc;
    private static IntPtr _hwnd = IntPtr.Zero;
    private static IntPtr _registration = IntPtr.Zero;
    private static bool _classRegistered;

    public static bool Running => _hwnd != IntPtr.Zero;

    /// <summary>Idempotent: starting twice does nothing.</summary>
    public static void Start()
    {
        if (_hwnd != IntPtr.Zero) return;

        try
        {
            var instance = GetModuleHandleW(null);
            if (!_classRegistered)
            {
                var wc = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
                    hInstance = instance,
                    lpszClassName = "SevenEndpointDeviceWatcher",
                };
                if (RegisterClassExW(ref wc) == 0)
                {
                    App.DevLog("device: RegisterClassEx failed " + Marshal.GetLastWin32Error());
                    return;
                }
                _classRegistered = true;
            }

            // HWND_MESSAGE: no window the user can see, but it still gets the
            // broadcast notifications through the app's message loop.
            _hwnd = CreateWindowExW(
                0, "SevenEndpointDeviceWatcher", "", 0,
                0, 0, 0, 0, new IntPtr(HWND_MESSAGE), IntPtr.Zero, instance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                App.DevLog("device: message window failed " + Marshal.GetLastWin32Error());
                return;
            }

            var filter = new DEV_BROADCAST_DEVICEINTERFACE
            {
                dbcc_size = (uint)Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
                dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
            };
            _registration = RegisterDeviceNotificationW(
                _hwnd, ref filter, DEVICE_NOTIFY_WINDOW_HANDLE | DEVICE_NOTIFY_ALL_INTERFACE_CLASSES);

            App.DevLog(_registration == IntPtr.Zero
                ? "device: RegisterDeviceNotification failed " + Marshal.GetLastWin32Error()
                : "device: watching for arrivals");

            // Everything that has to create a window needs this queue: the
            // storage and network watchers both decide on a background thread.
            DevicePopupHost.Ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            // Enumerating every present interface through SetupDi/CfgMgr32 used
            // to run on the UI thread at start-up. It now runs on a worker; only
            // the (cheap) classification and cache writes come back to the UI.
            WarmRemovalCache();
            VolumeWatch.Start();
            NetworkWatch.Start();
        }
        catch (Exception ex)
        {
            App.DevLog("device: watcher failed — " + ex.Message);
        }
    }

    public static void Stop()
    {
        try
        {
            if (_registration != IntPtr.Zero)
            {
                UnregisterDeviceNotification(_registration);
                _registration = IntPtr.Zero;
            }
            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            App.DevLog("device: stop failed — " + ex.Message);
        }
    }

    // ------------------------------------------------------------- the message

    private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_DEVICECHANGE)
        {
            try
            {
                if (wParam.ToInt64() == DBT_DEVICEARRIVAL && lParam != IntPtr.Zero)
                {
                    OnArrival(lParam);
                }
                else if (wParam.ToInt64() == DBT_DEVICEREMOVECOMPLETE && lParam != IntPtr.Zero)
                {
                    OnRemoval(lParam);
                }
                else if (wParam.ToInt64() == DBT_DEVNODES_CHANGED)
                {
                    // Breadcrumb only. If this line shows up after a device is
                    // plugged but no "arrival" line follows, the window and the
                    // registration are fine and the miss is in classification —
                    // which is exactly the distinction worth having in a log.
                    NoteDevNodesChanged();
                }
            }
            catch (Exception ex)
            {
                // A watcher must never take the shell down with it.
                App.DevLog("device: arrival failed — " + ex.Message);
            }
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static DateTime _lastNodeNote = DateTime.MinValue;

    private static void NoteDevNodesChanged()
    {
        var now = DateTime.UtcNow;
        if (now - _lastNodeNote < TimeSpan.FromSeconds(2)) return;
        _lastNodeNote = now;
        App.DevLog("device: devnodes changed");
    }

    private static void OnArrival(IntPtr lParam)
    {
        var header = Marshal.PtrToStructure<DEV_BROADCAST_HDR>(lParam);

        // Volume broadcasts carry a drive mask instead of an interface path.
        // The disk / USB interface of the same stick arrives as well, so these
        // are skipped rather than guessed at.
        if (header.dbch_devicetype != DBT_DEVTYP_DEVICEINTERFACE) return;
        if (!DevicePopups.Master) return;

        var data = Marshal.PtrToStructure<DEV_BROADCAST_DEVICEINTERFACE>(lParam);
        var path = data.dbcc_name;
        if (string.IsNullOrEmpty(path)) return;
        QueueRead(path, arrival: true);
    }

    /// <summary>
    /// A device left. The devnode is usually already gone by the time this runs,
    /// so the name and the kind come from the cache filled on arrival (and
    /// warmed at start-up for everything that was already attached); a device
    /// the cache has never seen falls back to what the (possibly still readable)
    /// devnode says, and finally to the type's localised name.
    /// </summary>
    private static void OnRemoval(IntPtr lParam)
    {
        var header = Marshal.PtrToStructure<DEV_BROADCAST_HDR>(lParam);
        if (header.dbch_devicetype != DBT_DEVTYP_DEVICEINTERFACE) return;
        if (!DevicePopups.Master) return;

        var data = Marshal.PtrToStructure<DEV_BROADCAST_DEVICEINTERFACE>(lParam);
        var path = data.dbcc_name;
        if (string.IsNullOrEmpty(path)) return;
        QueueRead(path, arrival: false);
    }

    /// <summary>
    /// WM_DEVICECHANGE arrives on the UI thread, often a dozen times for one
    /// plugged device. Reading the devnode (CfgMgr32 P/Invoke) is pure work with
    /// no UI dependency, so it goes to a worker; the message returns immediately
    /// and the classification/show path runs back on the captured UI queue where
    /// Recent / LastShown / CompanionShown stay single-threaded.
    /// </summary>
    private static void QueueRead(string path, bool arrival)
    {
        if (IsInternal(path)) return;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            var device = ReadDevice(path, quiet: true);
            var ui = DevicePopupHost.Ui;
            if (ui is null) return;
            ui.TryEnqueue(() =>
            UiSafe.Run("DeviceWatcher.cs:232", () => {
                if (arrival) HandlePath(path, device);
                else HandleRemoval(path, device);
            }));
        });
    }

    private static void HandleRemoval(string path, (string? Name, string? Class) device)
    {
        if (IsInternal(path)) return;

        if (!Recent.TryGetValue(path, out var seen))
        {
            var guessed = Classify(device.Class, device.Name, path);
            if (guessed is null) return;
            seen = (guessed.Value, device.Name ?? string.Empty);
        }

        Recent.Remove(path);

        // Storage: the drive letter is about to disappear, so there is no folder
        // to offer — just say it is gone, and let the snapshot catch up.
        if (seen.Kind is DevicePopupKind.UsbStick or DevicePopupKind.PortableDrive)
        {
            VolumeWatch.NoteRemoval();
        }

        // A monitor is unplugged, not removed from the machine's inventory —
        // "已断开" is what a pulled HDMI cable looks like to a person, and it
        // matches the wording of the arrival card.
        var state = IsWireless(path) || seen.Kind == DevicePopupKind.Monitor
            ? DevicePopupState.Disconnected
            : DevicePopupState.Removed;

        App.DevLog($"device: removal class from cache kind={seen.Kind} name='{seen.Name}' -> {state}");
        if (Throttled(seen.Kind, state)) return;
        if (SwallowedByCompanion(seen.Kind))
        {
            App.DevLog($"device: {seen.Kind} swallowed by its parent device (removal)");
            return;
        }
        if (DevicePopups.ShowKind(seen.Kind, seen.Name, state)) MarkCompanion(seen.Kind);
    }

    /// <summary>Bluetooth and Wi-Fi "leave" by disconnecting; a cable is pulled.</summary>
    private static bool IsWireless(string path) =>
        Matches(path, "BTHENUM", "BTHLE#", "RADIO#Bluetooth") ||
        path.Contains("MMDEVAPI", StringComparison.OrdinalIgnoreCase);

    /// <summary>Shared by the message handler and the probe.</summary>
    private static void HandlePath(string path, (string? Name, string? Class) device)
    {
        if (IsInternal(path)) return;

        var kind = Classify(device.Class, device.Name, path);

        App.DevLog($"device: arrival class='{device.Class}' name='{device.Name}' -> {kind?.ToString() ?? "ignored"}");
        if (kind is null) return;

        if (kind == DevicePopupKind.Monitor) RememberDisplay(device.Name);
        Remember(path, kind.Value, device.Name);

        // Storage goes to VolumeWatch even during the first seconds after launch:
        // the boot-time enumeration of a disk that was already plugged in diffs
        // to no new drive letter, so it cannot produce a card on its own, while a
        // stick pushed in right after start-up still has to announce itself.
        if (kind is DevicePopupKind.UsbStick or DevicePopupKind.PortableDrive)
        {
            VolumeWatch.NoteArrival(device.Name);
            return;
        }

        if (Throttled(kind.Value, DevicePopupState.Inserted)) return;
        if (SwallowedByCompanion(kind.Value))
        {
            App.DevLog($"device: {kind.Value} swallowed by its parent device (arrival)");
            return;
        }
        if (DevicePopups.ShowKind(kind.Value, device.Name)) MarkCompanion(kind.Value);
    }

    /// <summary>One card per kind per few seconds — a dock enumerates half a dozen
    /// interfaces of the same device, and three stacked cards would be noise.</summary>
    private static bool Throttled(DevicePopupKind kind, DevicePopupState state)
    {
        if (LastShown.TryGetValue(kind, out var last) && DateTime.UtcNow - last < SameKindWindow)
        {
            return true;
        }

        LastShown[kind] = DateTime.UtcNow;
        return false;
    }

    /// <summary>Path → what it was, so a removal can still name the device.</summary>
    private static readonly Dictionary<string, (DevicePopupKind Kind, string Name)> Recent = new();

    /// <summary>The interface classes worth remembering at start-up: exactly the
    /// ones <see cref="Classify"/> can name. Listing them costs a few
    /// microseconds each and only happens once.</summary>
    private static readonly string[] WarmClasses =
    {
        // Monitors first: audio endpoints are matched against the display name
        // list (see BelongsToDisplay), so that list has to exist before the
        // audio class is walked.
        "{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", // monitor
        "{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", // keyboard
        "{378de44c-56ef-11d1-bc8c-00a0c91405dd}", // mouse
        "{4d1e55b2-f16f-11cf-88cb-001111000030}", // HID collection
        "{53f56307-b6bf-11d0-94f2-00a0c91efb8b}", // disk
        // The volume class is deliberately absent: its interface paths are not
        // device instances, so they cannot be resolved to a name, and storage
        // cards are named by VolumeWatch from the drive letter anyway.
        "{2eef81be-33fa-4800-9670-1cd474972c3f}", // audio endpoint
        "{a5dcbf10-6530-11d2-901f-00c04fb951ed}", // USB device
        "{6ac27878-a6fa-4155-ba85-f98f491d4f33}", // portable device
        "{0850302a-b7c9-4fda-9be9-90576b8d46f0}", // bluetooth radio
        "{ad498944-762f-11d3-8dcb-00606721d4c8}", // network adapter
    };

    /// <summary>
    /// Fills <see cref="Recent"/> with the devices that were already attached
    /// when the console started.
    /// <para>
    /// Without this, unplugging something that predates the process produced a
    /// card with the type's sample name — the devnode is gone by the time the
    /// removal arrives, so there is nothing left to read, and the card said
    /// "Keychron K3" for a Logitech keyboard. The cache is only ever written on
    /// arrival, so anything plugged in before the watcher existed was never in
    /// it.
    /// </para>
    /// </summary>
    private static void WarmRemovalCache()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            // SetupDi + CfgMgr32 only: no shared dictionary is touched here.
            var found = new List<(string Path, string? Name, string? Class)>();
            try
            {
                foreach (var text in WarmClasses)
                {
                    if (!Guid.TryParse(text, out var interfaceClass)) continue;
                    foreach (var path in InterfacePaths(interfaceClass))
                    {
                        if (IsInternal(path)) continue;
                        var device = ReadDevice(path, quiet: true);
                        found.Add((path, device.Name, device.Class));
                    }
                }
            }
            catch (Exception ex)
            {
                App.DevLog("device: warm-up failed — " + ex.Message);
            }

            var ui = DevicePopupHost.Ui;
            if (ui is null) return;
            ui.TryEnqueue(() =>
            UiSafe.Run("DeviceWatcher.cs:391", () => {
                var filled = 0;
                foreach (var entry in found)
                {
                    if (Recent.ContainsKey(entry.Path)) continue;

                    // Classify reads DisplayNames and the companion tables, all
                    // of which are UI-thread-only; keep it here.
                    var kind = Classify(entry.Class, entry.Name, entry.Path);
                    if (kind is null) continue;

                    if (kind == DevicePopupKind.Monitor) RememberDisplay(entry.Name);
                    Remember(entry.Path, kind.Value, entry.Name);
                    filled++;
                }

                App.DevLog($"device: warmed {filled} interface(s) so removals can be named");
                foreach (var sample in Recent.Take(6))
                {
                    App.DevLog($"device: warmed {sample.Value.Kind} '{sample.Value.Name}'");
                }
            }));
        });
    }

    /// <summary>
    /// Every present interface path of one interface class.
    /// <para>
    /// cfgmgr32's device-node form needs a valid devnode: passing 0 for the
    /// instance does not mean "all devices" here, it returns an empty list, which
    /// is why the first attempt warmed nothing at all. SetupDi walks the class
    /// directly, which is what this needs.
    /// </para>
    /// </summary>
    private static List<string> InterfacePaths(Guid interfaceClass)
    {
        var paths = new List<string>();
        var set = SetupDiGetClassDevsW(
            ref interfaceClass, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);

        if (set == InvalidHandle) return paths;

        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>(),
            };

            for (uint index = 0;
                 SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref interfaceClass, index, ref data);
                 index++)
            {
                if (SetupDiGetDeviceInterfaceDetailW(set, ref data, IntPtr.Zero, 0, out var required, IntPtr.Zero)
                    || required == 0)
                {
                    // The first call only reports the size; a path that already
                    // fits is the one case where it succeeds.
                }

                if (required == 0) continue;

                var buffer = Marshal.AllocHGlobal((int)required);
                try
                {
                    // cbSize is the size of the fixed part: 4 bytes of length plus
                    // one WCHAR, padded to the pointer size on 64-bit.
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetailW(set, ref data, buffer, required, out _, IntPtr.Zero))
                    {
                        var path = Marshal.PtrToStringUni(buffer + 4);
                        if (!string.IsNullOrEmpty(path)) paths.Add(path!);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }

                data.cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>();
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }

        return paths;
    }

    private static void Remember(string path, DevicePopupKind kind, string? name)
    {
        if (Recent.Count >= 128) Recent.Clear();
        Recent[path] = (kind, name ?? string.Empty);
    }

    /// <summary>Virtual and root-enumerated devices are not something the user
    /// just plugged in; they arrive in batches at boot. Audio endpoints are the
    /// exception: they live under SWD\MMDEVAPI and are exactly how a Bluetooth
    /// headset announces itself, so they must survive this filter.</summary>
    private static bool IsInternal(string path)
    {
        if (path.Contains("MMDEVAPI", StringComparison.OrdinalIgnoreCase)) return false;

        return path.Contains(@"ROOT#", StringComparison.OrdinalIgnoreCase) ||
               path.Contains(@"HTREE\ROOT", StringComparison.OrdinalIgnoreCase) ||
               // Everything else under SWD is software-enumerated (virtual
               // displays, software devices): nothing the user plugged in.
               path.Contains(@"SWD#", StringComparison.OrdinalIgnoreCase) ||
               path.Contains(@"SWD\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Runs one interface path through the same parse → classify → show path the
    /// message handler uses. Exists for support and for the test script: the
    /// WM_DEVICECHANGE payload cannot be forged from another process, so this is
    /// the only way to check the chain against a real device without unplugging
    /// something.
    /// </summary>
    public static void Probe(string interfacePath, bool show,
                             string? state = null, string? folder = null,
                             string? kindOverride = null)
    {
        var device = ReadDevice(interfacePath);
        var kind = kindOverride?.ToLowerInvariant() switch
        {
            "pairing" => DevicePopupKind.BtPairing,
            "wifi" => DevicePopupKind.Wifi,
            "monitor" => DevicePopupKind.Monitor,
            _ => Classify(device.Class, device.Name, interfacePath),
        };
        var parsed = state?.ToLowerInvariant() switch
        {
            "removed" => DevicePopupState.Removed,
            "disconnected" => DevicePopupState.Disconnected,
            "paired" => DevicePopupState.Paired,
            "pairing" => DevicePopupState.Pairing,
            _ => DevicePopupState.Inserted,
        };
        App.DevLog($"device: probe '{interfacePath}' class='{device.Class}' name='{device.Name}' " +
                   $"guid={(InterfaceClass(interfacePath)?.ToString() ?? "none")} " +
                   $"internal={IsInternal(interfacePath)} state={parsed} -> {kind?.ToString() ?? "ignored"}");
        if (show && kind is { } k) DevicePopups.ShowKind(k, device.Name, parsed, folder);
    }

    // ------------------------------------------------------------- classifying

    private static readonly Guid GuidKeyboard = new("884b96c3-56ef-11d1-bc8c-00a0c91405dd");
    private static readonly Guid GuidMouse = new("378de44c-56ef-11d1-bc8c-00a0c91405dd");
    private static readonly Guid GuidDisk = new("53f56307-b6bf-11d0-94f2-00a0c91efb8b");
    private static readonly Guid GuidVolume = new("53f5630d-b6bf-11d0-94f2-00a0c91efb8b");
    private static readonly Guid GuidAudioEndpoint = new("2eef81be-33fa-4800-9670-1cd474972c3f");
    private static readonly Guid GuidAudioEndpointLegacy = new("2eef81be-33af-46b4-95a9-8c34ce1ac37d");
    private static readonly Guid GuidHid = new("4d1e55b2-f16f-11cf-88cb-001111000030");
    private static readonly Guid GuidUsbDevice = new("a5dcbf10-6530-11d2-901f-00c04fb951ed");
    private static readonly Guid GuidWpd = new("6ac27878-a6fa-4155-ba85-f98f491d4f33");
    private static readonly Guid GuidBluetoothRadio = new("0850302a-b1d9-4fda-a0e3-9d8ed2bff5c4");
    private static readonly Guid GuidNet = new("ad498944-762f-11d0-8dcb-00c04fc3358c");

    /// <summary>GUID_DEVINTERFACE_MONITOR. Displays reach the shell as interface
    /// paths under <c>DISPLAY#</c> with this suffix; the driver class is "Monitor"
    /// as well, so this is only the fallback for paths whose class property did
    /// not come back.</summary>
    private static readonly Guid GuidMonitor = new("e6f07b5f-ee97-4a90-b076-33f57bf4eaa7");

    /// <summary>The <c>{guid}</c> an interface path is suffixed with. Kept
    /// verbatim (braces and all) because that is the "B" GUID form TryParse
    /// expects.</summary>
    private static Guid? InterfaceClass(string path)
    {
        var hash = path.LastIndexOf('#');
        if (hash < 0 || hash == path.Length - 1) return null;
        return Guid.TryParse(path[(hash + 1)..], out var guid) ? guid : null;
    }

    /// <summary>
    /// Resolves what kind of thing this is. The interface class comes first: the
    /// path always carries it, whereas the driver class property is missing on
    /// plenty of interfaces. Keyboard and mouse are checked before anything else
    /// because their driver class is only the generic "HIDClass", which would
    /// degrade a certain answer into a name guess.
    /// </summary>
    private static DevicePopupKind? Classify(string? cls, string? name, string path)
    {
        var c = EffectiveClass(cls, path);
        var n = (name ?? string.Empty).ToLowerInvariant();

        switch (c)
        {
            case "keyboard":
                return DevicePopupKind.Keyboard;
            case "mouse":
                return DevicePopupKind.Mouse;

            case "diskdrive":
            case "volume":
            case "usbstor":
                return RemovableDisk(name, path);

            case "audioendpoint":
            case "media":
            case "audio":
                return AudioRole(n);

            case "bluetooth":
            case "bthenum":
                return DevicePopups.Match(name, bluetooth: true).Kind;

            case "net":
                return IsWifi(n) ? DevicePopupKind.Wifi : null;

            case "monitor":
                return DevicePopupKind.Monitor;

            case "hidclass":
            case "usb":
            case "usbdevice":
                return ByName(name);
        }

        // No class and no recognisable interface GUID: showing a popup for every
        // interface on the machine is worse than showing none.
        return null;
    }

    private static string EffectiveClass(string? cls, string path)
    {
        // Two interface families whose class GUIDs differ per service, so the
        // path itself is the only stable clue.
        if (Matches(path, "BTHENUM#", "BTHLE#", "RADIO#Bluetooth")) return "bluetooth";
        if (path.Contains("MMDEVAPI", StringComparison.OrdinalIgnoreCase)) return "audioendpoint";

        var guid = InterfaceClass(path);

        // These two interface GUIDs say "keyboard" and "mouse" outright.
        if (guid == GuidKeyboard) return "keyboard";
        if (guid == GuidMouse) return "mouse";

        var c = (cls ?? string.Empty).Trim();
        if (c.Length > 0) return c.ToLowerInvariant();

        if (guid == GuidDisk || guid == GuidVolume) return "diskdrive";
        if (guid == GuidAudioEndpoint || guid == GuidAudioEndpointLegacy) return "audioendpoint";
        if (guid == GuidHid) return "hidclass";
        if (guid == GuidBluetoothRadio) return "bluetooth";
        if (guid == GuidNet) return "net";
        if (guid == GuidMonitor) return "monitor";
        if (guid == GuidUsbDevice || guid == GuidWpd) return "usb";

        return string.Empty;
    }

    /// <summary>Internal drives share the DiskDrive class with USB sticks, so the
    /// transport has to be checked before anything is shown — except that a UASP
    /// enclosure looks like SCSI, so a name that says nothing lands on the
    /// generic portable-drive card instead of being dropped.</summary>
    private static DevicePopupKind? RemovableDisk(string? name, string path)
    {
        var byName = ByName(name);
        if (byName is DevicePopupKind.PortableDrive or DevicePopupKind.UsbStick) return byName;

        var usb = Matches(path, "USB#", "USBSTOR", "WPDBUSENUM") ||
                  (name ?? string.Empty).Contains("USB", StringComparison.OrdinalIgnoreCase);
        return usb ? DevicePopupKind.UsbStick : DevicePopupKind.PortableDrive;
    }

    private static DevicePopupKind AudioRole(string lowerName)
    {
        // A display's own audio endpoint arrives together with the DISPLAY
        // interface when the cable goes in; it is part of that device, not a
        // speaker the user bought separately. Two tells, either is enough: the
        // endpoint name says "monitor" outright, or it is built from the
        // display's model token ("PM1561P (NVIDIA High Definition Audio)" for
        // a screen whose friendly name is "Generic Monitor (PM1561P)" — the
        // shell strips the generic prefix, so keyword matching alone misses it).
        if (Matches(lowerName, "monitor", "显示器", "顯示器", "display", "屏幕", "螢幕") ||
            BelongsToDisplay(lowerName))
        {
            return DevicePopupKind.Monitor;
        }
        if (Matches(lowerName, "耳机", "airpod", "headphone", "headset", "buds", "earbud",
                    "hands-free", "handsfree", "hfp"))
        {
            // "Hands-Free" is the call side of a headset that already showed up
            // as an A2DP endpoint; it is the same physical thing.
            return DevicePopupKind.Headphones;
        }
        if (Matches(lowerName, "麦克风", "话筒", "microphone", "mic ", "yeti", "snowball"))
        {
            return DevicePopupKind.Microphone;
        }
        return DevicePopupKind.Speaker;
    }

    // ------------------------------------------------------- companion devices

    /// <summary>Friendly names of the displays this machine has seen, filled at
    /// warm-up and on every monitor arrival. Audio endpoints are matched against
    /// these in <see cref="BelongsToDisplay"/>. Everything that touches this
    /// runs on the UI thread (warm-up, WM_DEVICECHANGE), so no locking.</summary>
    private static readonly HashSet<string> DisplayNames = new(StringComparer.OrdinalIgnoreCase);

    private static void RememberDisplay(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        if (DisplayNames.Add(name))
        {
            App.DevLog($"device: display '{name}' known for audio-endpoint matching");
        }
    }

    /// <summary>True when an audio endpoint's own name is built from a display's
    /// name. The endpoint leads with the model token and appends the driver
    /// description after " (" ("PM1561P (NVIDIA High Definition Audio)"), so the
    /// test is: does the part before the first paren appear inside any display's
    /// friendly name? Four characters minimum keeps "2- Some Headset" and the
    /// like from matching whatever digit happens to be in a model number.</summary>
    private static bool BelongsToDisplay(string audioName)
    {
        var head = audioName;
        var paren = audioName.IndexOf(" (", StringComparison.Ordinal);
        if (paren > 0) head = audioName[..paren];
        head = head.Trim();
        if (head.Length < 4) return false;

        foreach (var display in DisplayNames)
        {
            if (display.Contains(head, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ------------------------------------------------------- companion devices

    /// <summary>One physical device that reports several interfaces (a monitor
    /// with speakers, a headset with a microphone) must not paper the corner
    /// with a stack of cards. Name matching handles the common cases — see
    /// <see cref="AudioRole"/>; this window is the net for endpoints whose name
    /// gives the device away ("NVIDIA High Definition Audio" says nothing).
    /// <para>
    /// One-directional on purpose: the display interface arrives first, its
    /// audio endpoint half a second to two seconds later, and the same holds
    /// for a headset's hands-free microphone. Remembering which kind actually
    /// got a card and silencing its followers costs six lines; a state machine
    /// that could un-pop an already shown card costs a lot more and fixes a
    /// case nobody has ever produced.
    /// </para></summary>
    private static readonly TimeSpan CompanionWindow = TimeSpan.FromSeconds(3);

    private static readonly Dictionary<DevicePopupKind, DateTime> CompanionShown = new();

    private static void MarkCompanion(DevicePopupKind kind) => CompanionShown[kind] = DateTime.UtcNow;

    private static bool CompanionRecently(DevicePopupKind kind) =>
        CompanionShown.TryGetValue(kind, out var at) &&
        DateTime.UtcNow - at < CompanionWindow;

    /// <summary>True when this kind is a follower of something that just got
    /// its own card: a speaker or microphone trailing a monitor, a call
    /// microphone trailing a headset.</summary>
    private static bool SwallowedByCompanion(DevicePopupKind kind)
    {
        if (kind is DevicePopupKind.Speaker or DevicePopupKind.Headphones &&
            CompanionRecently(DevicePopupKind.Monitor))
        {
            return true;
        }
        if (kind == DevicePopupKind.Microphone &&
            (CompanionRecently(DevicePopupKind.Monitor) || CompanionRecently(DevicePopupKind.Headphones)))
        {
            return true;
        }
        return false;
    }

    private static bool IsWifi(string lowerName) =>
        Matches(lowerName, "wi-fi", "wifi", "wlan", "wireless", "无线");

    /// <summary>Name-only guess, used where the class is too generic (HID, USB).</summary>
    private static DevicePopupKind? ByName(string? name)
    {
        var n = (name ?? string.Empty).ToLowerInvariant();
        if (n.Length == 0) return null;
        if (Matches(n, "手柄", "controller", "gamepad", "joystick", "xbox", "dualsense", "dualshock"))
        {
            return DevicePopupKind.Gamepad;
        }

        var matched = DevicePopups.Match(name);
        // Match() falls back to "USB device" for anything it does not know,
        // which would make every HID interface pop a card. Only a real hit counts.
        return matched.Kind == DevicePopupKind.UsbOther ? null : matched.Kind;
    }

    private static bool Matches(string haystack, params string[] needles)
    {
        foreach (var needle in needles)
        {
            if (haystack.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ------------------------------------------------------------ device props

    private const uint CM_LOCATE_DEVNODE_NORMAL = 0;
    private const int CR_SUCCESS = 0;
    private const int CR_BUFFER_SMALL = 0x1A;
    private const uint DEVPROP_TYPE_STRING = 0x12;

    private static readonly DEVPROPKEY PkeyFriendlyName = new()
    {
        fmtid = new Guid(DevPropFmtid),
        pid = 14,
    };

    /// <summary>Most devices carry no friendly name until the user renames them;
    /// the driver description ("HID Keyboard Device") is what actually exists.</summary>
    private static readonly DEVPROPKEY PkeyDeviceDesc = new()
    {
        fmtid = new Guid(DevPropFmtid),
        pid = 2,
    };

    /// <summary>pid 9 is DEVPKEY_Device_Class (a string such as "Keyboard").
    /// pid 10 is DEVPKEY_Device_ClassGuid — a GUID, which fails the string type
    /// check and silently yields no class at all.</summary>
    private static readonly DEVPROPKEY PkeyClass = new()
    {
        fmtid = new Guid(DevPropFmtid),
        pid = 9,
    };

    private const string DevPropFmtid = "a45c254e-df1c-4efd-8020-67d146a850e0";

    /// <summary>
    /// Name and driver class for one interface path.
    ///
    /// <para>
    /// Two dead ends were tried before this one: CM_Get_Device_Interface_PropertyW
    /// only answers interface-scoped keys — it returns 0x37 for devnode
    /// properties — and SetupDiOpenDeviceInterface refuses these paths outright
    /// (0xE0000205). What does work is the devnode instance ID hidden inside the
    /// path: strip the root prefix and the trailing interface class, and the
    /// remaining '#' are really '\'.
    /// </para>
    /// </summary>
    private static (string? Name, string? Class) ReadDevice(string interfacePath, bool quiet = false)
    {
        try
        {
            var instance = DeviceInstanceId(interfacePath);
            if (instance.Length == 0) return (null, null);

            if (CM_Locate_DevNodeW(out var devInst, instance, CM_LOCATE_DEVNODE_NORMAL) != CR_SUCCESS)
            {
                // Volume and some storage paths are not device-instance paths at
                // all, so the start-up warm-up asks for silence: a dozen failures
                // per launch read like a fault and are not one.
                if (!quiet) App.DevLog($"device: locate failed for '{instance}'");
                return (null, null);
            }

            var friendly = GetStringProperty(devInst, PkeyFriendlyName);
            var name = string.IsNullOrWhiteSpace(friendly)
                ? GetStringProperty(devInst, PkeyDeviceDesc)
                : friendly;
            return (name, GetStringProperty(devInst, PkeyClass));
        }
        catch (Exception ex)
        {
            App.DevLog("device: read failed — " + ex.GetType().Name + ": " + ex.Message);
            return (null, null);
        }
    }

    private static string DeviceInstanceId(string path)
    {
        var s = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        var hash = s.LastIndexOf('#');
        if (hash > 0) s = s[..hash];
        return s.Replace('#', '\\').Trim();
    }

    /// <summary>
    /// Reads one string property off a devnode. Two calls because CfgMgr32
    /// reports the needed size through CR_BUFFER_SMALL rather than returning it
    /// alongside a success code.
    /// </summary>
    private static string? GetStringProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        var probe = CM_Get_DevNode_PropertyW(devInst, ref key, out _, null, ref size, 0);
        if (probe != CR_BUFFER_SMALL || size < 2 || size > 4096) return null;

        var buffer = new byte[size];
        var rc = CM_Get_DevNode_PropertyW(devInst, ref key, out var type, buffer, ref size, 0);
        if (rc != CR_SUCCESS || type != DEVPROP_TYPE_STRING) return null;

        var text = System.Text.Encoding.Unicode.GetString(buffer, 0, (int)size);
        var end = text.IndexOf('\0');
        return (end >= 0 ? text[..end] : text).Trim();
    }

    // -------------------------------------------------------------- interop

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct DEV_BROADCAST_HDR
    {
        public uint dbch_size;
        public uint dbch_devicetype;
        public uint dbch_reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public uint dbcc_size;
        public uint dbcc_devicetype;
        public uint dbcc_reserved;
        public Guid dbcc_classguid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 255)]
        public string dbcc_name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEX wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterDeviceNotificationW(
        IntPtr recipient, ref DEV_BROADCAST_DEVICEINTERFACE filter, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnregisterDeviceNotification(IntPtr handle);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Locate_DevNodeW(
        out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_DevNode_PropertyW(
        uint devInst, ref DEVPROPKEY propertyKey, out uint propertyType,
        byte[]? buffer, ref uint bufferSize, uint flags);

    // ------------------------------------------------------------- setupapi

    private const uint DIGCF_PRESENT = 0x02;
    private const uint DIGCF_DEVICEINTERFACE = 0x10;
    private static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid,
        uint memberIndex, ref SP_DEVICE_INTERFACE_DATA data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA data,
        IntPtr detail, uint detailSize, out uint required, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
}
