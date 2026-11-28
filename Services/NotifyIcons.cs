using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Icon resolution for the device popups.
///
/// The matted PNGs in <c>Assets/Notify</c> ship as embedded resources, and any
/// of them can be replaced by whatever the user picks. A replacement is matted
/// here too — the point is that a screenshot, a product photo or a logo off a
/// white page all end up looking like the built-in set: background gone, cropped
/// to the content, scaled onto one square canvas.
/// </summary>
/// <remarks>
/// Replaced icons live in <c>%LOCALAPPDATA%\SevenEndpoint\Notify\&lt;Key&gt;.png</c>,
/// i.e. outside the install folder, so they survive an update and resetting one
/// is just deleting a file. Nothing here touches AppSettings: the presence of
/// the file is the state, which cannot drift out of sync with the picture.
/// </remarks>
public static class NotifyIcons
{
    /// <summary>Edge of the square every icon is normalised to. The card never
    /// draws one wider than ~230 px, so this is already generous.</summary>
    public const int Canvas = 512;

    /// <summary>Breathing room around the content, as a fraction of the canvas.</summary>
    private const double Padding = 0.06;

    /// <summary>Alpha ramp: differences below Lo are background, above Hi are
    /// the icon. Same numbers as the asset pass, they survive JPEG noise.</summary>
    private const double Lo = 14.0;
    private const double Hi = 60.0;

    /// <summary>Anything above this is analysed at a smaller size — a 6000 px
    /// photo would otherwise cost ~96 MB just to find its bounding box.</summary>
    private const int AnalysisMax = 1600;

    /// <summary>Small icons are scaled up, but only so far; past that the result
    /// is mush with no benefit, the card is only ~150 dip wide anyway.</summary>
    private const double MaxUpscale = 4.0;


    /// <summary>Decoded icons are shared by every card and every row on the
    /// settings page. Loading a 512x512 PNG on each binding read was the single
    /// largest cost of opening the device page.</summary>
    private sealed class CachedIcon
    {
        public required BitmapImage Image { get; init; }
        public string? CustomPath { get; init; }
        public DateTime CustomStamp { get; init; }
    }

    private static readonly Dictionary<string, CachedIcon> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Cards draw at most 152 dip; decode at 256 px so a high-DPI
    /// screen still has headroom without paying for a full 512x512 decode.</summary>
    private const int Decode = 256;

    /// <summary>Call after an import or a reset, so the next card does not keep
    /// showing the picture that is no longer on disk.</summary>
    public static void Invalidate(string key)
    {
        lock (Cache) { Cache.Remove(key); }
    }

    private static BitmapImage NewBitmap() => new()
    {
        DecodePixelWidth = Decode,
        DecodePixelHeight = Decode,
    };

    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SevenEndpoint", "Notify");

    public static string CustomPath(string key) => Path.Combine(Dir, key + ".png");

    public static bool HasCustom(string key)
    {
        try { return File.Exists(CustomPath(key)); }
        catch { return false; }
    }

    /// <summary>Deletes the replacement; the embedded asset takes over again.</summary>
    public static void Reset(string key)
    {
        try
        {
            var path = CustomPath(key);
            if (File.Exists(path)) File.Delete(path);
            Invalidate(key);
        }
        catch (Exception ex)
        {
            App.DevLog("popup: reset image failed " + key + " — " + ex.Message);
        }
    }

