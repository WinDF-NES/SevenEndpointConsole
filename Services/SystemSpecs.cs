using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>One label / value line on the About page's spec cards.</summary>
public sealed record SpecRow(string Icon, string Label, string Value);

/// <summary>
/// Real machine specs for the About page: WMI for the components that only WMI
/// knows (CPU, DIMMs, GPU, OS caption), the registry for the things WMI gets
/// wrong (VRAM is capped at 4 GB by AdapterRAM being a DWORD) and a little
/// user32 for the current video mode.
///
/// Everything is read on a background thread — a cold WMI query can take a few
/// hundred milliseconds and the page must not stall for it — and every block has
/// a fallback, so a machine with a broken WMI repository still renders the card.
/// </summary>
public static class SystemSpecs
{
    public static Task<(SpecRow[] Hardware, SpecRow[] System)> CollectAsync() => Task.Run(Collect);

    private static (SpecRow[] Hardware, SpecRow[] System) Collect()
    {
        var cpu = ReadCpu();
        var gpu = ReadGpu();

        var hardware = new[]
        {
            new SpecRow("IconCpu", HardwareStrings.T("Hw_CPU"), cpu.Line),
            new SpecRow("IconMemory", HardwareStrings.T("Hw_Ram"), ReadMemory()),
            new SpecRow("IconDrive", HardwareStrings.T("Hw_Disk"), ReadDisks()),
            new SpecRow("IconTouch", HardwareStrings.T("Hw_Touch"), ReadTouch()),
            new SpecRow("IconGpu", HardwareStrings.T("Hw_GPU"), gpu.Name),
            new SpecRow("IconLayers", HardwareStrings.T("Hw_Vram"), gpu.Vram),
            new SpecRow("IconMonitor", HardwareStrings.T("Hw_Display"), ReadDisplay()),
        };

        var system = new[]
        {
            new SpecRow("IconWindows", HardwareStrings.T("Sys_OS"), ReadOsName()),
            new SpecRow("IconTag", HardwareStrings.T("Sys_Version"), ReadOsVersion()),
            new SpecRow("IconCalendar", HardwareStrings.T("Sys_Install"), ReadInstallDate()),
            new SpecRow("IconDatabase", HardwareStrings.T("Sys_Vmem"), ReadVirtualMemory()),
            new SpecRow("IconBox", HardwareStrings.T("Sys_Virt"), ReadVirtualization()),
            new SpecRow("IconCube", HardwareStrings.T("Sys_DirectX"), ReadDirectX()),
        };

        return (hardware, system);
    }

    // ===================== CPU =====================

