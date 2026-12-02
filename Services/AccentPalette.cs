using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Rewrites the accent brushes inside Theme.xaml's theme dictionaries. The brush
/// objects themselves are kept — only their Color changes — so every live
/// {ThemeResource Accent} consumer repaints without a rebuild.
///
/// The accent value is a hex colour (#RRGGBB). Anything on the Windows 48-colour
/// palette or a fully custom colour is valid; legacy keys from earlier builds
/// ("blue", "red", …) are mapped onto the official palette on load.
/// </summary>
public static class AccentPalette
{
    /// <summary>
    /// Brand default: the shield green sampled from Assets/SevenEndpoint.png
    /// (mean of its strong-green pixels). Not one of the Windows 48 swatches, so
    /// <see cref="Controls.AccentPicker"/> prepends it as its own tile — that
    /// keeps a selected tile visible out of the box.
    /// </summary>
    public const string Default = "#1CAF52";

    /// <summary>Green that the logo mark is built from — the brand accent.</summary>
    public const string Brand = Default;

    // Keys persisted by older builds → the closest official Windows accent.
    private static readonly Dictionary<string, string> Legacy = new(StringComparer.OrdinalIgnoreCase)
    {
        ["blue"] = "#0078D7",
        ["cyan"] = "#0099BC",
        ["teal"] = "#00B7C3",
        ["green"] = "#107C10",
        ["amber"] = "#FFB900",
        ["red"] = "#E81123",
        ["purple"] = "#8764B8",
        ["slate"] = "#69797E",
    };

    /// <summary>Turns any stored value (legacy key, #RGB, #RRGGBB, #AARRGGBB) into canonical #RRGGBB.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Default;

        var s = value.Trim();
        if (Legacy.TryGetValue(s, out var mapped)) return mapped;

        try
        {
            var c = Parse(s);
            return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        catch
        {
            return Default;
        }
    }

    public static void Apply(string value, bool animate = false)
    {
        var owner = Palette.FindPaletteOwner();
        if (owner?.ThemeDictionaries is null) return;

        // A one-shot colour decision always wins over the wheel: leaving the
        // cycle running would overwrite the swatch the user just picked on the
        // next frame.
        StopRainbow();

        var accent = Parse(Normalize(value));

        // Light theme shows the colour as-is (exactly what Windows does);
        // dark theme gets a lightened shade so it survives on dark surfaces.
        if (!animate)
        {
            WriteTheme(owner, "Light", accent, Parse("#FFFFFFFF"), 0.12, 0.06);
            WriteTheme(owner, "Dark", Lighten(accent, 0.22, 0.10), Parse("#FF2B2B2B"), 0.20, 0.09);
            return;
        }

        // Transition: capture the brushes' current colours as the "from" frame so a
        // retarget mid-fade continues smoothly from wherever the fade is now. Both
        // theme dictionaries are animated; only the active one is on screen, the
        // other simply ends up correct without a visible jump.
        var frames = new List<(SolidColorBrush Brush, Windows.UI.Color From, Windows.UI.Color To)>();
        Collect(owner, "Light", accent, Parse("#FFFFFFFF"), 0.12, 0.06, frames);
        Collect(owner, "Dark", Lighten(accent, 0.22, 0.10), Parse("#FF2B2B2B"), 0.20, 0.09, frames);
        if (frames.Count == 0) return;
        if (frames.All(f => f.From == f.To)) return;

        StartTransition(frames);
    }

    private static void Collect(ResourceDictionary owner, string themeName,
                                Windows.UI.Color accent, Windows.UI.Color baseColor,
                                double softAmount, double hoverAmount,
                                List<(SolidColorBrush Brush, Windows.UI.Color From, Windows.UI.Color To)> frames)
    {
        if (!owner.ThemeDictionaries.TryGetValue(themeName, out var dictObj) ||
            dictObj is not ResourceDictionary dict)
        {
            return;
        }

        foreach (var (key, color) in PaletteFor(accent, baseColor, softAmount, hoverAmount))
        {
            if (dict.TryGetValue(key, out var existing) && existing is SolidColorBrush brush)
            {
                frames.Add((brush, brush.Color, color));
            }
        }
    }

