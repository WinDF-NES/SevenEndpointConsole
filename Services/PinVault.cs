using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>Stores the pre-boot PIN so the SYSTEM guard service can restore a
/// removed TPM+PIN protector during an armed lockout. Encrypted with DPAPI
/// CRYPTPROTECT_LOCAL_MACHINE under HKLM\SOFTWARE\SevenEndpoint\Guard, so the
/// plaintext PIN never sits in a file or registry value.</summary>
internal static class PinVault
{
    private const string GuardKey = @"SOFTWARE\SevenEndpoint\Guard";
    private const string PinBlobValue = "PinBlob";

    public static void Save(string pin)
    {
        var blob = ProtectLocalMachine(Encoding.UTF8.GetBytes(pin));
        using var key = Registry.LocalMachine.CreateSubKey(GuardKey, writable: true);
        if (key is null) return;
        key.SetValue(PinBlobValue, blob, RegistryValueKind.Binary);
    }

    public static string? Load()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(GuardKey, writable: false);
            var blob = key?.GetValue(PinBlobValue) as byte[];
            if (blob is null || blob.Length == 0) return null;
            var bytes = UnprotectLocalMachine(blob);
            return bytes is null ? null : Encoding.UTF8.GetString(bytes);
        }
        catch { return null; }
    }

    public static void Clear()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(GuardKey, writable: true);
            key?.DeleteValue(PinBlobValue, throwOnMissingValue: false);
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptProtectData(ref DATA_BLOB input, string? description,
        IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DATA_BLOB output);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB input, IntPtr description,
        IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DATA_BLOB output);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] ProtectLocalMachine(byte[] plain)
    {
        var pinned = GCHandle.Alloc(plain, GCHandleType.Pinned);
        try
        {
            var input = new DATA_BLOB { cbData = plain.Length, pbData = pinned.AddrOfPinnedObject() };
            if (!CryptProtectData(ref input, "SevenEndpoint Guard PIN", IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, 0x4 /* CRYPTPROTECT_LOCAL_MACHINE */, out var output))
            {
                throw new InvalidOperationException("DPAPI protect failed: " + Marshal.GetLastWin32Error());
            }
            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally { if (output.pbData != IntPtr.Zero) LocalFree(output.pbData); }
        }
        finally { pinned.Free(); }
    }

    private static byte[]? UnprotectLocalMachine(byte[] blob)
    {
        var pinned = GCHandle.Alloc(blob, GCHandleType.Pinned);
        try
        {
            var input = new DATA_BLOB { cbData = blob.Length, pbData = pinned.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, 0x4 /* CRYPTPROTECT_LOCAL_MACHINE */, out var output)) return null;
            try
            {
                var plain = new byte[output.cbData];
                Marshal.Copy(output.pbData, plain, 0, output.cbData);
                return plain;
            }
            finally { if (output.pbData != IntPtr.Zero) LocalFree(output.pbData); }
        }
        finally { pinned.Free(); }
    }
}
