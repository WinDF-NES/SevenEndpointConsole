using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Dispatching;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Controls;

/// <summary>
/// A settings drop-down built from a button plus a popup the host positions
/// itself, instead of <see cref="ComboBox"/>.
/// <para>
/// Why: the shell's ComboBox drop-downs open the wrong way. Measured on this
/// machine, a ComboBox at y=268..308 opened its list at y=34..528 — the list
/// is bottom-aligned to the box, so it floats over the rows above and swallows
/// the box it belongs to, and when it does not fit it gets clamped to the top
/// of the window and clipped (the last three languages needed scrolling).
/// The internal popup is constrained to the XAML root bounds, and whatever it
/// measures there leaves it no room below, so it always flips up. That rect is
/// not reachable from XAML.
/// </para>
/// <para>
/// This host asks for a popup that is not constrained to the root bounds, so
/// the drop-down lands under the button and only flips when the display really
/// runs out of space.
/// </para>
/// </summary>
public sealed class PickerMenu : Grid
{
    private const int MaxVisibleRows = 12;
    private const double RowHeight = 34;

    private readonly Button _button;
    private readonly TextBlock _label;
    private readonly Popup _popup;
    private readonly Border _card;
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _rows;

    private IReadOnlyList<string> _items = Array.Empty<string>();
    private int _index;
    private Action<int>? _onPicked;

