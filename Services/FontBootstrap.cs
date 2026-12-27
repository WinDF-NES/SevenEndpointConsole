using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Self-healing bootstrap for the Segoe Fluent Icons font.
///
/// Every FontIcon in the console uses Private Use Area codepoints (U+E000-F8FF)
/// from "Segoe Fluent Icons" (C:\Windows\Fonts\SegoeIcons.ttf). That font ships
/// with Windows 11; Windows 10, LTSC and debloated images do not have it.
/// DirectWrite then falls back to Segoe UI, which has no glyphs in that range,
/// so every icon renders as an empty tofu box while bitmap app icons stay fine.
///
/// The TTF is embedded in the single-file EXE. On a machine where the system
/// font is missing or damaged, Ensure() releases it into the per-user Windows
/// Fonts folder, registers it under HKCU Fonts (persists across reboots without
/// elevation), and adds it to the current session's font table before the first
/// XAML window is created.
/// </summary>
public static class FontBootstrap
{
    private const string FontFileName = "SegoeIcons.ttf";
    private const string ResourceName = "Font.SegoeIcons.ttf";
    private const string RegistryValueName = "Segoe Fluent Icons (TrueType)";
    private const int ExpectedSize = 472516;
    private const uint FR_PRIVATE = 0x10;
    private const uint WM_FONTCHANGE = 0x001D;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    private static bool _done;

    public static void Ensure()
    {
        if (_done) return;
        _done = true;

        try
        {
            var windir = Environment.GetEnvironmentVariable("WINDIR")
                         ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var systemFont = System.IO.Path.Combine(windir, "Fonts", FontFileName);
            var bytes = LoadEmbeddedFont();
            if (bytes is null || bytes.Length == 0)
            {
                App.DevLog("fluent icons: embedded font resource missing");
                return;
            }

            // Windows 11 installs this font system-wide. A truncated or replaced
            // file (debloated / repaired image) is treated as missing. When the
            // size matches, compare content as well: a same-size corrupted or
            // substituted font still renders every icon as an empty box. A
            // genuine newer Windows build with a different font revision keeps
            // its own copy as long as the family name is intact.
            if (File.Exists(systemFont))
            {
                try
                {
                    var installed = File.ReadAllBytes(systemFont);
                    var healthy =
                        installed.Length == ExpectedSize &&
                        CryptographicOperations.FixedTimeEquals(
                            SHA256.HashData(installed), SHA256.HashData(bytes));
                    if (!healthy && installed.Length >= ExpectedSize &&
                        (ContainsSequence(installed, Encoding.BigEndianUnicode.GetBytes("Segoe Fluent Icons")) ||
                         ContainsSequence(installed, Encoding.Unicode.GetBytes("Segoe Fluent Icons"))))
                    {
                        healthy = true;
                    }
                    if (healthy) return;
                    App.DevLog("fluent icons: system font damaged or replaced, bootstrapping");
                }
                catch (Exception ex)
                {
                    App.DevLog("fluent icons: system font check failed: " + ex.Message);
                }
            }

            var userFontsDir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Fonts");
            Directory.CreateDirectory(userFontsDir);
            var target = System.IO.Path.Combine(userFontsDir, FontFileName);

            // A partial extraction from an earlier interrupted run would keep
            // every glyph blank with no error, so verify length before reusing.
            if (!File.Exists(target) || new FileInfo(target).Length != bytes.Length)
                File.WriteAllBytes(target, bytes);

            using (var key = Registry.CurrentUser.OpenSubKey(
                       @"Software\Microsoft\Windows NT\CurrentVersion\Fonts", true)
                   ?? Registry.CurrentUser.CreateSubKey(
                       @"Software\Microsoft\Windows NT\CurrentVersion\Fonts", true))
            {
                key?.SetValue(RegistryValueName, target, RegistryValueKind.String);
            }

            // flags=0 registers the font for the current logon session so
            // DirectWrite enumerates it immediately; FR_PRIVATE is a fallback
            // for locked-down hosts where session-wide registration is denied.
            var added = AddFontResourceExW(target, 0, IntPtr.Zero);
            if (added == 0)
                added = AddFontResourceExW(target, FR_PRIVATE, IntPtr.Zero);

            SendMessageTimeout(new IntPtr(0xFFFF), WM_FONTCHANGE,
                IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 1000, out _);

            App.DevLog($"fluent icons: bootstrapped added={added} path={target}");
        }
        catch (Exception ex)
        {
            App.DevLog("fluent icons: bootstrap failed: " + ex.Message);
        }
    }

    private static bool ContainsSequence(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return false;
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack[i] != needle[0]) continue;
            var match = true;
            for (var j = 1; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return true;
        }
        return false;
    }

    private static byte[]? LoadEmbeddedFont()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream(ResourceName);
        if (stream is null) return null;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int AddFontResourceExW(string lpszFilename, uint fl, IntPtr pdv);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);
}