    /// <summary>
    /// The picture to draw for a key: the replacement when there is one, the
    /// embedded asset otherwise. Null only when both are missing.
    /// </summary>
    public static BitmapImage? Load(string key)
    {
        try
        {
            var custom = CustomPath(key);
            var stamp = File.Exists(custom)
                ? File.GetLastWriteTimeUtc(custom)
                : DateTime.MinValue;

            lock (Cache)
            {
                // Cache hit when neither side has a custom file, or when the
                // same custom file is still the one that was decoded. A replaced
                // file has a new timestamp, so an import invalidates naturally.
                if (Cache.TryGetValue(key, out var hit) &&
                    ((hit.CustomPath is null && stamp == DateTime.MinValue) ||
                     (hit.CustomPath == custom && hit.CustomStamp == stamp)))
                {
                    return hit.Image;
                }

                BitmapImage image;
                if (stamp != DateTime.MinValue)
                {
                    // Keep the stream alive: BitmapImage decodes lazily and reading
                    // it back from a disposed stream fails silently (blank icon).
                    var bytes = File.ReadAllBytes(custom);
                    image = NewBitmap();
                    image.SetSource(new MemoryStream(bytes, writable: false).AsRandomAccessStream());
                }
                else
                {
                    var embedded = typeof(NotifyIcons).Assembly
                        .GetManifestResourceStream("Notify." + key + ".png");
                    if (embedded is null)
                    {
                        App.DevLog("popup: icon missing " + key);
                        return null;
                    }

                    image = NewBitmap();
                    image.SetSource(embedded.AsRandomAccessStream());
                }

                Cache[key] = new CachedIcon
                {
                    Image = image,
                    CustomPath = stamp == DateTime.MinValue ? null : custom,
                    CustomStamp = stamp,
                };
                return image;
            }
        }
        catch (Exception ex)
        {
            App.DevLog("popup: icon failed " + key + " — " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Crops <paramref name="sourcePath"/> to its content box, scales it to fit
    /// the square canvas and stores it as the replacement for
    /// <paramref name="key"/>. With <paramref name="matte"/> the background is
    /// also removed; without it the picture keeps its own backdrop and only gets
    /// cropped and resized. False when the file cannot be read or nothing is left
    /// (a blank image).
    /// </summary>
    public static async Task<bool> ImportAsync(string key, string sourcePath, bool matte = true)
    {
        try
        {
            using var file = new FileStream(
                sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var stream = file.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream);

            uint fullW = decoder.PixelWidth;
            uint fullH = decoder.PixelHeight;
            if (fullW < 2 || fullH < 2) return false;

            // ---- 1. small copy just to find the background colour and the box
            double probeScale = Math.Min(1.0, (double)AnalysisMax / Math.Max(fullW, fullH));
            uint probeW = Math.Max(1, (uint)Math.Round(fullW * probeScale));
            uint probeH = Math.Max(1, (uint)Math.Round(fullH * probeScale));

            using var probe = probeScale >= 1.0
                ? await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight)
                : await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                    new BitmapTransform
                    {
                        ScaledWidth = probeW,
                        ScaledHeight = probeH,
                        InterpolationMode = BitmapInterpolationMode.Linear,
                    },
                    ExifOrientationMode.IgnoreExifOrientation,
                    ColorManagementMode.ColorManageToSRgb);

            int pw = probe.PixelWidth;
            int ph = probe.PixelHeight;
            var probePixels = ReadPixels(probe, pw, ph);

            // Already transparent (a PNG cut-out)? Then trust it and only crop:
            // running the background matte over it would eat soft edges. Same
            // when matting is switched off: the picture keeps its own backdrop,
            // and "content" is whatever its alpha channel says.
            bool hasAlpha = LooksPreMatted(probePixels, pw, ph);
            bool useAlpha = hasAlpha || !matte;
            double bgR = 255, bgG = 255, bgB = 255;
            if (!useAlpha) (bgR, bgG, bgB) = BorderMedian(probePixels, pw, ph);

            var box = ContentBox(probePixels, pw, ph, useAlpha, bgR, bgG, bgB);
            if (box is null)
            {
                App.DevLog("popup: image empty after matte " + key);
                return false;
            }

            var (minX, minY, maxX, maxY) = box.Value;

            // ---- 2. crop the content box out of the matted pixels and scale it
            // here. Asking BitmapTransform to crop and resize in one call looked
            // right on paper (it reported the sizes we asked for) but stored a
            // sliced picture, so the resampler is local and boring instead.
            int cropW = maxX - minX + 1;
            int cropH = maxY - minY + 1;
            var crop = new byte[cropW * cropH * 4];
            for (int y = 0; y < cropH; y++)
            {
                System.Buffer.BlockCopy(
                    probePixels, ((y + minY) * pw + minX) * 4,
                    crop, y * cropW * 4, cropW * 4);
            }

            int inner = (int)Math.Round(Canvas * (1 - 2 * Padding));
            double fit = Math.Min((double)inner / cropW, (double)inner / cropH);
            fit = Math.Min(fit, MaxUpscale);
            int targetW = Math.Max(1, (int)Math.Round(cropW * fit));
            int targetH = Math.Max(1, (int)Math.Round(cropH * fit));

            // ---- 3. centre it on the square canvas
            var canvas = new byte[Canvas * Canvas * 4];
            Resample(crop, cropW, cropH, canvas, Canvas,
                     targetW, targetH, (Canvas - targetW) / 2, (Canvas - targetH) / 2);

            // ---- 4. write it out; a half-written file must never become the
            // icon, so it lands as .tmp first
            Directory.CreateDirectory(Dir);
            var path = CustomPath(key);
            var tmp = path + ".tmp";

            using (var raw = new DataWriter())
            {
                raw.WriteBytes(canvas);
                using var output = SoftwareBitmap.CreateCopyFromBuffer(
                    raw.DetachBuffer(), BitmapPixelFormat.Bgra8, Canvas, Canvas,
                    BitmapAlphaMode.Straight);

                using var outFile = new FileStream(
                    tmp, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                var encoder = await BitmapEncoder.CreateAsync(
                    BitmapEncoder.PngEncoderId, outFile.AsRandomAccessStream());
                encoder.SetSoftwareBitmap(output);
                await encoder.FlushAsync();
            }

            File.Move(tmp, path, overwrite: true);
            Invalidate(key);
            App.DevLog($"popup: image {key} <- {Path.GetFileName(sourcePath)} " +
                       $"({fullW}x{fullH} probe {pw}x{ph} -> {cropW}x{cropH} -> {targetW}x{targetH}" +
                       (matte ? "" : ", no matte") + ")");
            return true;
        }
        catch (Exception ex)
        {
            App.DevLog("popup: import image failed " + key + " — " + ex.Message);
            return false;
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Draws <paramref name="src"/> into <paramref name="dst"/> at the given size
    /// and offset: an area-average when shrinking, bilinear when growing.
    /// Colours are averaged weighted by alpha, so a dark rim does not bleed into
    /// the transparent side of an edge.
    /// </summary>
    private static void Resample(byte[] src, int sw, int sh,
                                 byte[] dst, int dstW,
                                 int targetW, int targetH, int offX, int offY)
    {
        double stepX = (double)sw / targetW;
        double stepY = (double)sh / targetH;
        bool shrink = stepX >= 1 || stepY >= 1;

        for (int y = 0; y < targetH; y++)
        {
            for (int x = 0; x < targetW; x++)
            {
                double sumA = 0, sumR = 0, sumG = 0, sumB = 0, wSum = 0;

                if (shrink)
                {
                    double x0 = x * stepX, x1 = (x + 1) * stepX;
                    double y0 = y * stepY, y1 = (y + 1) * stepY;
                    int ix0 = (int)Math.Floor(x0), ix1 = (int)Math.Ceiling(x1);
                    int iy0 = (int)Math.Floor(y0), iy1 = (int)Math.Ceiling(y1);
                    if (ix1 <= ix0) ix1 = ix0 + 1;
                    if (iy1 <= iy0) iy1 = iy0 + 1;

                    for (int yy = iy0; yy < iy1; yy++)
                    {
                        int sy = Math.Clamp(yy, 0, sh - 1);
                        double wy = Math.Min(y1, yy + 1) - Math.Max(y0, yy);
                        if (wy <= 0) continue;

                        for (int xx = ix0; xx < ix1; xx++)
                        {
                            int sx = Math.Clamp(xx, 0, sw - 1);
                            double wx = Math.Min(x1, xx + 1) - Math.Max(x0, xx);
                            if (wx <= 0) continue;

                            double w = wx * wy;
                            int i = (sy * sw + sx) * 4;
                            double a = src[i + 3] / 255.0;
                            sumA += a * w;
                            sumB += src[i] * a * w;
                            sumG += src[i + 1] * a * w;
                            sumR += src[i + 2] * a * w;
                            wSum += w;
                        }
                    }
                }
                else
                {
                    double cx = (x + 0.5) * stepX - 0.5;
                    double cy = (y + 0.5) * stepY - 0.5;
                    int x0 = (int)Math.Floor(cx), y0 = (int)Math.Floor(cy);
                    double fx = cx - x0, fy = cy - y0;

                    for (int dy = 0; dy < 2; dy++)
                    {
                        int sy = Math.Clamp(y0 + dy, 0, sh - 1);
                        double wy = dy == 0 ? 1 - fy : fy;
                        if (wy <= 0) continue;

                        for (int dx = 0; dx < 2; dx++)
                        {
                            int sx = Math.Clamp(x0 + dx, 0, sw - 1);
                            double wx = dx == 0 ? 1 - fx : fx;
                            if (wx <= 0) continue;

                            double w = wx * wy;
                            int i = (sy * sw + sx) * 4;
                            double a = src[i + 3] / 255.0;
                            sumA += a * w;
                            sumB += src[i] * a * w;
                            sumG += src[i + 1] * a * w;
                            sumR += src[i + 2] * a * w;
                            wSum += w;
                        }
                    }
                }

                if (wSum <= 0) continue;
                int di = ((y + offY) * dstW + (x + offX)) * 4;
                if (sumA <= 1e-4)
                {
                    dst[di + 3] = 0;
                    continue;
                }

                dst[di] = ClampByte(sumB / sumA);
                dst[di + 1] = ClampByte(sumG / sumA);
                dst[di + 2] = ClampByte(sumR / sumA);
                dst[di + 3] = ClampByte(255 * sumA / wSum);
            }
        }
    }

    private static byte ClampByte(double v) =>
        (byte)Math.Clamp(Math.Round(v), 0, 255);

    private static byte[] ReadPixels(SoftwareBitmap bitmap, int width, int height)
    {
        var buffer = new Windows.Storage.Streams.Buffer((uint)(width * height * 4));
        bitmap.CopyToBuffer(buffer);
        var bytes = new byte[buffer.Length];
        using var reader = DataReader.FromBuffer(buffer);
        reader.ReadBytes(bytes);
        return bytes;
    }

    /// <summary>True when the file already brings its own transparency: a cut-out
    /// PNG would otherwise be re-matted against a median of its own edges.</summary>
    private static bool LooksPreMatted(byte[] pixels, int w, int h)
    {
        int clear = 0, total = 0;
        for (int x = 0; x < w; x++)
        {
            foreach (int y in new[] { 0, h - 1 })
            {
                if (pixels[(y * w + x) * 4 + 3] < 32) clear++;
                total++;
            }
        }
        for (int y = 0; y < h; y++)
        {
            foreach (int x in new[] { 0, w - 1 })
            {
                if (pixels[(y * w + x) * 4 + 3] < 32) clear++;
                total++;
            }
        }
        return total > 0 && clear >= total * 0.4;
    }

    /// <summary>Per-channel median of the border pixels. Median, not mean: one
    /// bright corner (or a subject touching the edge) must not move it.</summary>
    private static (double R, double G, double B) BorderMedian(byte[] pixels, int w, int h)
    {
        var r = new List<byte>(2 * (w + h));
        var g = new List<byte>(2 * (w + h));
        var b = new List<byte>(2 * (w + h));

        void Sample(int x, int y)
        {
            int i = (y * w + x) * 4;
            b.Add(pixels[i]);
            g.Add(pixels[i + 1]);
            r.Add(pixels[i + 2]);
        }

        for (int x = 0; x < w; x++)
        {
            Sample(x, 0);
            Sample(x, h - 1);
        }
        for (int y = 1; y < h - 1; y++)
        {
            Sample(0, y);
            Sample(w - 1, y);
        }

        return (Median(r), Median(g), Median(b));
    }

    private static double Median(List<byte> values)
    {
        values.Sort();
        return values.Count == 0 ? 0 : values[values.Count / 2];
    }

    private static double ColorDistance(byte[] pixels, int i, double r, double g, double b)
    {
        double d = Math.Abs(pixels[i + 2] - r);
        d = Math.Max(d, Math.Abs(pixels[i + 1] - g));
        d = Math.Max(d, Math.Abs(pixels[i] - b));
        return d;
    }

    /// <summary>Bounding box of everything that stays visible after the matte.</summary>
    private static (int MinX, int MinY, int MaxX, int MaxY)? ContentBox(
        byte[] pixels, int w, int h, bool hasAlpha, double bgR, double bgG, double bgB)
    {
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                int alpha;
                if (hasAlpha)
                {
                    alpha = pixels[i + 3];
                }
                else
                {
                    double d = ColorDistance(pixels, i, bgR, bgG, bgB);
                    alpha = d >= Hi ? 255 : d <= Lo ? 0 : (int)Math.Round(255 * (d - Lo) / (Hi - Lo));
                    pixels[i + 3] = (byte)alpha;   // keep the probe's alpha for free
                }

                if (alpha <= 24) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < 0) return null;
        return (minX, minY, maxX, maxY);
    }
}