    private static DispatcherQueueTimer? _transition;

    private static void StartTransition(List<(SolidColorBrush Brush, Windows.UI.Color From, Windows.UI.Color To)> frames)
    {
        StopTransition();

        DispatcherQueue? queue;
        try
        {
            queue = DispatcherQueue.GetForCurrentThread();
        }
        catch
        {
            // No dispatcher on this thread — fall back to a snap.
            foreach (var (brush, _, to) in frames) brush.Color = to;
            return;
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(16);
        timer.Tick += (s, e) =>
        {
            try
            {
            // Cubic ease-out: fast at first, settling gently on the target.
            double t = Math.Min(1.0, watch.Elapsed.TotalMilliseconds / Duration.TotalMilliseconds);
            double k = 1 - Math.Pow(1 - t, 3);
            foreach (var (brush, from, to) in frames)
            {
                brush.Color = Windows.UI.Color.FromArgb(
                    (byte)Math.Round(from.A + (to.A - from.A) * k),
                    (byte)Math.Round(from.R + (to.R - from.R) * k),
                    (byte)Math.Round(from.G + (to.G - from.G) * k),
                    (byte)Math.Round(from.B + (to.B - from.B) * k));
            }

            if (t >= 1)
            {
                _transition = null;
                timer.Stop();
            }
            }
            catch (Exception ex)
            {
                _transition = null;
                timer.Stop();
                App.DevLog("accent transition tick: " + ex.Message);
            }
        };
        _transition = timer;
        timer.Start();
    }

    private static void StopTransition()
    {
        _transition?.Stop();
        _transition = null;
    }

    /// <summary>How long one accent fade runs. Short enough to feel snappy when
    /// the user clicks through swatches back to back.</summary>
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(380);

    // ===================== developer rainbow =====================
    // The wheel reuses the very same brush set as a normal accent change, so
    // every {ThemeResource Accent} consumer — nav indicator, toggles, pills,
    // toasts — follows without knowing this exists.

    private static DispatcherQueueTimer? _rainbow;
    private static double _hue;

    /// <summary>True while the accent is walking the colour wheel.</summary>
    public static bool RainbowActive => _rainbow is not null;

    /// <summary>Kept off the base colour: a rainbow should stay a rainbow, not
    /// slide through the browns and pastels a full HSV sweep would hit.</summary>
    private const double RainbowSaturation = 0.70;
    private const double RainbowValue = 0.92;

    /// <summary>
    /// Starts walking the hue around the wheel. <paramref name="speed"/> is 1…10
    /// and one full turn takes 60/speed seconds, so the slider spans a lazy
    /// minute and a fairly frantic six seconds.
    /// </summary>
    public static void StartRainbow(int speed)
    {
        // Restarting is how a speed change lands. Keep the hue in that case —
        // re-deriving it from the stored accent would yank the colour back every
        // time the slider moved.
        var wasRunning = _rainbow is not null;
        StopRainbow();
        if (Palette.FindPaletteOwner()?.ThemeDictionaries is null)
        {
            App.DevLog("rainbow: no palette owner, staying put");
            return;
        }

        DispatcherQueue? queue;
        try
        {
            queue = DispatcherQueue.GetForCurrentThread();
        }
        catch
        {
            App.DevLog("rainbow: no dispatcher on this thread");
            return;
        }

        if (queue is null)
        {
            App.DevLog("rainbow: dispatcher queue null");
            return;
        }

        speed = Math.Clamp(speed, AppSettings.RainbowSpeedMin, AppSettings.RainbowSpeedMax);
        var degreesPerSecond = 6.0 * speed;

        // Start from the hue the user is already looking at, so switching the
        // effect on does not jump to red.
        if (!wasRunning) _hue = HueOf(Parse(Normalize(AppSettings.Accent)));
        PaintRainbow();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var tick = 0;
        var timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(33);
        timer.Tick += (s, e) =>
        {
try
            {            _hue = (_hue + watch.Elapsed.TotalSeconds * degreesPerSecond) % 360;
            watch.Restart();
            PaintRainbow();
            if (++tick % 30 == 0)
            {
                var live = Palette.FindPaletteOwner();
                var hex = "?";
                if (live?.ThemeDictionaries is not null &&
                    live.ThemeDictionaries.TryGetValue("Dark", out var darkObj) &&
                    darkObj is ResourceDictionary dark &&
                    dark.TryGetValue("Accent", out var brushObj) &&
                    brushObj is SolidColorBrush b)
                {
                    hex = $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}";
                }
                App.DevLog($"rainbow tick {tick} hue={_hue:0} accent={hex}");
            }}
            catch (Exception ex)
            {
                timer.Stop();
                _rainbow = null;
                AppSettings.SetAccentRainbow(false);
                App.DevLog("rainbow tick stopped: " + ex.Message);
            }
        };
        _rainbow = timer;
        timer.Start();
        App.DevLog($"rainbow: started at {degreesPerSecond:0} deg/s from hue {_hue:0}");
    }

