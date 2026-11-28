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
        return new FontIcon
        {
            Glyph = glyph ?? "\uE946", // info glyph for an unknown key
            FontFamily = Fluent,
            // A glyph's ink sits inside its em box, while the old stroked path
            // filled the full box: +2 keeps every slot the same visual weight.
            FontSize = size + 2,
            Foreground = brush,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }
}
