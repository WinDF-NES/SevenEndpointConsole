using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Controls;

public sealed partial class StatCard : UserControl
{
    // Icons are referenced by key (e.g. "IconShield"); the geometry is resolved in code
    // because WinUI has no string -> Geometry converter for arbitrary DP assignments.
    public static readonly DependencyProperty IconKeyProperty = DependencyProperty.Register(
        nameof(IconKey), typeof(string), typeof(StatCard), new PropertyMetadata(string.Empty, OnIconChanged));

    public static readonly DependencyProperty IconStrokeProperty = DependencyProperty.Register(
        nameof(IconStroke), typeof(Brush), typeof(StatCard),
        new PropertyMetadata(null, OnIconStrokeChanged));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(StatCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(StatCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ValueBrushProperty = DependencyProperty.Register(
        nameof(ValueBrush), typeof(Brush), typeof(StatCard), new PropertyMetadata(null));

    public StatCard()
    {
        // Do NOT set DataContext = this: callers bind Label/Value against the
        // page view-model, and the template reaches back via ElementName instead.
        InitializeComponent();
        Refresh();
        // The brush is normally assigned by the parent's XAML after construction,
        // and can land before the template has built the chip - Re-run on Loaded
        // so the tint is never left behind.
        Loaded += (s, e) => Refresh();
    }

    private void Refresh()
    {
        ApplyIcon(IconKey);
        ApplyChipTint();
    }

    private static void OnIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StatCard card)
        {
            card.ApplyIcon(e.NewValue as string);
        }
    }

    private static void OnIconStrokeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StatCard card)
        {
            // The glyph is drawn with the same brush, so it is rebuilt alongside.
            card.Refresh();
        }
    }

    // The chip behind the glyph is a tint of the glyph colour rather than a
    // shared grey: a green shield on a grey square reads as "icon + decoration",
    // while a green shield on pale green reads as one unit. Derived in code so
    // the tint cannot drift away from whatever brush the caller picked.
    private void ApplyChipTint()
    {
        // Absent while the template is still being built.
        if (IconChip is null)
        {
            return;
        }

        // 0x1C is ~11%: enough to separate the chip from the card, not enough
        // to turn it into a second coloured block competing with the value.
        // A non-solid brush has no single colour to tint, so it stays clear.
        IconChip.Background = IconStroke is SolidColorBrush scb
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x1C, scb.Color.R, scb.Color.G, scb.Color.B))
            : null;
    }

    private void ApplyIcon(string? key)
    {
        try
        {
            IconHost.Content = string.IsNullOrEmpty(key) ? null : Icons.Create(key, IconStroke, 18);
        }
        catch (Exception ex)
        {
            // an icon must never take the whole page down
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "se_crash.txt"),
                    $"===== APPLYICON({key}) =====\n{ex}\n\n");
            }
            catch
            {
            }
        }
    }

    public string IconKey
    {
        get => (string)GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    public Brush? IconStroke
    {
        get => (Brush?)GetValue(IconStrokeProperty);
        set => SetValue(IconStrokeProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Brush? ValueBrush
    {
        get => (Brush?)GetValue(ValueBrushProperty);
        set => SetValue(ValueBrushProperty, value);
    }
}