    /// <summary>Stops the wheel. The brushes keep whatever colour the last frame
    /// wrote; callers that want the stored accent back call
    /// <see cref="Apply"/> right after.</summary>
    public static void StopRainbow()
    {
        _rainbow?.Stop();
        _rainbow = null;
    }

    private static void PaintRainbow()
    {
        var owner = Palette.FindPaletteOwner();
        if (owner?.ThemeDictionaries is null) return;

        var accent = HsvToRgb(_hue, RainbowSaturation, RainbowValue);
        WriteTheme(owner, "Light", accent, Parse("#FFFFFFFF"), 0.12, 0.06);
        WriteTheme(owner, "Dark", Lighten(accent, 0.22, 0.10), Parse("#FF2B2B2B"), 0.20, 0.09);
    }

    private static double HueOf(Windows.UI.Color c)
    {
        RgbToHsv(c, out var h, out _, out _);
        return h;
    }

    /// <summary>The full set of brushes one theme's dictionary carries for the
    /// accent — shared by the snap and the transition paths so they can never
    /// drift apart.</summary>
    private static IEnumerable<(string Key, Windows.UI.Color Color)> PaletteFor(
        Windows.UI.Color accent, Windows.UI.Color baseColor, double softAmount, double hoverAmount)
    {
        yield return ("Accent", accent);
        yield return ("AccentSoft", Mix(accent, baseColor, softAmount));
        yield return ("RowHover", Mix(accent, baseColor, hoverAmount));
        yield return ("NotiHover", Mix(accent, baseColor, hoverAmount));

        // Fluent system accent brushes (toggles, combo highlights, nav indicator)
        yield return ("AccentFillColorDefaultBrush", accent);
        yield return ("AccentFillColorSecondaryBrush", WithAlpha(accent, 230));
        yield return ("AccentFillColorTertiaryBrush", WithAlpha(accent, 204));
        yield return ("AccentTextFillColorPrimaryBrush", accent);
        yield return ("AccentForegroundPrimaryBrush", ForegroundFor(accent));

        // The ComboBox drop-down paints its selection pill from this key, which
        // the framework aliases to AccentFillColorDefaultBrush through a plain
        // StaticResource — so recolouring that brush alone left the pill on the
        // system accent. Own the key and the pill follows the app accent.
        yield return ("ComboBoxItemPillFillBrush", accent);
    }

    private static void WriteTheme(ResourceDictionary owner, string themeName,
                                   Windows.UI.Color accent, Windows.UI.Color baseColor,
                                   double softAmount, double hoverAmount)
    {
        if (!owner.ThemeDictionaries.TryGetValue(themeName, out var dictObj) ||
            dictObj is not ResourceDictionary dict)
        {
            return;
        }

        foreach (var (key, color) in PaletteFor(accent, baseColor, softAmount, hoverAmount))
        {
            SetBrush(dict, key, color);
        }
    }

