using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>One established or listening IPv4 socket.</summary>
public sealed record SocketRow(string Process, string Address, bool Listening);

/// <summary>One autostart entry: registry value or startup-folder file.</summary>
public sealed record StartupRow(string Name, string Command, bool UserScope);

/// <summary>
/// Read-only machine facts used by the toolbox tools. Kept apart from the pages
/// so a tool page only has to render them: everything here is a plain syscall or
/// registry read, with no UI dependency and nothing that needs elevation.
/// </summary>
public static class ToolboxData
{
    // ===================== sockets =====================

    private const int AfInet = 2;
    private const int TcpTableOwnerPidAll = 5;
    private const int MibTcpStateListen = 2;
    private const int MibTcpStateEstablished = 5;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size,
                                                   bool order, int family,
                                                   int tableClass, uint reserved);

    /// <summary>
    /// GetExtendedTcpTable with the owner-pid class: unlike
    /// IPGlobalProperties.GetActiveTcpConnections it carries the PID, and unlike
    /// netstat it is one syscall — no console window, no parsing. Established
    /// rows come first (that is the question being asked), capped so a busy
    /// browser cannot make the list unreadable.
    /// </summary>
    public static List<SocketRow> ReadSockets(int limit = 120)
    {
        var rows = new List<SocketRow>();
        var size = 0;
        var status = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
        if (status != 122) // ERROR_INSUFFICIENT_BUFFER
        {
            return rows;
        }

        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            status = GetExtendedTcpTable(buffer, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
            if (status != 0)
            {
                return rows;
            }

            var count = Marshal.ReadInt32(buffer);
            var cursor = buffer + 4;            // skip dwNumEntries
            const int rowSize = 24;             // six DWORDs

            var names = new Dictionary<int, string>();
            for (var i = 0; i < count; i++, cursor += rowSize)
            {
                var state = Marshal.ReadInt32(cursor);
                if (state != MibTcpStateEstablished && state != MibTcpStateListen)
                {
                    continue;
                }

                var localPort = (ushort)IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(cursor, 8));
                var remotePort = (ushort)IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(cursor, 16));
                var pid = Marshal.ReadInt32(cursor, 20);
                var listening = state == MibTcpStateListen;

                // The table stores addresses as DWORDs in network byte order, so
                // the four bytes in memory are already a.b.c.d — building the
                // IPAddress from them avoids IPAddress(long) rejecting anything
                // with the top bit set as out of range.
                var address = listening
                    ? $"{V4(Marshal.ReadInt32(cursor, 4))}:{localPort}"
                    : $"{V4(Marshal.ReadInt32(cursor, 12))}:{remotePort}";

                rows.Add(new SocketRow(ProcessName(pid, names), address, listening));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return rows
            .OrderBy(r => r.Listening ? 1 : 0)
            .ThenBy(r => r.Process, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit)
            .ToList();
    }

    private static IPAddress V4(int raw) => new(new[]
    {
        (byte)raw, (byte)(raw >> 8), (byte)(raw >> 16), (byte)(raw >> 24),
    });

    private static string ProcessName(int pid, Dictionary<int, string> cache)
    {
        if (cache.TryGetValue(pid, out var cached))
        {
            return cached;
        }

        string name;
        try
        {
            name = pid switch
            {
                0 => "System Idle",
                4 => "System",
                _ => Process.GetProcessById(pid).ProcessName + ".exe",
            };
        }
        catch
        {
            // A socket whose owner already exited between the two calls.
            name = "#" + pid;
        }

        cache[pid] = name;
        return name;
    }

    // ===================== autostart =====================

    /// <summary>
    /// Everything Windows will start at logon: both registry views of Run and
    /// RunOnce for the user and the machine, plus both startup folders. Entries
    /// are de-duplicated by name because the WOW view often mirrors the 64-bit
    /// one and a name may appear in Run and RunOnce alike.
    /// </summary>
    public static List<StartupRow> ReadStartupItems()
    {
        var rows = new List<StartupRow>();

        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                // The 32-bit view of HKCU is the same key as the 64-bit one; only
                // HKLM genuinely has two, and both of them run.
                if (hive == RegistryHive.CurrentUser && view == RegistryView.Registry32)
                {
                    continue;
                }

                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                foreach (var leaf in new[] { "Run", "RunOnce" })
                {
                    using var key = baseKey.OpenSubKey(
                        @"SOFTWARE\Microsoft\Windows\CurrentVersion\" + leaf);
                    if (key is null)
                    {
                        continue;
                    }

                    foreach (var name in key.GetValueNames())
                    {
                        if (string.IsNullOrWhiteSpace(name) ||
                            rows.Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)))
                        {
                            continue;
                        }

                        rows.Add(new StartupRow(
                            name,
                            key.GetValue(name) as string ?? "",
                            hive == RegistryHive.CurrentUser));
                    }
                }
            }
        }

        var userFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        foreach (var folder in new[]
                 {
                     userFolder,
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
                 })
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(file);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                rows.Add(new StartupRow(name, file, folder == userFolder));
            }
        }

        return rows;
    }

    // ===================== hashing =====================

    /// <summary>All three digests in one pass: a 4 GB installer is read once,
    /// not three times. Share.ReadWrite because the console's own scanners may
    /// be holding the file.</summary>
    public static (string Sha256, string Sha1, string Md5) HashFile(string path)
    {
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                                          FileShare.ReadWrite, 1 << 16);
        var buffer = new byte[1 << 16];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            sha256.AppendData(buffer, 0, read);
            sha1.AppendData(buffer, 0, read);
            md5.AppendData(buffer, 0, read);
        }

        return (Lower(sha256.GetHashAndReset()),
                Lower(sha1.GetHashAndReset()),
                Lower(md5.GetHashAndReset()));

        static string Lower(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
