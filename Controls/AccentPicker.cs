using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Controls;

/// <summary>
/// The Windows Settings-style accent chooser: a "follow Windows" toggle, the
/// brand swatch followed by the 48 official swatches in a 9-column grid (tick
/// on the active tile) plus a "Custom…" button that opens a ContentDialog with
/// a full ColorPicker. Owns
/// selection state and repaints itself in place, so the same builder is used by
/// the settings page and the OOBE flow. The accent brushes themselves repaint
/// live (they are recoloured in place by AccentPalette), so hosts only need
/// <paramref name="applied"/> if they want an extra reaction.
/// </summary>
public static class AccentPicker
{
    private static string T(string key) => Localization.T(key);

    /// <param name="xamlRoot">Hosts the custom-colour ContentDialog.</param>
    /// <param name="applied">Raised after the accent changed (hosts may rebuild).</param>
    /// <param name="beforeApply">
    /// Raised before the picked colour is written. Hosts that own a competing
    /// colour source (the developer rainbow) shut it down here: doing it
    /// afterwards let their own paint path land on top of the pick and put the
    /// old colour straight back, which reads as "the swatches stopped working".
    /// </param>
    public static FrameworkElement Build(
        Microsoft.UI.Xaml.XamlRoot xamlRoot, Action? applied, Action? beforeApply = null)
    {
        var stack = new StackPanel { Spacing = 10 };

        // ---- follow-system row ----
        // Windows Settings pairs its swatch grid with a toggle that hands the
        // choice to the OS. Same shape: on = the accent tracks the Windows
        // colour (live, through ColorValuesChanged), off = the swatches below
        // own it again. Declared before Apply so the manual-pick path can flip
        // it off; the Toggled handler is wired once the grid exists.
        var followToggle = new ToggleSwitch
        {
            IsOn = AppSettings.AccentFollowSystem,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(followToggle, T("Set_AccentFollowSystem"));
        AutomationProperties.SetAutomationId(followToggle, "AccentFollowSystem");

        var followLabel = new TextBlock
        {
            Text = T("Set_AccentFollowSystem"),
            FontSize = 12.5,
            Foreground = Palette.Brush("Text"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var followRow = new Grid();
        followRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        followRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(followLabel, 0);
        Grid.SetColumn(followToggle, 1);
        followRow.Children.Add(followLabel);
        followRow.Children.Add(followToggle);

        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        var swatches = new List<(Border Ring, Border Wedge, FontIcon Tick, string Hex)>();

        // header strip: chip + hex + the custom button, all packed to the left so
        // the control keeps its own width instead of stretching across the card
        var head = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var currentChip = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            BorderBrush = Palette.Brush("Border"),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var currentHex = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Foreground = Palette.Brush("Muted"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        Grid.SetColumn(currentChip, 0);
        Grid.SetColumn(currentHex, 1);
        head.Children.Add(currentChip);
        head.Children.Add(currentHex);

        void Apply(string hex)
        {
            // Order matters: silence whatever else paints the accent first, so
            // this pick is the last word on the brushes and on the stored value.
            beforeApply?.Invoke();
            // A manual pick ends system-following. Flipping the toggle first
            // runs its off branch, which repaints from the stored swatch; the
            // pick below paints over that, so the picked colour wins.
            if (AppSettings.AccentFollowSystem)
            {
                AppSettings.SetAccentFollowSystem(false);
                followToggle.IsOn = false;
            }
            App.DevLog($"accent pick {hex} (rainbow now {(AppSettings.AccentRainbow ? "on" : "off")})");
            AppSettings.SetAccent(hex);
            AccentPalette.Apply(hex, animate: true);
            RefreshSelection(swatches);
            RefreshCurrent(currentChip, currentHex);
            applied?.Invoke();
        }

        for (int c = 0; c < WindowsAccentColors.Columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        // The brand green (logo colour) leads the grid: it is the product default
        // but not one of the 48 Windows swatches, so without its own tile the
        // chooser would open with nothing ticked.
        var colors = new List<string> { AccentPalette.Brand };
        foreach (var hex in WindowsAccentColors.All)
        {
            if (!hex.Equals(AccentPalette.Brand, StringComparison.OrdinalIgnoreCase)) colors.Add(hex);
        }

        // The notch has to contrast with the swatch, not with the page: dark
        // mode gets a light wedge with a dark tick, light mode the reverse.
        // Palette "Text" already falls the right way, so the tick is derived
        // from its luminance ("Panel" is translucent and unusable here).
        var notchWedge = Palette.Brush("Text");
        var textColour = (Palette.Brush("Text") as SolidColorBrush)?.Color ?? Microsoft.UI.Colors.Black;
        var textLum = (0.2126 * textColour.R + 0.7152 * textColour.G + 0.0722 * textColour.B) / 255.0;
        var notchTick = new SolidColorBrush(textLum > 0.5
            ? Windows.UI.Color.FromArgb(255, 34, 34, 34)
            : Windows.UI.Color.FromArgb(255, 252, 252, 252));

        for (int i = 0; i < colors.Count; i++)
        {
            var hex = colors[i];
            var colour = AccentPalette.Parse(hex);

            // Tile = rounded square made of three stacked layers: an invisible
            // hover ring, the colour fill, and a corner notch that carries the
            // tick when selected. The notch hangs off the fill Border, which
            // clips it to the rounded silhouette.
            var tile = new Grid
            {
                Width = 34,
                Height = 34,
                Margin = new Thickness(0, 0, 8, 8),
                Tag = hex,
            };
            // 49 unlabelled "custom" tiles is what the picker used to expose to
            // Narrator and to the UI tests; the hex is the only sensible name.
            var label = $"#{hex.TrimStart('#').ToUpperInvariant()}";
            AutomationProperties.SetName(tile, label);
            AutomationProperties.SetAutomationId(tile, $"AccentTile_{label.TrimStart('#')}");

            var ring = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(2),
                BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };

            var fill = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(colour),
            };

            // notch: square against the tile's outer top-right corner so the
            // fill's rounded clip trims it, rounded only on the inner corner so
            // it reads as a bite taken out of the swatch
            var wedge = new Border
            {
                Width = 15,
                Height = 15,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(0, 0, 0, 8),
                Background = notchWedge,
                Visibility = Visibility.Collapsed,
                Child = new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 9,
                    // the glyph's ink sits low-left in its em box; nudge it
                    // toward the solid part of the notch
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(3, 0, 0, 2),
                    Foreground = notchTick,
                },
            };

            // the fill Border is the clip host: Border trims its child to the
            // CornerRadius, which keeps the notch inside the tile silhouette
            var fillHost = new Grid();

            // centred tick: the corner notch alone is too quiet at 34 px, so the
            // active tile also carries a check glyph in its middle, coloured by
            // the swatch's own luminance (dark swatch → light tick, and back)
            var swatchLum = (0.2126 * colour.R + 0.7152 * colour.G + 0.0722 * colour.B) / 255.0;
            var tick = new FontIcon
            {
                Glyph = "\uE73E",
                FontSize = 15,
                Foreground = new SolidColorBrush(swatchLum > 0.55
                    ? Windows.UI.Color.FromArgb(235, 26, 26, 26)
                    : Windows.UI.Color.FromArgb(240, 250, 250, 250)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 1),
                Visibility = Visibility.Collapsed,
            };
            fillHost.Children.Add(tick);
            fillHost.Children.Add(wedge);
            fill.Child = fillHost;

            tile.Children.Add(ring);
            tile.Children.Add(fill);

            ToolTipService.SetToolTip(tile, new ToolTip
            {
                Content = label,
                Style = null,
            });

            bool selected() => hex.Equals(
                AccentPalette.Normalize(AppSettings.Accent), StringComparison.OrdinalIgnoreCase);

            // unselected tiles get a quiet ring on hover so the grid feels
            // interactive; the notch, tick and outline are reserved for the
            // active one
            tile.PointerEntered += (s, e) =>
            {
                if (!selected()) ring.BorderBrush = Palette.Brush("Border");
            };
            tile.PointerExited += (s, e) =>
            {
                if (!selected()) ring.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            };

            tile.Tapped += (s, e) => Apply(hex);

            Grid.SetColumn(tile, i % WindowsAccentColors.Columns);
            Grid.SetRow(tile, i / WindowsAccentColors.Columns);
            grid.Children.Add(tile);
            swatches.Add((ring, wedge, tick, hex));
        }

        for (int r = 0; r < (colors.Count + WindowsAccentColors.Columns - 1) / WindowsAccentColors.Columns; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        RefreshSelection(swatches);
        RefreshCurrent(currentChip, currentHex);

        var custom = new Button
        {
            Content = T("Set_AccentCustom"),
            FontSize = 12.5,
            Padding = new Thickness(12, 5, 12, 7),
            Background = Palette.Brush("Panel"),
            BorderBrush = Palette.Brush("Border"),
            BorderThickness = new Thickness(1),
            Foreground = Palette.Brush("Text"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
        };
        custom.Click += async (s, e) =>
        {
            var picker = new ColorPicker
            {
                IsAlphaEnabled = false,
                IsColorChannelTextInputVisible = true,
                IsHexInputVisible = true,
                IsColorSliderVisible = true,
                ColorSpectrumShape = ColorSpectrumShape.Ring,
                Color = AccentPalette.Parse(AppSettings.Accent),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };

            var dialog = new ContentDialog
            {
                Title = T("Set_AccentCustomTitle"),
                Content = picker,
                PrimaryButtonText = T("Action_OK"),
                CloseButtonText = T("Action_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = xamlRoot,
            };
            ShellTheme.ApplyTo(dialog);
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                var c = picker.Color;
                Apply($"#{c.R:X2}{c.G:X2}{c.B:X2}");
            }
        };
        Grid.SetColumn(custom, 3);
        head.Children.Add(custom);
        stack.Children.Add(head);
        stack.Children.Add(grid);

        // Wired last so the closures can see the grid, the custom button and
        // the swatch list; the row itself goes in first, above the header.
        followToggle.Toggled += (s, e) =>
        {
            App.DevLog($"accent follow system={followToggle.IsOn}");
            AppSettings.SetAccentFollowSystem(followToggle.IsOn);
            if (followToggle.IsOn)
            {
                // A live colour source wins: the developer wheel ends first
                // (beforeApply also flips its settings-page switch), then
                // Windows paints the shared brushes.
                beforeApply?.Invoke();
                SystemAccent.Apply(animate: true);
            }
            else
            {
                // Hand the user's swatch back.
                AccentPalette.Apply(AppSettings.Accent, animate: true);
            }
            // While following, the grid cannot decide the colour: dim and park
            // it. Grid has no IsEnabled (that lives on Control), so the disabled
            // read comes from opacity plus hit-testing off.
            grid.Opacity = followToggle.IsOn ? 0.4 : 1.0;
            grid.IsHitTestVisible = !followToggle.IsOn;
            custom.IsEnabled = !followToggle.IsOn;
            RefreshSelection(swatches);
            RefreshCurrent(currentChip, currentHex);
        };
        stack.Children.Insert(0, followRow);
        grid.Opacity = AppSettings.AccentFollowSystem ? 0.4 : 1.0;
        grid.IsHitTestVisible = !AppSettings.AccentFollowSystem;
        custom.IsEnabled = !AppSettings.AccentFollowSystem;

        return stack;
    }

    private static void RefreshCurrent(Border chip, TextBlock hexText)
    {
        // While following the system the chip reads the live Windows colour —
        // through the shared Accent brush, so it rides the accent fade too.
        // AppSettings.Accent stays parked as the manual choice for when
        // following turns off.
        var current = AppSettings.AccentFollowSystem
            ? SystemAccent.CurrentHex()
            : AccentPalette.Normalize(AppSettings.Accent);
        chip.Background = Palette.Brush("Accent");
        hexText.Text = $"#{current.TrimStart('#').ToUpperInvariant()}";
    }

    private static void RefreshSelection(List<(Border Ring, Border Wedge, FontIcon Tick, string Hex)> swatches)
    {
        // While following the system no swatch is ticked: none of them decided
        // the colour. A null current compares equal to nothing.
        var current = AppSettings.AccentFollowSystem
            ? null
            : AccentPalette.Normalize(AppSettings.Accent);

        // selection outline: the theme text colour at ~55 % alpha, so the ring
        // reads against both the swatch fill and the page in dark and light
        var tc = (Palette.Brush("Text") as SolidColorBrush)?.Color ?? Microsoft.UI.Colors.Black;
        var outline = new SolidColorBrush(Windows.UI.Color.FromArgb(140, tc.R, tc.G, tc.B));

        foreach (var (ring, wedge, tick, hex) in swatches)
        {
            var selected = hex.Equals(current, StringComparison.OrdinalIgnoreCase);

            // the active tile shows the clipped corner wedge, a centred check
            // glyph and a soft outline (Windows 11 settings style); hover
            // handlers only ever touch unselected tiles, so the outline set
            // here is safe from being overwritten
            wedge.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            tick.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            ring.BorderBrush = selected ? outline : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }
}