    public PickerMenu()
    {
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Center;

        _label = new TextBlock
        {
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Palette.DynamicBrush("Text"),
        };

        // E70D is the system chevron-down glyph, the same one the ComboBox
        // template uses, so the row still reads as a drop-down.
        var chevron = new FontIcon
        {
            Glyph = "\uE70D",
            FontSize = 11,
            Margin = new Thickness(8, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Palette.DynamicBrush("Muted"),
        };

        var inner = new Grid
        {
            Padding = new Thickness(10, 5, 6, 5),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        inner.Children.Add(_label);
        Grid.SetColumn(_label, 0);
        inner.Children.Add(chevron);
        Grid.SetColumn(chevron, 1);

        _button = new Button
        {
            Content = inner,
            Padding = new Thickness(0),
            MinWidth = 250,
            MinHeight = 32,
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(4),
            Background = Palette.DynamicBrush("Panel"),
            BorderBrush = Palette.DynamicBrush("Border"),
            BorderThickness = new Thickness(1),
        };
        _button.Click += (s, e) => Open();

        _rows = new StackPanel { Spacing = 0 };
        _scroll = new ScrollViewer
        {
            Content = _rows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = MaxVisibleRows * RowHeight + 8,
        };

        _card = new Border
        {
            Child = _scroll,
            MinWidth = 250,
            Padding = new Thickness(4),
            // Opaque, via FlyoutBorderStyle. CardBackgroundFillColorDefaultBrush
            // is ~5% white in dark theme and ~70% in light: fine for a card over
            // the page, but this popup is unconstrained and therefore lives in its
            // own top-level window with nothing behind it, so the drop-down came
            // out see-through with the settings page showing through the rows.
            Style = (Style)Application.Current.Resources["FlyoutBorderStyle"],
            RequestedTheme = ShellTheme.Resolve(AppSettings.Theme),
            Background = Palette.DynamicBrush("PanelSolid"),
            BorderBrush = Palette.DynamicBrush("Border"),
            BorderThickness = new Thickness(1),
        };

        _popup = new Popup
        {
            Child = _card,
            // The whole point: an unconstrained popup is measured against the
            // display, not against the XAML root, so it stops flipping upward.
            ShouldConstrainToRootBounds = false,
            PlacementTarget = _button,
            DesiredPlacement = PopupPlacementMode.Bottom,
            IsLightDismissEnabled = true,
            HorizontalOffset = 0,
            VerticalOffset = 2,
        };
        _popup.Closed += (s, e) => _button.IsEnabled = true;
        // The language picker offers every display language Windows has, so the
        // current choice can be a hundred rows down: opening at the top would
        // hide it and read as "the list reset".
        _popup.Opened += (s, e) =>
        {
            // Re-assert the shell theme: an unconstrained popup lives in its
            // own XAML root and does not inherit RootGrid.RequestedTheme.
            _card.RequestedTheme = ShellTheme.Resolve(AppSettings.Theme);
            _card.Background = Palette.DynamicBrush("PanelSolid");
            _card.BorderBrush = Palette.DynamicBrush("Border");
            ScrollToSelected();
            // Scale-in before the popup has laid out makes the card jump
            // ("twitch"): its centre point is still 0 and the first frame is
            // measured at the wrong size. Plain fade, started after layout.
            DispatcherQueue.GetForCurrentThread()?.TryEnqueue(() =>
                Comp.Fade(_card, 0, 1, 140));
        };

        Children.Add(_button);
        Children.Add(_popup);
    }

    /// <summary>
    /// Accessible name of the drop-down button. The row label lives in a sibling
    /// TextBlock, so without this UI automation (and a screen reader) only sees
    /// an anonymous button.
    /// </summary>
    public string AccessibleName
    {
        set => AutomationProperties.SetName(_button, value);
    }

    /// <summary>
    /// Stable automation id for the drop-down button. The automation *name* is
    /// the row label, which is translated — anything keying off it (a UI test,
    /// a screen-reader macro) breaks the moment the language changes.
    /// </summary>
    public string AutomationId
    {
        set => AutomationProperties.SetAutomationId(_button, value);
    }

    /// <summary>
    /// How wide the closed button is. 250 is the settings-page default, where the
    /// picker sits on the right of a full-width card; a dialog row holding a
    /// three-letter value does not need that much room.
    /// </summary>
    public double PickerWidth
    {
        get => _button.MinWidth;
        set
        {
            _button.MinWidth = value;
            _card.MinWidth = value;
        }
    }

    /// <summary>
    /// Greys the drop-down out. A <see cref="Grid"/> has no IsEnabled of its own —
    /// the button inside it is the only interactive part.
    /// </summary>
    public bool IsEnabled
    {
        get => _button.IsEnabled;
        set
        {
            _button.IsEnabled = value;
            _label.Opacity = value ? 1 : 0.45;
        }
    }

    /// <summary>
    /// Stretches the closed button across the whole row. The settings page wants
    /// it hugging the right edge (label, value), while a row where the picker is
    /// the only control — the USB drive on the verification card — reads better
    /// as a full-width field sitting on the same two edges as the password box.
    /// <para>
    /// The grid itself has to stretch too: it is right-aligned by default, so
    /// stretching only the button left a 200 px field floating at the right edge
    /// while the status line and the check button under it started at the left.
    /// </para>
    /// </summary>
    public bool FillWidth
    {
        set
        {
            HorizontalAlignment = value ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            _button.HorizontalAlignment = value ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        }
    }

    /// <summary>
    /// Shown instead of an item when the list is empty or nothing is selected.
    /// An empty button looks broken; "no drive found" is an answer.
    /// </summary>
    public string Placeholder { get; set; } = "";

    /// <summary>Fills the picker, selects <paramref name="selected"/> and wires the callback.</summary>
    public void SetItems(IReadOnlyList<string> items, int selected, Action<int> onPicked)
    {
        _items = items;
        _onPicked = onPicked;
        BuildRows();
        SetIndex(selected);
    }

    /// <summary>Moves the selection without firing <see cref="_onPicked"/>.</summary>
    public void SetIndex(int index)
    {
        _index = index;
        _label.Text = index >= 0 && index < _items.Count ? _items[index] : Placeholder;
        // Recolour in place. Rebuilding the row tree on every SetIndex resets
        // the ScrollViewer and makes the drop-down visibly twitch.
        for (int i = 0; i < _rows.Children.Count; i++)
        {
            if (_rows.Children[i] is Button row)
                row.Background = i == index
                    ? Palette.DynamicBrush("AccentSoft")
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    private void Open()
    {
        if (_items.Count == 0)
        {
            return;
        }

        _popup.XamlRoot = XamlRoot;
        _popup.IsOpen = true;
    }

    /// <summary>
    /// Scrolls the open list so the current choice is on screen. Queued off
    /// <see cref="Popup.Opened"/> because before the popup lays out the
    /// ScrollViewer has no viewport and every scroll request is clamped to 0;
    /// rows are a fixed height, so the offset is just arithmetic.
    /// </summary>
    private void ScrollToSelected()
    {
        if (_index < 0 || _index >= _items.Count) return;
        _scroll.UpdateLayout();
        // One row of context above the selection: landing it flush against the
        // top edge reads as "this is the first item", which it usually is not.
        var target = Math.Max(0.0, (_index - 1) * RowHeight);
        _scroll.ChangeView(null, target, null, disableAnimation: true);
    }

    private void BuildRows()
    {
        _rows.Children.Clear();

        for (int i = 0; i < _items.Count; i++)
        {
            var index = i;
            var text = new TextBlock
            {
                Text = _items[i],
                FontSize = 13,
                Foreground = Palette.DynamicBrush("Text"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };

            var row = new Button
            {
                Content = text,
                Height = RowHeight,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
            };

            // Marked row: the accent bar + tinted fill the ComboBox template
            // draws for its SelectedIndex. Theme resource, not a hard-coded
            // grey slab that turns into a white block in light mode.
            if (index == _index)
                row.Background = Palette.DynamicBrush("AccentSoft");

            row.Click += (s, e) =>
            {
                _popup.IsOpen = false;
                SetIndex(index);
                _onPicked?.Invoke(index);
            };

            _rows.Children.Add(row);
        }
    }
}
