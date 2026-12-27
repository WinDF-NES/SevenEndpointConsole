using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SevenEndpoint.Console.Services;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// The gate a restricted region has to pass before the console can be used.
/// </summary>
/// <remarks>
/// Kept out of the first-run flow itself: the flow is already a large state
/// machine, and this is a modal decision with its own rules (the continue button
/// stays dead until the acknowledgement is ticked) that would otherwise be
/// scattered across step transitions.
/// <para>
/// "Exit" is a real button rather than a side effect of the close box, because
/// dismissing a warning and choosing to quit are very different things to have
/// happen by accident. Escape still counts as quitting: failing closed is the
/// only safe default when the answer is ambiguous.
/// </para>
/// </remarks>
public static class RegionGate
{
    /// <summary>
    /// Shows the warning. Returns true only when the user ticked the
    /// acknowledgement and chose to continue; false means the app must exit.
    /// </summary>
    public static async Task<bool> ShowAsync(XamlRoot root, string regionId)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = Localization.T("Region_BlockedTitle"),
            CloseButtonText = null,
            PrimaryButtonText = Localization.T("Region_Continue"),
            SecondaryButtonText = Localization.T("Region_Exit"),
            // Nothing may dismiss this by reflex. The only way past it is an
            // explicit tick, so the box cannot be closed with Escape either.
            IsPrimaryButtonEnabled = false,
            DefaultButton = ContentDialogButton.Secondary,
        };
        ShellTheme.ApplyTo(dialog);
        // The dialog is hosted on the popup layer, not under the shell's root
        // grid, so it would otherwise follow the OS and come up dark over a
        // light console.
        ShellTheme.ApplyTo(dialog);

        var body = new StackPanel { Spacing = 10 };

        var regionName = Regions.DisplayName(regionId);
        var template = Localization.T("Region_BlockedBody");
        body.Children.Add(new TextBlock
        {
            // The region name is spliced in rather than appended, because in
            // several languages it belongs mid-sentence, not at the end.
            Text = template.Replace("{0}", regionName),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13.5,
        });

        var caps = RegionPolicy.DisabledFor(regionId);
        if (caps.Length > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = Localization.T("Region_BlockedCaps"),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12.5,
                Margin = new Thickness(0, 6, 0, 0),
            });

            foreach (var cap in caps)
            {
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Margin = new Thickness(4, 2, 0, 0),
                };
                row.Children.Add(new TextBlock
                {
                    Text = "•",
                    FontSize = 12.5,
                });
                row.Children.Add(new TextBlock
                {
                    Text = Localization.T(RegionPolicy.NameKey(cap)),
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                });
                body.Children.Add(row);
            }
        }

        var tick = new CheckBox
        {
            Margin = new Thickness(0, 12, 0, 0),
            // Wrapped and full width: the sentence is long, and a clipped
            // acknowledgement is worth nothing.
            // The left 8 is the tick-to-sentence gap. It is not decoration: the
            // default style carries it in Padding, and the template binds the
            // content presenter's Margin to Padding, so overriding Padding to
            // fix the vertical offset silently glues the sentence to the tick
            // box. Whatever else changes here, the left inset has to stay.
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 0, 0, 1),
            Content = new TextBlock
            {
                Text = Localization.T("Region_AcceptRisk"),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12.5,
            },
        };
        body.Children.Add(tick);

        var hint = new TextBlock
        {
            Text = Localization.T("Region_NeedTick"),
            FontSize = 11.5,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        };
        body.Children.Add(hint);

        tick.Checked += (s, e) =>
        {
            dialog.IsPrimaryButtonEnabled = true;
            hint.Visibility = Visibility.Collapsed;
        };
        tick.Unchecked += (s, e) =>
        {
            dialog.IsPrimaryButtonEnabled = false;
            hint.Visibility = Visibility.Visible;
        };

        dialog.Content = body;

        try
        {
            var result = await dialog.ShowAsync();
            // Primary is the only path that continues. Secondary (the exit
            // button) and None (Escape) both quit — no ambiguity is resolved in
            // favour of running the product where it is not offered.
            return result == ContentDialogResult.Primary;
        }
        catch
        {
            // A dialog that failed to open (no XamlRoot yet, second instance
            // racing) must not be read as consent.
            return false;
        }
    }
}
