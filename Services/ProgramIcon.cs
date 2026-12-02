using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// The real icon of an executable, for the behaviour-consent dialog.
/// </summary>
/// <remarks>
/// The dialog has to name the program it is asking about, and a stock glyph
/// next to "notepad.exe" tells the user nothing: the icon IS the identity.
/// <para>
/// Two independent routes, because the shell hands out icons in whatever
/// depth the file happens to carry and they have to be read differently:
/// </para>
/// <list type="bullet">
/// <item>The shell thumbnail. The shell renders the icon itself and hands
/// back a PNG with a correct alpha channel, whatever the source depth was.
/// This is the primary route.</item>
/// <item>GDI, as the fallback for files the thumbnail cache does not cover.
/// The colour bitmap is blitted into a 32-bit DIB (so GDI does the depth
/// conversion) and the transparency comes from the 1-bit AND mask, whose set
/// bits are the pixels that stay transparent.</item>
/// </list>
/// <para>
/// Two things this replaced were outright broken. The old code asked GDI to
/// fill a BITMAPINFO whose biBitCount was zero — GDI never fills that field
/// — so every extraction failed and the dialog fell back to a white glyph.
/// And it wrote the bitmap to a fixed file name and loaded it back through a
/// URI, which the shell caches by path: the second program to ask showed the
/// first program's icon.
/// </para>
/// </remarks>
public static class ProgramIcon
{
    /// <summary>
    /// Loads the icon of an executable. Returns null when the file has no
    /// usable icon (a system-level entry such as "(hosts)", or a path that no
    /// longer exists) — the caller then falls back to a generic glyph.
    /// </summary>
    public static async Task<ImageSource?> LoadAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('('))
        {
            return null;
        }

        var viaShell = await TryShellThumbnailAsync(path);
        if (viaShell is not null) return viaShell;

        try
        {
            var pixels = ExtractBgra(path);
            if (pixels is null) return null;
            return await EncodeAsync(pixels.Value.Pixels, pixels.Value.Width, pixels.Value.Height);
        }
        catch (Exception ex)
        {
            App.DevLog("icon: extraction failed — " + ex.Message);
            return null;
        }
    }

    // ------------------------------------------------------- shell thumbnail

    /// <summary>
    /// The shell's own rendering of the file's icon, as a PNG with a real
    /// alpha channel. Nothing to decode by hand and nothing to get wrong.
    /// </summary>
    private static async Task<ImageSource?> TryShellThumbnailAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumb = await file.GetThumbnailAsync(
                ThumbnailMode.SingleItem, 128, ThumbnailOptions.None);

            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumb);
            App.DevLog("icon: shell thumbnail ok for " + path);
            return bitmap;
        }
        catch (Exception ex)
        {
            App.DevLog("icon: shell thumbnail unavailable (" + ex.GetType().Name + ") — using GDI");
            return null;
        }
    }

    // ------------------------------------------------------------- GDI route

    [StructLayout(LayoutKind.Sequential)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public IntPtr dwAttributes;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
        ref SHFILEINFO pszFileInfo, uint cbFileInfo, uint uFlags);

    /// <summary>
    /// Icon handle → straight-alpha BGRA pixels.
    /// </summary>
    private static (byte[] Pixels, int Width, int Height)? ExtractBgra(string path)
    {
        var info = new SHFILEINFO();
        if (SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
                0x00000100 /* SHGFI_ICON */) == IntPtr.Zero)
        {
            App.DevLog("icon: shell lookup failed for " + path);
            return null;
        }

        var hIcon = info.hIcon;
        if (hIcon == IntPtr.Zero)
        {
            App.DevLog("icon: no icon handle for " + path);
            return null;
        }

        // The shell's icon handle is shared; it must NOT be destroyed.
        return IconPixels(hIcon);
    }

    /// <summary>
    /// Reads an icon handle into a pixel buffer.
    /// </summary>
    private static (byte[] Pixels, int Width, int Height)? IconPixels(IntPtr hIcon)
    {
        if (!GetIconInfo(hIcon, out var icon) || icon.hbmColor == IntPtr.Zero)
        {
            App.DevLog("icon: GetIconInfo failed");
            return null;
        }

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;

        IntPtr dstDc = IntPtr.Zero, srcDc = IntPtr.Zero, maskDc = IntPtr.Zero;
        IntPtr oldDst = IntPtr.Zero, oldSrc = IntPtr.Zero, oldMask = IntPtr.Zero;
        IntPtr dib = IntPtr.Zero;
        try
        {
            if (GetObject(icon.hbmColor, Marshal.SizeOf<BITMAP>(), out var bmp) == 0)
            {
                App.DevLog("icon: GetObject failed");
                return null;
            }

            var w = bmp.bmWidth;
            var h = Math.Abs(bmp.bmHeight);
            if (w <= 0 || h <= 0)
            {
                App.DevLog($"icon: bad dimensions {w}x{h}");
                return null;
            }

            // A 32-bit top-down DIB is the destination: GDI converts the
            // source bitmap into it, whatever depth the source was.
            var bi = new BITMAPINFO();
            bi.bmiHeader.biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>();
            bi.bmiHeader.biWidth = -w;
            bi.bmiHeader.biHeight = h;
            bi.bmiHeader.biPlanes = 1;
            bi.bmiHeader.biBitCount = 32;
            bi.bmiHeader.biCompression = 0;         // BI_RGB

            dib = CreateDIBSection(screenDc, ref bi, 0, out var bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) return null;

            dstDc = CreateCompatibleDC(screenDc);
            oldDst = SelectObject(dstDc, dib);

            srcDc = CreateCompatibleDC(screenDc);
            oldSrc = SelectObject(srcDc, icon.hbmColor);
            BitBlt(dstDc, 0, 0, w, h, srcDc, 0, 0, 0x00CC0020 /* SRCCOPY */);

            var px = new byte[w * h * 4];
            Marshal.Copy(bits, px, 0, px.Length);

            // A 32-bit source carries its transparency in the alpha channel
            // and the blit preserves it. Anything shallower has none, so the
            // 1-bit AND mask supplies it: in an icon's mask the SET bits are
            // the pixels that stay transparent.
            if (bmp.bmBitsPixel < 32)
            {
                ApplyMask(screenDc, icon.hbmMask, px, w, h);
            }
            else if (!HasAlpha(px))
            {
                ApplyMask(screenDc, icon.hbmMask, px, w, h);
            }

            App.DevLog($"icon: gdi extracted {w}x{h} bpp={bmp.bmBitsPixel}");
            return (px, w, h);
        }
        finally
        {
            if (maskDc != IntPtr.Zero)
            {
                if (oldMask != IntPtr.Zero) SelectObject(maskDc, oldMask);
                DeleteDC(maskDc);
            }
            if (srcDc != IntPtr.Zero)
            {
                if (oldSrc != IntPtr.Zero) SelectObject(srcDc, oldSrc);
                DeleteDC(srcDc);
            }
            if (dstDc != IntPtr.Zero)
            {
                if (oldDst != IntPtr.Zero) SelectObject(dstDc, oldDst);
                DeleteDC(dstDc);
            }
            if (dib != IntPtr.Zero) DeleteObject(dib);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>True when at least one pixel is not fully transparent.</summary>
    private static bool HasAlpha(byte[] px)
    {
        for (var i = 3; i < px.Length; i += 4)
        {
            if (px[i] != 0) return true;
        }
        return false;
    }

    /// <summary>
    /// Folds the 1-bit AND mask into the alpha channel.
    /// </summary>
    private static void ApplyMask(IntPtr screenDc, IntPtr hMask, byte[] px, int w, int h)
    {
        if (hMask == IntPtr.Zero)
        {
            for (var i = 3; i < px.Length; i += 4) px[i] = 255;
            return;
        }

        var maskDc = CreateCompatibleDC(screenDc);
        if (maskDc == IntPtr.Zero) return;
        try
        {
            var old = SelectObject(maskDc, hMask);
            try
            {
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        var c = GetPixel(maskDc, x, y);
                        var transparent = (c & 0xFFFFFF) == 0xFFFFFF;
                        px[(y * w + x) * 4 + 3] = transparent ? (byte)0 : (byte)255;
                    }
                }
            }
            finally
            {
                SelectObject(maskDc, old);
            }
        }
        finally
        {
            DeleteDC(maskDc);
        }
    }

    /// <summary>
    /// BGRA → PNG in memory → BitmapImage. Encoding in memory rather than to
    /// a file is what keeps one program's icon from being served for the
    /// next one: a URI-addressed bitmap is cached by path.
    /// </summary>
    private static async Task<ImageSource?> EncodeAsync(byte[] bgra, int w, int h)
    {
        using var raw = new DataWriter();
        raw.WriteBytes(bgra);
        using var software = SoftwareBitmap.CreateCopyFromBuffer(
            raw.DetachBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Straight);

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetSoftwareBitmap(software);
        await encoder.FlushAsync();

        stream.Seek(0);
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    // ------------------------------------------------------------ interop

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot, yHotspot;
        public IntPtr hbmMask, hbmColor;
    }

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO info);

    /// <summary>
    /// The GDI BITMAP header. The field widths are load-bearing: bmWidthBytes,
    /// bmPlanes and bmBitsPixel are WORDs, not dwords, and declaring them as
    /// ints shifts everything after them by two bytes — which is enough to
    /// read a colour bitmap's bit depth as garbage.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public short bmWidthBytes;
        public short bmPlanes;
        public short bmBitsPixel;
        public IntPtr bmBits;
    }

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr hObject, int nBytes, out BITMAP lpObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi,
        uint usage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int w, int h,
        IntPtr hdcSrc, int xSrc, int ySrc, int rop);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int x, int y);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
}
