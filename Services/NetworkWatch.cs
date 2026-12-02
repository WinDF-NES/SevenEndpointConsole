using System;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Networking.Connectivity;
// This project has its own DeviceWatcher; the WinRT one needs an alias.
using BtWatcher = Windows.Devices.Enumeration.DeviceWatcher;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// The two events that never reach <c>WM_DEVICECHANGE</c>: a Wi-Fi network being
/// joined and a Bluetooth device finishing its pairing.
///
/// <para>
/// Wi-Fi has no interface arrival — the adapter is already there, only its
/// connection state changes — so it comes from
/// <see cref="NetworkInformation.NetworkStatusChanged"/>, filtered down to
/// adapters of type 71 (IEEE 802.11). Bluetooth pairing is the same story: the
/// system owns the pairing dialog, and what a watcher can observe is the
/// paired-device endpoint appearing afterwards, which is exactly what
/// <c>CreateWatcher(paired: true)</c> reports once its initial enumeration is
/// done.
/// </para>
/// <para>
/// Deliberately not a hook into the Bluetooth stack: intercepting the pairing
/// prompt needs a passkey provider registered as a COM server, and that is a
/// different product.
/// </para>
/// </summary>
public static class NetworkWatch
{
    /// <summary>IEEE 802.11, the only IANA interface type that means Wi-Fi.</summary>
    private const uint WifiInterfaceType = 71;

    /// <summary>Two events per connect (status change plus profile update) would
    /// otherwise show two cards for the same network.</summary>
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(3);

    private static bool _started;
    private static volatile bool _wifiUp;
    private static string _ssid = string.Empty;
    private static DateTime _lastWifi = DateTime.MinValue;

    private static BtWatcher? _bluetooth;
    private static volatile bool _bluetoothReady;
    private static long _lastBtRestart;

    public static void Start()
    {
        if (_started) return;
        _started = true;

        try
        {
            NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
            // Seed the state without showing anything: a network that was
            // already up when the console started is not news.
            var (up, ssid) = WifiState();
            _wifiUp = up;
            _ssid = ssid;
            App.DevLog($"network: wifi up={up} ssid='{ssid}'");
        }
        catch (Exception ex)
        {
            App.DevLog("network: wifi watch failed — " + ex.Message);
        }

        try
        {
            StartBluetooth();
        }
        catch (Exception ex)
        {
            App.DevLog("network: bluetooth watch failed — " + ex.Message);
        }
    }

    /// <summary>Unsubscribes OS callbacks and stops the Bluetooth watcher.</summary>
    public static void Stop()
    {
        if (!_started) return;
        _started = false;
        try { NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged; }
        catch (Exception ex) { App.DevLog("network: unsubscribe failed — " + ex.Message); }
        var bt = _bluetooth;
        _bluetooth = null;
        if (bt is null) return;
        try { bt.Stop(); } catch (Exception ex) { App.DevLog("network: bt stop failed — " + ex.Message); }
        bt.Dispose();
    }

    // ---------------------------------------------------------------- wifi

    private static void OnNetworkStatusChanged(object sender)
    {
        try
        {
            var (up, ssid) = WifiState();
            var previousUp = _wifiUp;
            var previousSsid = _ssid;

            _wifiUp = up;
            if (up) _ssid = ssid;

            if (up == previousUp) return;

            var now = DateTime.UtcNow;
            if (now - _lastWifi < Debounce) return;
            _lastWifi = now;

            if (up)
            {
                App.DevLog($"network: wifi joined '{ssid}'");
                DevicePopupHost.Post(() => DevicePopups.ShowKind(
                    DevicePopupKind.Wifi, ssid, DevicePopupState.Inserted));
            }
            else
            {
                App.DevLog($"network: wifi left '{previousSsid}'");
                DevicePopupHost.Post(() => DevicePopups.ShowKind(
                    DevicePopupKind.Wifi, previousSsid, DevicePopupState.Disconnected));
            }
        }
        catch (Exception ex)
        {
            App.DevLog("network: wifi change failed — " + ex.Message);
        }
    }

    private static (bool Up, string Name) WifiState()
    {
        try
        {
            var internet = NetworkInformation.GetInternetConnectionProfile();
            if (IsWifi(internet)) return (Connected(internet!), internet!.ProfileName);

            // No internet profile (captive portal, local-only) but still joined.
            foreach (var profile in NetworkInformation.GetConnectionProfiles())
            {
                if (IsWifi(profile) && Connected(profile)) return (true, profile.ProfileName);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("network: profile read failed — " + ex.Message);
        }

        return (false, string.Empty);
    }

    private static bool IsWifi(ConnectionProfile? profile) =>
        profile?.NetworkAdapter?.IanaInterfaceType == WifiInterfaceType;

    private static bool Connected(ConnectionProfile profile) =>
        profile.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None;

    // ------------------------------------------------------------ bluetooth

    private static void StartBluetooth()
    {
        _bluetooth = DeviceInformation.CreateWatcher(
            BluetoothDevice.GetDeviceSelectorFromPairingState(true));

        _bluetooth.EnumerationCompleted += (s, e) =>
        {
            _bluetoothReady = true;
            App.DevLog("network: bluetooth enumeration complete");
        };

        // Only after the first enumeration: every already-paired device is
        // reported as Added on start, and mailing the user a card per paired
        // device each launch is not a notification, it is spam.
        _bluetooth.Added += (s, info) =>
        {
            if (!_bluetoothReady) return;
            var name = string.IsNullOrWhiteSpace(info.Name) ? null : info.Name;
            App.DevLog($"network: bluetooth paired '{name}'");
            DevicePopupHost.Post(() => DevicePopups.ShowKind(
                DevicePopupKind.BtPairing, name, DevicePopupState.Paired));
        };

        _bluetooth.Stopped += (s, e) =>
        {
            try
            {
                _bluetoothReady = false;
                // A system-level pause (battery saver, permission change) can
                // fire Stopped in a tight loop; without a cooldown we would
                // restart the watcher continuously and burn a core.
                var now = Environment.TickCount64;
                if (now - _lastBtRestart < 5000) return;
                _lastBtRestart = now;
                _bluetooth?.Start();
            }
            catch (Exception ex)
            {
                App.DevLog("network: bluetooth restart failed — " + ex.Message);
            }
        };

        _bluetooth.Start();
        App.DevLog("network: bluetooth watch started");
    }
}