    private static (string Line, string Name) ReadCpu()
    {
        try
        {
            foreach (var mo in Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor"))
            {
                var name = CleanCpuName(Text(mo, "Name"));
                var cores = Number(mo, "NumberOfCores");
                var threads = Number(mo, "NumberOfLogicalProcessors");
                var mhz = Number(mo, "MaxClockSpeed");

                var parts = new List<string> { name };
                parts.Add($"{cores} {HardwareStrings.T("Hw_Cores")} / {threads} {HardwareStrings.T("Hw_Threads")}");
                if (mhz > 0)
                {
                    parts.Add((mhz / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " GHz");
                }

                return (string.Join(" · ", parts), name);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: cpu query failed: " + ex.Message);
        }

        // Registry fallback: the brand string lives there even when WMI is ill.
        var reg = ReadRegistryString(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
        var mhzReg = ReadRegistryInt(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz");
        var fallback = CleanCpuName(reg ?? "");
        var line = fallback;
        if (Environment.ProcessorCount > 0)
        {
            line += $" · {Environment.ProcessorCount} {HardwareStrings.T("Hw_Threads")}";
        }
        if (mhzReg is > 0)
        {
            line += " · " + (mhzReg.Value / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " GHz";
        }
        return (string.IsNullOrWhiteSpace(fallback) ? "—" : line, fallback);
    }

    /// <summary>"Intel(R) Core(TM) Ultra 5 225F" → "Intel Core Ultra 5 225F".</summary>
    private static string CleanCpuName(string raw)
    {
        var name = raw
            .Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
            .Replace("(tm)", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" CPU ", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("  ", " ");
        name = System.Text.RegularExpressions.Regex.Replace(name, @"\s+", " ").Trim();
        name = System.Text.RegularExpressions.Regex.Replace(name, @"\s+@.*$", "").Trim();
        return name;
    }

    // ===================== memory =====================

    private static string ReadMemory()
    {
        try
        {
            var modules = new List<(double Gb, int Speed, string Vendor, string Part, int Smbios)>();
            foreach (var mo in Query("SELECT Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
            {
                var speed = Number(mo, "ConfiguredClockSpeed");
                if (speed <= 0)
                {
                    speed = Number(mo, "Speed");
                }
                modules.Add((
                    Big(mo, "Capacity") / 1024.0 / 1024 / 1024,
                    speed,
                    Clean(Text(mo, "Manufacturer")),
                    Clean(Text(mo, "PartNumber")),
                    Number(mo, "SMBIOSMemoryType")));
            }

            if (modules.Count > 0)
            {
                var perModule = modules[0].Gb;
                var parts = new List<string> { $"{perModule:0} GB × {modules.Count}" };

                if (modules[0].Speed > 0)
                {
                    var ddr = modules[0].Smbios switch
                    {
                        20 => "DDR",
                        21 or 22 => "DDR2",
                        24 => "DDR3",
                        26 => "DDR4",
                        34 => "DDR5",
                        _ => "",
                    };
                    parts.Add($"{ddr}{(ddr.Length > 0 ? " " : "")}{modules[0].Speed} MT/s".Trim());
                }

                var name = $"{modules[0].Vendor} {modules[0].Part}".Trim();
                if (name.Length > 0)
                {
                    parts.Add(name);
                }

                var slots = ReadMemorySlots();
                if (slots > 0)
                {
                    parts.Add($"{HardwareStrings.T("Hw_Slots")} {modules.Count}/{slots}");
                }

                return string.Join(" · ", parts);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: memory query failed: " + ex.Message);
        }

        // Kernel32 knows the installed total even when the DIMM list is missing.
        if (GetPhysicallyInstalledSystemMemory(out var kb) && kb > 0)
        {
            return $"{kb / 1024.0 / 1024:0} GB";
        }
        return "—";
    }

    private static int ReadMemorySlots()
    {
        try
        {
            foreach (var mo in Query("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray"))
            {
                return Number(mo, "MemoryDevices");
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: memory array query failed: " + ex.Message);
        }
        return 0;
    }

    // ===================== disks =====================

    private static string ReadDisks()
    {
        var parts = new List<string>();
        try
        {
            var models = new List<string>();
            foreach (var mo in Query("SELECT Model, Size, MediaType FROM Win32_DiskDrive"))
            {
                if (Big(mo, "Size") <= 0)
                {
                    continue; // card readers and empty USB sticks report 0
                }
                var model = CleanModel(Text(mo, "Model"));
                if (model.Length > 0 && !models.Contains(model))
                {
                    models.Add(model);
                }
            }
            if (models.Count > 0)
            {
                parts.Add(string.Join(" + ", models));
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: disk query failed: " + ex.Message);
        }

        // Capacity across mounted fixed volumes, the way Explorer adds it up.
        try
        {
            double total = 0, free = 0;
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                {
                    continue;
                }
                total += drive.TotalSize;
                free += drive.AvailableFreeSpace;
            }

            if (total > 0)
            {
                parts.Add($"{HardwareStrings.T("Hw_Used")} {Size(total - free)} / " +
                          $"{HardwareStrings.T("Hw_Total")} {Size(total)}");
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: volume walk failed: " + ex.Message);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : "—";
    }

    /// <summary>Bytes as GB, or TB once the number gets unwieldy.</summary>
    private static string Size(double bytes)
    {
        const double gb = 1024.0 * 1024 * 1024;
        return bytes >= 1024 * gb
            ? (bytes / (1024 * gb)).ToString("0.00", CultureInfo.InvariantCulture) + " TB"
            : (bytes / gb).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
    }

    // ===================== touch =====================

    private static string ReadTouch()
    {
        var points = GetSystemMetrics(SmMaximumTouches);
        return points > 0
            ? $"{points} {HardwareStrings.T("Hw_TouchPoints")}"
            : HardwareStrings.T("Hw_None");
    }

    // ===================== GPU =====================

    private static (string Name, string Vram) ReadGpu()
    {
        try
        {
            var candidates = new List<(string Name, double Vram)>();
            foreach (var mo in Query("SELECT Name, AdapterRAM, PNPDeviceID FROM Win32_VideoController"))
            {
                var name = Clean(Text(mo, "Name"));
                if (name.Length == 0 ||
                    name.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Remote", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase))
                {
                    continue; // virtual-desktop and fallback adapters are not the machine's GPU
                }

                // AdapterRAM is a DWORD: anything above 4 GB wraps around, so the
                // 64-bit size from the display class key is the real number.
                var vram = RegistryVram(name);
                if (vram <= 0)
                {
                    vram = Big(mo, "AdapterRAM");
                }
                candidates.Add((name, vram));
            }

            if (candidates.Count > 0)
            {
                var best = candidates.OrderByDescending(c => c.Vram).First();
                var text = best.Vram > 0
                    ? (best.Vram / 1024.0 / 1024 / 1024).ToString("0.#", CultureInfo.InvariantCulture) + " GB"
                    : "—";
                return (best.Name, text);
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: gpu query failed: " + ex.Message);
        }
        return ("—", "—");
    }

    /// <summary>qwMemorySize out of the display class key for the named adapter.</summary>
    private static double RegistryVram(string adapterName)
    {
        try
        {
            using var classes = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (classes is null)
            {
                return 0;
            }

            foreach (var keyName in classes.GetSubKeyNames())
            {
                using var key = classes.OpenSubKey(keyName);
                if (key?.GetValue("DriverDesc") is not string desc ||
                    !string.Equals(desc.Trim(), adapterName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return key.GetValue("HardwareInformation.qwMemorySize") switch
                {
                    long l when l > 0 => l,
                    int i when i > 0 => i,
                    _ => 0,
                };
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: vram registry read failed: " + ex.Message);
        }
        return 0;
    }

    // ===================== display =====================

    private static string ReadDisplay()
    {
        try
        {
            for (uint i = 0; i < 8; i++)
            {
                var adapter = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
                if (!EnumDisplayDevices(null, i, ref adapter, 0))
                {
                    break;
                }

                // DISPLAY_DEVICE_PRIMARY_DEVICE = 0x4
                if ((adapter.StateFlags & 0x4) == 0)
                {
                    continue;
                }

                var mode = new DevMode { dmSize = (short)Marshal.SizeOf<DevMode>() };
                var hasMode = EnumDisplaySettings(adapter.DeviceName, EnumCurrentSettings, ref mode);

                var monitor = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
                var hasMonitor = EnumDisplayDevices(adapter.DeviceName, 0, ref monitor, 0);
                var (brand, model) = ReadMonitorName(hasMonitor ? monitor.DeviceID : null);

                var name = string.Join(" ", new[] { brand, model }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (name.Length == 0)
                {
                    name = Clean(adapter.DeviceString);
                }

                var parts = new List<string>();
                if (name.Length > 0)
                {
                    parts.Add(name);
                }
                if (hasMode)
                {
                    parts.Add($"{mode.dmPelsWidth} × {mode.dmPelsHeight}");
                    if (mode.dmDisplayFrequency > 1)
                    {
                        parts.Add($"{mode.dmDisplayFrequency} Hz");
                    }
                }
                if (parts.Count > 0)
                {
                    return string.Join(" · ", parts);
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: display probe failed: " + ex.Message);
        }
        return "—";
    }

    /// <summary>
    /// Brand and model from the monitor's EDID. The name descriptor (tag 0xFC)
    /// carries the model; the manufacturer lives in the three-letter PnP id at
    /// the front of the device id ("MONITOR\SAM74A7\...").
    /// </summary>
    private static (string Brand, string Model) ReadMonitorName(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId))
        {
            return ("", "");
        }

        var segments = deviceId.Split('\\');
        if (segments.Length < 2)
        {
            return ("", "");
        }

        var hardwareId = segments[1];
        var brand = BrandOf(hardwareId.Length >= 3 ? hardwareId[..3] : hardwareId);
        var model = "";

        try
        {
            // The instance keys that carry \Device Parameters\EDID live under
            // Enum\DISPLAY (the display enumerator), not Enum\MONITOR.
            using var displays = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY");
            using var vendor = displays?.OpenSubKey(hardwareId);
            if (vendor is not null)
            {
                foreach (var instance in vendor.GetSubKeyNames())
                {
                    using var key = vendor.OpenSubKey(instance + @"\Device Parameters");
                    if (key?.GetValue("EDID") is byte[] edid && edid.Length >= 128)
                    {
                        model = MonitorModelFromEdid(edid);
                        if (model.Length > 0)
                        {
                            break;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: edid read failed: " + ex.Message);
        }

        return (brand, model);
    }

    private static string MonitorModelFromEdid(byte[] edid)
    {
        // Four 18-byte descriptors start at offset 54; 0xFC holds the name.
        for (var block = 0; block < 4; block++)
        {
            var offset = 54 + block * 18;
            if (offset + 18 > edid.Length)
            {
                break;
            }
            if (edid[offset] != 0 || edid[offset + 1] != 0 || edid[offset + 3] != 0xFC)
            {
                continue;
            }

            var name = new StringBuilder();
            for (var i = offset + 5; i < offset + 18; i++)
            {
                if (edid[i] is >= 32 and < 127)
                {
                    name.Append((char)edid[i]);
                }
            }
            return name.ToString().Trim();
        }
        return "";
    }

    private static string BrandOf(string pnp) => pnp.ToUpperInvariant() switch
    {
        "DEL" or "DLL" => "Dell",
        "SAM" or "SEC" => "Samsung",
        "GSM" or "LGD" => "LG",
        "HWP" or "HPN" => "HP",
        "ACR" => "Acer",
        "AUS" or "ASU" => "ASUS",
        "LEN" => "Lenovo",
        "BNQ" => "BenQ",
        "PHL" => "Philips",
        "AOC" => "AOC",
        "MSI" => "MSI",
        "VSC" => "ViewSonic",
        "XVX" or "XYM" => "",
        _ => "",
    };

    // ===================== operating system =====================

    private static string ReadOsName()
    {
        const string cv = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var displayVersion = ReadRegistryString(cv, "DisplayVersion") ?? "";

        var caption = "";
        try
        {
            foreach (var mo in Query("SELECT Caption FROM Win32_OperatingSystem"))
            {
                caption = Clean(Text(mo, "Caption"));
                break;
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: os query failed: " + ex.Message);
        }

        if (caption.Length == 0)
        {
            // The registry still says "Windows 10" on Windows 11, so the build
            // number is what decides the name.
            var product = ReadRegistryString(cv, "ProductName") ?? "Windows";
            var build = ReadRegistryInt(cv, "CurrentBuildNumber") ?? 0;
            caption = build >= 22000
                ? product.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase)
                : product;
        }

        caption = caption.Replace("Microsoft ", "").Trim();
        return displayVersion.Length > 0 ? $"{caption} {displayVersion}" : caption;
    }

    private static string ReadOsVersion()
    {
        const string cv = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var build = ReadRegistryString(cv, "CurrentBuildNumber");
        var ubr = ReadRegistryInt(cv, "UBR");
        var version = Environment.OSVersion.Version;
        var major = ReadRegistryInt(cv, "CurrentMajorVersionNumber") ?? version.Major;
        var minor = ReadRegistryInt(cv, "CurrentMinorVersionNumber") ?? version.Minor;
        var arch = Environment.Is64BitOperatingSystem ? "x64" : "x86";

        var text = $"{major}.{minor}.{build ?? version.Build.ToString(CultureInfo.InvariantCulture)}";
        if (ubr is > 0)
        {
            text += "." + ubr.Value.ToString(CultureInfo.InvariantCulture);
        }
        return $"{text} ({arch})";
    }

    private static string ReadInstallDate()
    {
        try
        {
            foreach (var mo in Query("SELECT InstallDate FROM Win32_OperatingSystem"))
            {
                var value = mo["InstallDate"];
                if (value is DateTime dt)
                {
                    return dt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                }
                if (value is string s && s.Length >= 8)
                {
                    return ManagementDateTimeConverter.ToDateTime(s)
                        .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                }
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: install date query failed: " + ex.Message);
        }

        // Registry keeps the install time as a unix timestamp.
        if (ReadRegistryInt(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallDate") is int unix && unix > 0)
        {
            return DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime()
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        return "—";
    }

    private static string ReadVirtualMemory()
    {
        var totalGb = 0.0;
        var pageGb = 0.0;

        try
        {
            foreach (var mo in Query("SELECT TotalVirtualMemorySize FROM Win32_OperatingSystem"))
            {
                totalGb = Big(mo, "TotalVirtualMemorySize") / 1024.0 / 1024; // KB → GB
                break;
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: virtual memory query failed: " + ex.Message);
        }

        try
        {
            foreach (var mo in Query("SELECT AllocatedBaseSize FROM Win32_PageFileUsage"))
            {
                pageGb += Big(mo, "AllocatedBaseSize") / 1024.0; // MB → GB
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: page file query failed: " + ex.Message);
        }

        var parts = new List<string>();
        if (totalGb > 0)
        {
            parts.Add($"{HardwareStrings.T("Hw_Total")} {totalGb:0.#} GB");
        }
        if (pageGb > 0)
        {
            parts.Add($"{HardwareStrings.T("Hw_PageFile")} {pageGb:0.#} GB");
        }
        return parts.Count > 0 ? string.Join(" · ", parts) : "—";
    }

    private static string ReadVirtualization()
    {
        var enabled = false;
        try
        {
            foreach (var mo in Query("SELECT VirtualizationFirmwareEnabled, VMMonitorModeExtensions FROM Win32_Processor"))
            {
                enabled = mo["VirtualizationFirmwareEnabled"] is true ||
                          mo["VMMonitorModeExtensions"] is true;
                break;
            }
        }
        catch (Exception ex)
        {
            App.DevLog("specs: virtualization query failed: " + ex.Message);
        }

        if (!enabled)
        {
            // Hyper-V running means the features are enabled regardless of what
            // the processor object says.
            try
            {
                foreach (var mo in Query("SELECT HypervisorPresent FROM Win32_ComputerSystem"))
                {
                    enabled = mo["HypervisorPresent"] is true;
                    break;
                }
            }
            catch (Exception ex)
            {
                App.DevLog("specs: hypervisor query failed: " + ex.Message);
            }
        }

        return enabled ? HardwareStrings.T("Val_On") : HardwareStrings.T("Val_Off");
    }

    private static string ReadDirectX()
    {
        // "4.09.00.0904" — 4.09 is DirectX 12, 4.08 is 11.x
        var raw = ReadRegistryString(@"SOFTWARE\Microsoft\DirectX", "Version");
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var head = raw.Split('.')[0];
            return head switch
            {
                "4" => "12",
                "3" => "11",
                _ => raw,
            };
        }
        return "—";
    }

    // ===================== helpers =====================

    private static IEnumerable<ManagementObject> Query(string wql)
    {
        using var searcher = new ManagementObjectSearcher(wql);
        using var results = searcher.Get();
        foreach (ManagementObject mo in results)
        {
            yield return mo;
        }
    }

    private static string Text(ManagementBaseObject mo, string property)
        => (mo[property] as string)?.Trim() ?? "";

    private static int Number(ManagementBaseObject mo, string property)
    {
        try
        {
            return mo[property] switch
            {
                null => 0,
                int i => i,
                uint u => (int)Math.Min(u, int.MaxValue),
                long l => (int)Math.Min(l, int.MaxValue),
                ulong ul => (int)Math.Min(ul, int.MaxValue),
                string s when int.TryParse(s, out var parsed) => parsed,
                var other => Convert.ToInt32(other, CultureInfo.InvariantCulture),
            };
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Wide numbers — byte counts do not fit an int (a 16 GB DIMM is 17 179 869 184,
    /// and clamping it to int.MaxValue showed it as "2 GB").
    /// </summary>
    private static double Big(ManagementBaseObject mo, string property)
    {
        try
        {
            return mo[property] switch
            {
                null => 0,
                ulong ul => ul,
                long l => l,
                uint u => u,
                int i => i,
                string s when double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) => d,
                var other => Convert.ToDouble(other, CultureInfo.InvariantCulture),
            };
        }
        catch
        {
            return 0;
        }
    }

    private static string Clean(string value)
        => System.Text.RegularExpressions.Regex.Replace(value ?? "", @"\s+", " ").Trim();

    /// <summary>Drops the bus suffix WMI appends: "… USB Device" → "…".</summary>
    private static string CleanModel(string value)
    {
        var model = Clean(value);
        foreach (var suffix in new[]
                 {
                     "SCSI Disk Device", "USB Device", "ATA Device", "SATA Disk Device",
                     "SCSI CdRom Device", "Disk Device", "IEEE 1394 SBP2 Device",
                 })
        {
            if (model.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                model = model[..^suffix.Length].Trim();
                break;
            }
        }
        return model;
    }

    private static string? ReadRegistryString(string path, string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return key?.GetValue(name) as string;
        }
        catch
        {
            return null;
        }
    }

    private static int? ReadRegistryInt(string path, string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return key?.GetValue(name) switch
            {
                int i => i,
                long l => (int)Math.Min(l, int.MaxValue),
                string s when int.TryParse(s, out var parsed) => parsed,
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    // ===================== win32 =====================

    private const int SmMaximumTouches = 95;
    private const int EnumCurrentSettings = -1;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index,
                                                  ref DisplayDevice display, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode settings);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    /// <summary>
    /// DEVMODE with the print/display union flattened to its display branch, in
    /// the exact field order GDI writes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public short dmOrientation;
        public short dmPaperSize;
        public short dmPaperLength;
        public short dmPaperWidth;
        public short dmScale;
        public short dmCopies;
        public short dmDefaultSource;
        public short dmPrintQuality;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
    }
}