    /// <summary>v' = v + amount·(1−v) + lift, with a small saturation boost.</summary>
    private static Windows.UI.Color Lighten(Windows.UI.Color c, double amount, double lift)
    {
        RgbToHsv(c, out double h, out double s, out double v);
        v = Math.Min(1, v + amount * (1 - v) + lift);
        s = Math.Min(1, s * 1.05);
        return HsvToRgb(h, s, v);
    }

    private static void RgbToHsv(Windows.UI.Color c, out double h, out double s, out double v)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double d = max - min;

        v = max;
        s = max <= 0 ? 0 : d / max;

        if (d <= 0)
        {
            h = 0;
        }
        else if (max == r)
        {
            h = 60 * (((g - b) / d) % 6);
        }
        else if (max == g)
        {
            h = 60 * ((b - r) / d + 2);
        }
        else
        {
            h = 60 * ((r - g) / d + 4);
        }

        if (h < 0) h += 360;
    }

    private static Windows.UI.Color HsvToRgb(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60) % 2 - 1));
        double m = v - c;

        (double r, double g, double b) = (h % 360) switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };

        return Windows.UI.Color.FromArgb(255,
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }

    private static Windows.UI.Color WithAlpha(Windows.UI.Color c, byte a)
        => Windows.UI.Color.FromArgb(a, c.R, c.G, c.B);

    /// <summary>White text on dark accents, black on light ones (luminance check).</summary>
    private static Windows.UI.Color ForegroundFor(Windows.UI.Color c)
    {
        var luminance = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
        return luminance > 0.45
            ? Windows.UI.Color.FromArgb(255, 0, 0, 0)
            : Windows.UI.Color.FromArgb(255, 255, 255, 255);
    }

    private static void SetBrush(ResourceDictionary dict, string key, Windows.UI.Color color)
    {
        // Reuse the instance: ThemeResource consumers already hold a reference to
        // it, so recolouring in place repaints them for free.
        if (dict.TryGetValue(key, out var existing) && existing is SolidColorBrush brush)
        {
            brush.Color = color;
        }
        else
        {
            dict[key] = new SolidColorBrush(color);
        }
    }

    private static Windows.UI.Color Mix(Windows.UI.Color accent, Windows.UI.Color baseColor, double amount)
    {
        byte Blend(byte a, byte b) => (byte)Math.Round(a * amount + b * (1 - amount));
        return Windows.UI.Color.FromArgb(255,
            Blend(accent.R, baseColor.R),
            Blend(accent.G, baseColor.G),
            Blend(accent.B, baseColor.B));
    }

    public static Windows.UI.Color Parse(string hex)
    {
        var s = hex.StartsWith("#") ? hex.Substring(1) : hex;
        byte a = 255, r = 0, g = 0, b = 0;

        if (s.Length == 8)
        {
            a = Convert.ToByte(s.Substring(0, 2), 16);
            r = Convert.ToByte(s.Substring(2, 2), 16);
            g = Convert.ToByte(s.Substring(4, 2), 16);
            b = Convert.ToByte(s.Substring(6, 2), 16);
        }
        else if (s.Length == 6)
        {
            r = Convert.ToByte(s.Substring(0, 2), 16);
            g = Convert.ToByte(s.Substring(2, 2), 16);
            b = Convert.ToByte(s.Substring(4, 2), 16);
        }
        else if (s.Length == 3)
        {
            r = Convert.ToByte(new string(s[0], 2), 16);
            g = Convert.ToByte(new string(s[1], 2), 16);
            b = Convert.ToByte(new string(s[2], 2), 16);
        }
        else
        {
            throw new FormatException($"Not a hex colour: {hex}");
        }

        // A stored value that decodes to fully transparent is meaningless — treat
        // the RGB channels as the colour instead of rendering everything invisible.
        if (a == 0) a = 255;

        return Windows.UI.Color.FromArgb(a, r, g, b);
    }
}
