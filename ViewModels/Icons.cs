using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace SevenEndpoint.Console.ViewModels;

/// <summary>
/// Site-wide icon factory. Every glyph comes from Segoe Fluent Icons through
/// the native <see cref="FontIcon"/> control — the same font, sizes and fills
/// Windows 11 itself uses — instead of hand-drawn stroked Feather paths.
/// Codepoints verified against C:\Windows\Fonts\SegoeIcons.ttf (full cmap
/// parse: 2033 mapped codepoints, rendered contact sheets in
/// shots/_seg_sheet_*.png). The font has no rocket anywhere in its range, so
/// the boost pages embed Microsoft's official Fluent System Icons
/// rocket_24_regular stroke path directly in XAML instead.
/// </summary>
public static class Icons
{
    private static readonly Dictionary<string, string> Glyphs = new()
    {
        // ---- shell ----
        ["IconGrid"] = "\uE80F",     // home
        ["IconBell"] = "\uE8BD",     // message
        ["IconBan"] = "\uE8D8",      // blocked (circle + slash)
        ["IconGear"] = "\uE713",     // setting
        ["IconLink"] = "\uE71B",     // link
        ["IconTerminal"] = "\uE756", // command prompt
        ["IconShield"] = "\uEA18",   // shield
        ["IconWarning"] = "\uE7BA",  // triangle with exclamation
        ["IconFolder"] = "\uE838",   // folder open
        ["IconClock"] = "\uE823",    // clock
        ["IconBox"] = "\uE74D",      // delete (quarantine)
        // ---- hardware rows on the About page ----
        ["IconCpu"] = "\uE950",      // chip
        ["IconMemory"] = "\uE964",   // memory stick
        ["IconDrive"] = "\uEDA2",    // usb drive
        ["IconTouch"] = "\uE815",    // touch pointer
        ["IconGpu"] = "\uE7F4",      // display adapter
        ["IconLayers"] = "\uE81E",   // layers
        ["IconMonitor"] = "\uE968",  // monitor + cable
        ["IconCube"] = "\uE7B8",     // archive box
        ["IconWindows"] = "\uE7C1",  // flag
        ["IconTag"] = "\uE8EC",      // tag
        ["IconCalendar"] = "\uE787", // calendar
        ["IconDatabase"] = "\uE8A5", // document
    };

    // Explicit: FontIcon's default family resolves through XamlControlsResources,
    // which top-level windows with their own XamlRoot (scan toast, popups) do
    // not see. "Segoe Fluent Icons" is a system font and resolves everywhere.
    private static readonly FontFamily Fluent = new("Segoe Fluent Icons");

    /// <summary>Builds a brand new FontIcon for the given icon key. The old
    /// stroked-path signature kept its <paramref name="thickness"/> argument so
    /// callers do not have to change; a filled glyph has no stroke.</summary>
    public static FrameworkElement Create(string key, Brush? brush = null, double size = 16, double thickness = 2)
    {
        Glyphs.TryGetValue(key, out var glyph);
        // ⊘ drawn as geometry, not a font glyph: Segoe's U+2298 is a thin
        // uneven outline and Fluent's E8D8 is a different symbol. Keep the
        // circle and slash consistent at every size.
        if (key == "IconBan") return CircledSlash(brush, size);
        return new FontIcon
        {
            Glyph = glyph ?? "\uE946", // info glyph for an unknown key
            FontFamily = Fluent,
            // Exactly the requested size. The old "+2 keeps visual weight"
            // fudge made a 16px slot render a 20px glyph: FontIcon measures to
            // its em box, overflows any fixed-size ContentPresenter around it
            // and the ink spills past the chip edges — the "exploded" icons on
            // the notifications list. Callers that want a louder glyph now ask
            // for a bigger size instead of getting one behind their back.
            FontSize = size,
            Foreground = brush,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static FrameworkElement CircledSlash(Brush? brush, double size)
    {
        var stroke = brush ?? Palette.DynamicBrush("Text");
        const double thickness = 1.6;
        var diameter = Math.Max(8, size - thickness);
        // Keep the slash inside the ring: endpoints sit on the 45° chord,
        // shortened by one stroke so neither cap pokes past the circle.
        var center = size / 2.0;
        // Ring centreline radius minus half a stroke on both ends: the slash
        // stops before the inner edge of the ring, never poking past it.
        var innerRadius = diameter / 2.0 - 2.0 * thickness;
        var chord = innerRadius / Math.Sqrt(2.0);
        return new Grid
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = diameter,
                    Height = diameter,
                    Stroke = stroke,
                    StrokeThickness = thickness,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                new Microsoft.UI.Xaml.Shapes.Line
                {
                    X1 = center - chord,
                    Y1 = center + chord,
                    X2 = center + chord,
                    Y2 = center - chord,
                    Stroke = stroke,
                    StrokeThickness = thickness,
                },
            },
        };
    }
}
