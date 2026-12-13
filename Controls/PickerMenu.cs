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
    // Native WinUI single-line item density: 32px with a 14px Body glyph. The
    // old 34px/13px pairing read as a loose web list next to Settings' menus.
    private const double RowHeight = 32;

    private readonly Button _button;
    private readonly TextBlock _label;
    private readonly Popup _popup;
    private readonly Border _shadowCatcher;
    private readonly Border _card;
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _rows;

    // One accent pill per row, kept alongside the rows so SetIndex can flip the
    // selection without rebuilding the list (acrylic surface stays stable).
    private readonly List<Border> _pills = new();

    private IReadOnlyList<string> _items = Array.Empty<string>();
    private int _index;
    private Action<int>? _onPicked;

    public PickerMenu()
    {
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Center;

        _label = new TextBlock
        {
            // Body (14px) on the platform face — the ramp step a native
            // ComboBoxItem uses. No hand-picked fractional size.
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Palette.DynamicBrush("Text"),
        };

        // E70D is the system chevron-down glyph, the same one the ComboBox
        // template uses, so the row still reads as a drop-down.
        var chevron = new FontIcon
        {
            Glyph = "\uE70D",
            FontSize = 12,
            Margin = new Thickness(8, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Palette.DynamicBrush("Muted"),
        };

        var inner = new Grid
        {
            Padding = new Thickness(12, 5, 10, 5),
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

        // Mirrors the stock ComboBox: ControlCornerRadius (4), neutral card
        // fill and a hairline stroke; the platform Button style keeps the
        // pointer-over / pressed / focus / disabled states native.
        _button = new Button
        {
            Content = inner,
            Padding = new Thickness(0),
            MinWidth = 250,
            MinHeight = 32,
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(4),
            Background = Palette.DynamicBrush("Panel"),
            BorderBrush = Palette.DynamicBrush("Border"),
            BorderThickness = new Thickness(1),
        };
        _button.Click += (s, e) => Open();

        _pills.Clear();
        _rows = new StackPanel { Spacing = 0 };
        _scroll = new ScrollViewer
        {
            Content = _rows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = MaxVisibleRows * RowHeight + 8,
        };

        // OverlayCornerRadius (8) — the radius every WinUI flyout surface uses,
        // matching detail cards and dialogs. Fill is a real in-app Acrylic from
        // ShellMaterial (governed by the saved window material, the OS
        // transparency switch and light/dark), so the menu blurs whatever is
        // behind it and keeps a native hierarchy over any backdrop — instead of
        // the flat opaque PanelSolid slab it used before.
        _card = new Border
        {
            Child = _scroll,
            MinWidth = 250,
            Padding = new Thickness(4),
            Style = (Style)Application.Current.Resources["FlyoutBorderStyle"],
            RequestedTheme = ShellTheme.Resolve(AppSettings.Theme),
            Background = ShellMaterial.CreateSurfaceBrush(),
            BorderBrush = Palette.DynamicBrush("Border"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            // Fluent flyout elevation (Z=32). Shadow needs a receiver that is
            // NOT an ancestor of the caster, so the card casts onto an invisible
            // sibling sheet — the same pattern the detail card uses.
            Translation = new System.Numerics.Vector3(0, 0, 32),
        };
        _shadowCatcher = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
            IsHitTestVisible = false,
        };
        var shadow = new ThemeShadow();
        shadow.Receivers.Add(_shadowCatcher);
        _card.Shadow = shadow;
        var host = new Grid();
        host.Children.Add(_shadowCatcher);
        host.Children.Add(_card);

        _popup = new Popup
        {
            Child = host,
            // Constrained to the XAML root on purpose. An unconstrained popup
            // is hosted in its OWN top-level window / XAML island: there is
            // nothing behind the card in that visual tree for an in-app
            // AcrylicBrush to blur, so every material (Mica / Acrylic / solid)
            // collapsed to the same flat fallback colour. Keeping it in the
            // shell's XAML root lets the acrylic blur the page + window Mica
            // behind the rows, so the chosen material is actually visible.
            ShouldConstrainToRootBounds = true,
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
            // own XAML root and does not inherit RootGrid.RequestedTheme. Rebuild
            // the surface brush too, so a material/theme change since last open
            // (Settings ▸ appearance) is reflected immediately.
            _card.RequestedTheme = ShellTheme.Resolve(AppSettings.Theme);
            _card.Background = ShellMaterial.CreateSurfaceBrush();
            _card.BorderBrush = Palette.DynamicBrush("Border");
            RefreshSelection();
            ScrollToSelected();
            // The Fluent drop-down entrance: 96%→100% scale anchored on the
            // top edge plus a fade, on the render thread. Deferred one tick so
            // the card has laid out — scaling at centre point 0 makes it jump.
            DispatcherQueue.GetForCurrentThread()?.TryEnqueue(() =>
                Comp.PopIn(_card, 180));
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
        RefreshSelection();
    }

    /// <summary>
    /// Re-colours the selected row in place — a subtle neutral fill plus the
    /// 3px accent pill, the same grammar the native ComboBoxItem uses. Never a
    /// solid green band. Toggling in place instead of rebuilding keeps the
    /// ScrollViewer and the acrylic surface stable.
    /// </summary>
    private void RefreshSelection()
    {
        for (int i = 0; i < _rows.Children.Count; i++)
        {
            var selected = i == _index;
            if (_rows.Children[i] is Button row)
                row.Background = selected
                    ? Palette.DynamicBrush("MenuSelected")
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            if (i < _pills.Count)
                _pills[i].Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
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
        _pills.Clear();

        for (int i = 0; i < _items.Count; i++)
        {
            var index = i;
            var selected = index == _index;

            // The 3px accent pill on the left — the bar the native ComboBox
            // template draws for its selected item. Accent follows the theme.
            var pill = new Border
            {
                Width = 3,
                Height = 16,
                CornerRadius = new CornerRadius(1.5),
                Background = Palette.DynamicBrush("Accent"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Visibility = selected ? Visibility.Visible : Visibility.Collapsed,
            };

            var text = new TextBlock
            {
                Text = _items[i],
                FontSize = 14,
                Foreground = Palette.DynamicBrush("Text"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(10, 0, 0, 0),
            };

            var content = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                },
            };
            content.Children.Add(pill);
            Grid.SetColumn(pill, 0);
            content.Children.Add(text);
            Grid.SetColumn(text, 1);

            var row = new Button
            {
                Content = content,
                Height = RowHeight,
                Padding = new Thickness(7, 0, 7, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(4),
                Background = selected
                    ? Palette.DynamicBrush("MenuSelected")
                    : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
            };

            row.Click += (s, e) =>
            {
                _popup.IsOpen = false;
                SetIndex(index);
                _onPicked?.Invoke(index);
            };

            _rows.Children.Add(row);
            _pills.Add(pill);
        }
    }
}
