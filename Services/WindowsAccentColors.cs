namespace SevenEndpoint.Console.Services;

/// <summary>
/// The 48 accent colours Windows offers in Settings → Personalisation → Colours,
/// in the same order the grid lays them out (9 per row). Values are the official
/// Win10/11 palette; light/dark shades are derived at apply time.
/// </summary>
public static class WindowsAccentColors
{
    public const int Columns = 9;

    public static IReadOnlyList<string> All { get; } = new[]
    {
        // Warm: yellows → reds
        "#FFB900", "#FF8C00", "#F7630C", "#CA5010", "#DA3B01",
        "#EF6950", "#D13438", "#FF4343", "#E74856",

        // Reds → roses → plums → the two classic blues
        "#E81123", "#EA005E", "#C30052", "#E3008C", "#BF0077",
        "#C239B3", "#9A0089", "#0078D7", "#0063B1",

        // Violets → cool blues → seafoam
        "#8E8CD8", "#6B69D6", "#8764B8", "#744DA9", "#B146C2",
        "#881798", "#0099BC", "#2D7D9A", "#00B7C3",

        // Teals → greens → neutral greys → steel blues
        "#038387", "#00B294", "#018574", "#00CC6A", "#10893E",
        "#7A7574", "#5D5A58", "#68768A", "#515C6B",

        // Muted moss → greens → greys → slate
        "#567C73", "#486860", "#498205", "#107C10", "#767676",
        "#4C4A48", "#69797E", "#4A5459", "#647C64",

        // Olive / camo tail
        "#525E54", "#847545", "#7E735F",
    };
}
