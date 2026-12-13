using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Shapes;
using SevenEndpoint.Console.Controls;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// Out-of-box experience: a five-step welcome wizard rendered as a full-window
/// overlay on top of the shell (welcome → language → appearance → accent →
/// ready). Pure code-built, like the pages; re-builds the current step whenever
/// the language or theme changes so its own strings and brushes follow along.
/// The host owns visibility; <paramref name="finished"/> runs when the user
/// completes the last step.
/// </summary>
public sealed class OobeFlow : Grid
{
    private static string T(string key) => Localization.T(key);

    /// <summary>
    /// 0 hello + language, 1 country or region, 2 appearance, 3 accent,
    /// 4 protection, 5 all set.
    /// </summary>
    public const int StepCount = 6;

    /// <summary>The step that picks the country / region. It is the one step
    /// that can refuse to let the user through.</summary>
    private const int RegionStep = 1;

    private int _step;
    /// <summary>
    /// The region picked during this run of the wizard. The "next" gate reads
    /// this, never <see cref="AppSettings.Region"/>: a code left over from an
    /// earlier run would light the button while nothing on the page is selected,
    /// which reads as "the gate is decorative".
    /// </summary>
    private string? _regionChoice;
    private readonly Action _finished;
    private bool _transitioning;
    /// <summary>+1 moving forward, −1 moving back — picks the slide direction.</summary>
    private int _travel;
    /// <summary>
    /// Stage that holds the live page. Steps are swapped by laying the next page
    /// over the previous one and crossfading between them: a single container
    /// would have to be emptied before the next page exists, which leaves a
    /// visibly blank frame in the middle of the hand-off.
    /// </summary>
    private readonly Grid _stage = new()
    {
        MaxWidth = 620,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private StackPanel _host = NewPanel();
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Padding = new Thickness(0, 40, 0, 24),
    };
    private readonly StackPanel _dots = new()
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Spacing = 7,
    };
    private readonly Button _back = new();
    private readonly Button _next = new();
    private readonly Grid _bottomBar = new();

    /// <summary>
    /// Page container: horizontally centred, pinned to the top of the stage.
    /// The vertical centring is done by <see cref="CenterPage"/> through a top
    /// margin, because centring against the stage would make a short page sit
    /// inside whatever height its taller neighbour gave the stage — and jump as
    /// soon as that neighbour is removed.
    /// </summary>
    private static StackPanel NewPanel() => new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
    };

    /// <summary>
    /// Centres a page in the viewport (not in the stage). Call it once the page
    /// has been laid out; tall pages that need scrolling stay top-anchored.
    /// </summary>
    private void CenterPage(StackPanel page)
    {
        double top = Math.Max(0, (_scroll.ViewportHeight - page.ActualHeight) / 2);
        page.Margin = new Thickness(0, top, 0, 0);
    }

    public OobeFlow(Action finished)
    {
        _finished = finished;

        // No background of our own: the shell hides itself while the wizard is up,
        // so this overlay is transparent and the window's Mica shows through —
        // exactly the backdrop the rest of the app sits on.
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // centred column, like Windows' own OOBE pages
        _stage.Children.Add(_host);
        _scroll.Content = _stage;
        // The stage is the crossfade canvas: during a hand-off it holds BOTH
        // pages. Its height only ever acts as a floor (the viewport) so a page
        // never re-centres itself when its neighbour is removed, and the current
        // page is re-centred whenever the window changes size.
        _scroll.SizeChanged += (s, e) =>
        {
            _stage.MinHeight = _scroll.ViewportHeight;
            CenterPage(_host);
        };
        Children.Add(_scroll);

        BuildBottomBar();
        Grid.SetRow(_bottomBar, 1);
        Children.Add(_bottomBar);

        // theme flips re-capture brushes; language flips re-translate strings.
        // Both rebuild the current step in place, so they go through the short
        // crossfade bridge instead of popping the new copy onto the screen.
        ActualThemeChanged += (s, e) => TransitionInPlace();
        Localization.Changed += (s, e) => TransitionInPlace();
        Unloaded += (s, e) => DetachProtection();

        // The overlay itself fades in — it must never pop in over the shell.
        // Same rule as the page entrance: the composition animation owns frame
        // one; do not park the element at Opacity 0 first, or visibility would
        // depend on the completion timer instead of the render thread.
        Loaded += (s, e) => Comp.Fade(this, 0, 1, 280);

        RefreshChrome();
        FillStep();
    }

    // ============================ chrome ============================

    private void BuildBottomBar()
    {
        _bottomBar.Padding = new Thickness(40, 14, 40, 24);

        // Both actions share one height and sit on the same centre line — the back
        // button and the accent button come from different styles, so letting them
        // size themselves left the row visibly askew.
        _back.FontSize = 12.5;
        _back.Height = 32;
        _back.MinHeight = 0;
        _back.Padding = new Thickness(16, 0, 16, 0);
        _back.VerticalAlignment = VerticalAlignment.Center;
        _back.BorderThickness = new Thickness(1);
        _back.HorizontalAlignment = HorizontalAlignment.Left;
        _back.Click += (s, e) => { if (_step > 0) GoToStep(_step - 1); };

        _next.FontSize = 12.5;
        _next.Height = 32;
        _next.MinHeight = 0;
        _next.Padding = new Thickness(22, 0, 22, 0);
        _next.VerticalAlignment = VerticalAlignment.Center;
        _next.HorizontalAlignment = HorizontalAlignment.Right;
        // primary action = accent button, like Windows' own OOBE
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle) &&
            accentStyle is Style style)
        {
            _next.Style = style;
        }
        _next.Click += (s, e) => _ = AdvanceAsync();

        _bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _bottomBar.Children.Add(_back);
        _bottomBar.Children.Add(_dots);
        _bottomBar.Children.Add(_next);
        Grid.SetColumn(_dots, 1);
        Grid.SetColumn(_next, 2);
    }

    /// <summary>
    /// One step forward, or finish — except that leaving the region step can be
    /// refused. The gate is here rather than inside the region step so that
    /// "next" is the only place the flow can move, and so a blocked region
    /// cannot be walked around by going back and forward again.
    /// </summary>
    private async Task AdvanceAsync()
    {
        if (_transitioning) return;

        if (_step == RegionStep && RegionPolicy.CurrentBlocksUse && !AppSettings.RiskAccepted)
        {
            var allowed = await RegionGate.ShowAsync(XamlRoot, AppSettings.Region);
            if (!allowed)
            {
                // Nothing was accepted, so nothing is persisted. The process
                // simply ends: a console that must not run here does not get to
                // run here.
                App.DevLog("restricted region declined, exiting");
                Environment.Exit(0);
                return;
            }

            AppSettings.SetRiskAccepted(true);
        }

        if (_step < StepCount - 1)
        {
            GoToStep(_step + 1);
        }
        else
        {
            Finish();
        }
    }

    /// <summary>
    /// Whether the flow is allowed to move forward from the step on screen.
    /// </summary>
    /// <remarks>
    /// The region step cannot be left until somewhere is picked: every capability
    /// rule keys off that value, and "no region" would mean the console silently
    /// guessed one later. This is the single source of the rule because three
    /// places decide the next button's state — the chrome refresh and the two
    /// animation callbacks that hand the buttons back after a transition — and
    /// the callbacks used to set it enabled unconditionally, which quietly
    /// reopened the gate the chrome had just closed.
    /// </remarks>
    private bool CanAdvance()
        => !_transitioning
           && (_step != RegionStep || _regionChoice is not null);

    private void RefreshChrome()
    {
        // Brushes are captured when they are assigned, so every theme flip has to
        // re-apply them. The overlay itself stays transparent — Mica provides the
        // backdrop (see the constructor note).

        // The first screen is modelled on Apple's device-activation page: no back
        // link, no progress dots, and one wide pill button centred at the bottom.
        var welcome = _step == 0;

        // The closing screen hides the whole bar — its action is the round
        // arrow button under "all set" (see BuildReady).
        _bottomBar.Visibility = _step == StepCount - 1 ? Visibility.Collapsed : Visibility.Visible;

        _back.Content = T("Oobe_Back");
        _back.Background = Palette.Brush("Panel");
        _back.BorderBrush = Palette.Brush("Border");
        _back.Foreground = Palette.Brush("Text");
        _back.IsEnabled = _step > 0 && !_transitioning;
        _back.Visibility = welcome ? Visibility.Collapsed : Visibility.Visible;
        _dots.Visibility = welcome ? Visibility.Collapsed : Visibility.Visible;
        _next.IsEnabled = CanAdvance();

        // Column 1 is the star column: with the back button collapsed it spans the
        // whole bar, so a centred button lands on the window's centre line.
        Grid.SetColumn(_next, welcome ? 1 : 2);
        _next.HorizontalAlignment = welcome ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        _next.MinWidth = welcome ? 220 : 0;
        _next.Height = welcome ? 38 : 32;
        _next.CornerRadius = new CornerRadius(4);
        _next.FontSize = welcome ? 13.5 : 12.5;
        _next.Padding = welcome ? new Thickness(34, 0, 34, 0) : new Thickness(22, 0, 22, 0);
        _bottomBar.Padding = welcome ? new Thickness(40, 14, 40, 46) : new Thickness(40, 14, 40, 24);

        _next.Content = _step switch
        {
            0 => T("Oobe_GetStarted"),
            StepCount - 1 => T("Oobe_Finish"),
            _ => T("Oobe_Next"),
        };

        _dots.Children.Clear();
        for (int i = 0; i < StepCount; i++)
        {
            var active = i == _step;
            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = active ? Palette.Brush("Accent") : Palette.Brush("Muted"),
                Opacity = active ? 1 : 0.4,
            };

            if (active)
            {
                // the active dot pops in from small, centred on itself — it turns
                // a bare repaint of the indicator row into a tiny step-feedback
                var visual = ElementCompositionPreview.GetElementVisual(dot);
                visual.CenterPoint = new Vector3(4, 4, 0);
                visual.Scale = new Vector3(0.4f);
                Comp.ScaleIn(dot, 0.4f, 1f, 260,
                    new Vector2(0.2f, 0.8f), new Vector2(0.2f, 1f));
            }

            _dots.Children.Add(dot);
        }
    }

    // ============================ steps ============================

    /// <summary>Builds the current step's content into the live panel.</summary>
    private void FillStep()
    {
        // any previous step's subscriptions go first — the flag list only exists
        // while the protection step is on screen
        DetachProtection();

        if (_step == 0)
        {
            BuildWelcome();
        }
        else if (_step == StepCount - 1)
        {
            BuildReady();
        }
        else
        {
            _host.Children.Add(new TextBlock
            {
                Text = T(_step switch
                {
                    1 => "Oobe_RegionTitle",
                    2 => "Oobe_AppearanceTitle",
                    3 => "Oobe_AccentTitle",
                    _ => "Oobe_ProtectionTitle",
                }),
                FontSize = 24,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Palette.Brush("Text"),
                TextWrapping = TextWrapping.Wrap,
            });
            _host.Children.Add(new TextBlock
            {
                Text = T(_step switch
                {
                    1 => "Oobe_RegionDesc",
                    2 => "Oobe_AppearanceDesc",
                    3 => "Oobe_AccentDesc",
                    _ => "Oobe_ProtectionDesc",
                }),
                FontSize = 13,
                Foreground = Palette.Brush("Muted"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 21,
                Margin = new Thickness(0, 6, 0, 0),
            });

            var body = new StackPanel { Margin = new Thickness(0, 22, 0, 0) };
            switch (_step)
            {
                case 1: BuildRegion(body); break;
                case 2: BuildAppearance(body); break;
                case 3: body.Children.Add(AccentPicker.Build(XamlRoot, null)); break;
                case 4: BuildProtection(body); break;
            }
            _host.Children.Add(body);
        }
    }

    /// <summary>
    /// Puts a fresh, empty page panel on the stage and returns the one it
    /// replaces. The old panel stays visible until the crossfade removes it, so
    /// the two pages overlap instead of leaving a gap between them.
    /// </summary>
    private StackPanel SwapPanel()
    {
        var old = _host;
        var fresh = NewPanel();
        _host = fresh;
        _stage.Children.Add(fresh);
        return old;
    }

    /// <summary>
    /// Moves to another step: the next page is built on top of the current one
    /// immediately, then the two crossfade toward the travel direction. The
    /// bottom bar rides the same wave — it fades out with the old page (so the
    /// back button never pops in or out of existence, and the next button never
    /// teleports between centre and right) and fades back in with the new one.
    /// The buttons stay parked until the hand-off settles so a double click
    /// cannot tear the animation apart.
    /// </summary>
    private void GoToStep(int target)
    {
        if (target == _step || _transitioning) return;
        var forward = target > _step;
        _transitioning = true;
        _step = target;
        _travel = forward ? 1 : -1;

        RefreshChrome();
        Comp.Fade(_bottomBar, 1, 0, 100);

        var old = SwapPanel();
        FillStep();

        // The fresh panel has not been through a layout pass yet, so its
        // composition Offset still reads (0,0). An offset animation started now
        // would fly the page to the window's top-left corner and snap it back to
        // centre the moment the animation ends — exactly the "jumps to the next
        // page, back, then forward again" jitter. Layout also gives the page its
        // height, so it can be centred before the first animated frame.
        _host.UpdateLayout();
        CenterPage(_host);
        _host.UpdateLayout();

        // Carousel hand-off: the two pages never share the same spot, so nothing
        // ever ghosts. The travel is a good fraction of the viewport, not just a
        // nudge — a small offset still leaves both pages piled on the same text.
        double travel = Math.Max(_scroll.ViewportWidth * 0.62, 420);
        Comp.SlideFadeX(old, 1, 0, 0, forward ? -travel : travel, 300,
            new Vector2(0.4f, 0f), new Vector2(1f, 1f),
            () => _stage.Children.Remove(old));

        // the hello screen and the all-set screen settle in cinematically; the
        // preference pages ride the carousel
        if (_step == 0 || _step == StepCount - 1)
        {
            // scale around the page's centre — the default (0,0) pivot makes the
            // content drift diagonally while it settles
            var visual = ElementCompositionPreview.GetElementVisual(_host);
            visual.CenterPoint = new Vector3(
                (float)(_host.ActualWidth / 2), (float)(_host.ActualHeight / 2), 0);
            Comp.SlideFadeX(_host, 0, 1, forward ? travel * 0.5 : -travel * 0.5, 0, 380,
                new Vector2(0.2f, 0.7f), new Vector2(0.3f, 1f), Settle);
            Comp.ScaleIn(_host, 0.97f, 1f, 460,
                new Vector2(0.1f, 0.8f), new Vector2(0.2f, 1f));
        }
        else
        {
            Comp.SlideFadeX(_host, 0, 1, forward ? travel : -travel, 0, 300,
                new Vector2(0.2f, 0.7f), new Vector2(0.3f, 1f), Settle);
        }

        // the bar follows the page rather than leading it
        Comp.FadeDelayed(_bottomBar, 0, 1, 260, 110);

        void Settle()
        {
            _transitioning = false;
            // hand the buttons back without rebuilding the dots (a second
            // RefreshChrome would replay the active dot's pop) — but through
            // the same rule, or a step that can gate "next" loses its gate the
            // moment the page finishes sliding in
            _next.IsEnabled = CanAdvance();
            _back.IsEnabled = _step > 0;
        }
    }

    /// <summary>
    /// Theme and language flips rebuild the current step where it stands: the
    /// new copy is laid over the old one and the two crossfade, so the text does
    /// not pop. If a step transition is already mid-flight the rebuild is folded
    /// into it rather than starting a second animation.
    /// </summary>
    private void TransitionInPlace()
    {
        if (_transitioning)
        {
            var stale = SwapPanel();
            FillStep();
            _stage.Children.Remove(stale);
            return;
        }

        _transitioning = true;
        var old = SwapPanel();
        FillStep();
        RefreshChrome();

        // lay the new copy out first: a translated language has a different
        // height, so it needs its own centring before it starts to fade up
        _host.UpdateLayout();
        CenterPage(_host);

        Comp.Fade(_bottomBar, 1, 0, 100);
        Comp.Fade(old, 1, 0, 170, () => _stage.Children.Remove(old));
        Comp.Fade(_host, 0, 1, 230, () =>
        {
            _transitioning = false;
            _next.IsEnabled = CanAdvance();
            _back.IsEnabled = _step > 0;
        });
        Comp.FadeDelayed(_bottomBar, 0, 1, 240, 90);
    }

    /// <summary>
    /// Final step: the all-set line, big and light, with a single round arrow
    /// button underneath — the bottom bar (back / dots / finish) is hidden on
    /// this step, so the circle is the only control on screen.
    /// </summary>
    private void BuildReady()
    {
        _host.Children.Add(new TextBlock
        {
            Text = T("Oobe_ReadyTitle"),
            FontSize = 52,
            FontWeight = Microsoft.UI.Text.FontWeights.Light,
            Foreground = Palette.Brush("Text"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var go = new Button
        {
            Width = 56,
            Height = 56,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(28),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 36, 0, 0),
            // no system ring: the only focusable thing here would otherwise sit
            // inside a white halo the moment the page opens
            UseSystemFocusVisuals = false,
            FocusVisualPrimaryThickness = new Thickness(0),
            FocusVisualSecondaryThickness = new Thickness(0),
            Content = new TextBlock
            {
                Text = "→",
                FontSize = 26,
            },
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle) &&
            accentStyle is Style style)
        {
            go.Style = style;
        }
        go.Click += (s, e) => Finish();
        _host.Children.Add(go);

        // the circle hides small for a beat, then pops in once the line has settled
        var goVisual = ElementCompositionPreview.GetElementVisual(go);
        goVisual.Scale = new Vector3(0.86f);

        var pop = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        pop.Interval = TimeSpan.FromMilliseconds(220);
        pop.IsRepeating = false;
        pop.Tick += (s, e) => Comp.ScaleIn(go, 0.86f, 1f, 340,
            new Vector2(0.2f, 0.8f), new Vector2(0.2f, 1f));
        pop.Start();
    }

    /// <summary>Dissolves the wizard and hands control back to the shell.</summary>
    private void Finish()
    {
        if (_transitioning) return;
        _transitioning = true;
        RefreshChrome();

        Comp.Fade(this, 1, 0, 240, () => _finished());
        Comp.ScaleIn(this, 1f, 1.015f, 240,
            new Vector2(0.5f, 0f), new Vector2(0.8f, 0.4f));
    }

    /// <summary>
    /// Step 0: a large static greeting in the active language (English by
    /// default) with a language picker right under it — the user chooses the
    /// language themselves instead of a carousel deciding which one the next
    /// button speaks.
    /// </summary>
    private void BuildWelcome()
    {
        _host.Children.Add(new TextBlock
        {
            Text = T("Oobe_Hello"),
            FontSize = 64,
            FontWeight = Microsoft.UI.Text.FontWeights.Light,
            Foreground = Palette.Brush("Text"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _host.Children.Add(new TextBlock
        {
            Text = T("App_Name"),
            FontSize = 14,
            Foreground = Palette.Brush("Muted"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
        });

        var combo = new ComboBox
        {
            MinWidth = 260,
            // No FontSize / Padding override: a native WinUI 3 ComboBox gets
            // its compact item height and type ramp from the platform template.
            // Hand-tuned values here made the drop-down rows loose and unlike
            // the system's own pickers.
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 34, 0, 0),
            Background = Palette.Brush("Panel"),
            BorderBrush = Palette.Brush("Border"),
            BorderThickness = new Thickness(1),
            Foreground = Palette.Brush("Text"),
            // the first focusable control grabs focus when the wizard opens, and
            // WinUI would wrap it in a white system ring before the user has
            // touched anything — kill it here, same as the all-set arrow button
            UseSystemFocusVisuals = false,
            FocusVisualPrimaryThickness = new Thickness(0),
            FocusVisualSecondaryThickness = new Thickness(0),
        };
        for (int i = 0; i < Localization.Languages.Count; i++)
        {
            combo.Items.Add(Localization.Languages[i].Name);
            if (Localization.Languages[i].Id == Localization.Current)
            {
                combo.SelectedIndex = i;
            }
        }
        combo.SelectionChanged += (s, e) =>
        {
            var i = combo.SelectedIndex;
            if (i < 0 || Localization.Languages[i].Id == Localization.Current)
            {
                return;
            }
            var id = Localization.Languages[i].Id;
            AppSettings.SetLanguage(id);
            // Localization.Changed rebuilds this step, so the greeting and the
            // button re-speak the chosen language immediately.
            Localization.SetLanguage(id);
        };
        _host.Children.Add(combo);
    }

    /// <summary>
    /// Step 1: the country or region.
    /// </summary>
    /// <remarks>
    /// A menu that stays on screen with a search box above it, not a drop-down
    /// and not an auto-suggest popup. The list is ~250 entries: a ComboBox that
    /// size is a scroll marathon inside a popup that closes on the first stray
    /// click, and a suggestion popup hides the catalogue behind whatever was
    /// typed (and, in WinUI, lists the row objects' type names unless every item
    /// carries a template). Here the menu answers "what can I pick" on its own
    /// and the box only narrows it, so nothing is ever hidden.
    /// <para>
    /// Nothing is read from the OS region: the stored value changes only when a
    /// row is picked, so moving the machine does not silently move the console
    /// under a different set of rules.
    /// <para>
    /// The page does not pre-highlight the stored region either: a pick has to
    /// happen in this run of the wizard before "next" lights up, so the button
    /// state and the highlighted row can never disagree.
    /// </para>
    /// </remarks>
    private void BuildRegion(StackPanel body)
    {
        var textBrush = Palette.Brush("Text");
        var mutedBrush = Palette.Brush("Muted");

        var search = new TextBox
        {
            PlaceholderText = T("Oobe_RegionSearch"),
            Width = 420,
            // MinHeight, not Height, and an asymmetric padding: the text box
            // lays its line out from the top of the content area and ignores
            // VerticalContentAlignment, so a symmetrical padding leaves the
            // placeholder visibly high (measured: 9px above, 15px below). The
            // extra 3px on top is what centres it.
            MinHeight = 36,
            FontSize = 13,
            Padding = new Thickness(12, 10, 8, 4),
            Background = Palette.Brush("Panel"),
            BorderBrush = Palette.Brush("Border"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Foreground = textBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            UseSystemFocusVisuals = false,
            FocusVisualPrimaryThickness = new Thickness(0),
            FocusVisualSecondaryThickness = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 10),
        };
        AutomationProperties.SetName(search, T("Oobe_RegionSearch"));
        body.Children.Add(search);

        var rows = new StackPanel { Padding = new Thickness(5) };
        var menu = new ScrollViewer
        {
            Content = rows,
            // Seven whole rows (7 × 36 + the 5px padding top and bottom): a list
            // that ends mid-row reads as clipped rather than as scrollable.
            MaxHeight = 262,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var frame = new Border
        {
            Child = menu,
            Width = 420,
            Background = Palette.Brush("Panel"),
            BorderBrush = Palette.Brush("Border"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        // The rows are reached by id from the UI tests — no other scrollable
        // stack of buttons exists in this window, but a name is cheaper to look
        // up than that reasoning. The id goes on the scroller, not the frame:
        // a Border has no automation peer, so an id there is invisible to UIA.
        AutomationProperties.SetAutomationId(menu, "RegionMenu");
        AutomationProperties.SetAutomationId(search, "RegionSearch");
        body.Children.Add(frame);

        var shown = new List<RegionRowView>();

        // Selection changes repaint two properties per row instead of rebuilding
        // 250 buttons — a rebuild would also drop the scroll offset and the
        // focus of the row that was just clicked.
        void PaintSelection()
        {
            foreach (var view in shown)
            {
                view.Paint(string.Equals(
                    _regionChoice, view.Region.Id, StringComparison.OrdinalIgnoreCase));
            }
        }

        void Render(string? query)
        {
            rows.Children.Clear();
            shown.Clear();

            foreach (var region in Regions.Search(query))
            {
                var view = MakeRow(region);
                shown.Add(view);
                rows.Children.Add(view.Row);
            }

            if (shown.Count == 0)
            {
                rows.Children.Add(new TextBlock
                {
                    Text = T("Oobe_RegionNoMatch"),
                    FontSize = 12.5,
                    Foreground = mutedBrush,
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(12, 16, 12, 16),
                });
            }

            PaintSelection();
        }

        RegionRowView MakeRow(RegionOption region)
        {
            var grid = new Grid { Height = 36 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // The selection marker lives inside the row rather than as a border,
            // so picking a region never shifts the text by a pixel.
            var bar = new Rectangle
            {
                Width = 3,
                Height = 16,
                RadiusX = 1.5,
                RadiusY = 1.5,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var label = new TextBlock
            {
                Text = Regions.DisplayName(region.Id),
                FontSize = 13,
                Foreground = textBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(9, 0, 8, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            var code = new TextBlock
            {
                Text = region.Id,
                FontSize = 11,
                Foreground = mutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 2, 0),
            };

            grid.Children.Add(bar);
            grid.Children.Add(label);
            Grid.SetColumn(label, 1);
            grid.Children.Add(code);
            Grid.SetColumn(code, 2);

            var row = new Button
            {
                Content = grid,
                Background = TransparentBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0, 0, 4, 0),
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                MinHeight = 0,
                UseSystemFocusVisuals = false,
                FocusVisualPrimaryThickness = new Thickness(0),
                FocusVisualSecondaryThickness = new Thickness(0),
            };
            AutomationProperties.SetName(row, Regions.DisplayName(region.Id));
            row.Click += (s, e) => _ = ChooseAsync(region);

            return new RegionRowView(region, row, bar, label);
        }

        async Task ChooseAsync(RegionOption region)
        {
            // SetRegion drops a previous acknowledgement whenever the place
            // actually changes, so picking a second restricted region asks
            // again instead of coasting on the tick given for the first one.
            AppSettings.SetRegion(region.Id);
            _regionChoice = region.Id;
            PaintSelection();
            _next.IsEnabled = CanAdvance();

            if (!RegionPolicy.CurrentBlocksUse || AppSettings.RiskAccepted) return;

            // Asked here as well as on "next": the warning belongs to the
            // choice, not to the moment the user tries to leave the step.
            var allowed = await RegionGate.ShowAsync(XamlRoot, region.Id);
            if (!allowed)
            {
                App.DevLog("restricted region declined on the region step, exiting");
                Environment.Exit(0);
            }
            else
            {
                AppSettings.SetRiskAccepted(true);
            }
        }

        search.TextChanged += (s, e) => Render(search.Text);
        Render(null);

        var chosen = shown.FirstOrDefault(v =>
            string.Equals(v.Region.Id, _regionChoice, StringComparison.OrdinalIgnoreCase));
        if (chosen is not null)
        {
            // A returning user should see their own row, not the top of an
            // alphabetically sorted menu. Queued because the scroll extent does
            // not exist until the menu has been laid out once.
            menu.Loaded += (s, e) =>
                menu.DispatcherQueue.TryEnqueue(() => UiSafe.Run("OobeFlow.cs:859", () => chosen.Row.StartBringIntoView()));
        }
    }

    /// <summary>Clear rather than null, so a hovered row shows its hover tint.</summary>
    private static readonly Microsoft.UI.Xaml.Media.Brush TransparentBrush =
        new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);

    /// <summary>
    /// One row of the region menu: the button plus the two parts whose look
    /// changes when it becomes the chosen one.
    /// </summary>
    private sealed class RegionRowView
    {
        public RegionRowView(RegionOption region, Button row, Rectangle bar, TextBlock label)
        {
            Region = region;
            Row = row;
            Bar = bar;
            Label = label;
        }

        public RegionOption Region { get; }

        public Button Row { get; }

        private Rectangle Bar { get; }

        private TextBlock Label { get; }

        public void Paint(bool on)
        {
            Bar.Fill = on ? Palette.Brush("Accent") : null;
            Row.Background = on ? Palette.Brush("AccentSoft") : TransparentBrush;
            Label.FontWeight = on
                ? Microsoft.UI.Text.FontWeights.SemiBold
                : Microsoft.UI.Text.FontWeights.Normal;
        }
    }

    private void BuildAppearance(StackPanel body)
    {
        (string Key, ThemeMode Mode)[] options =
        {
            ("Set_ThemeFollow", ThemeMode.Follow),
            ("Set_ThemeLight", ThemeMode.Light),
            ("Set_ThemeDark", ThemeMode.Dark),
        };

        foreach (var (key, mode) in options)
        {
            var radio = new RadioButton
            {
                GroupName = "oobe-theme",
                Content = T(key),
                FontSize = 13,
                IsChecked = AppSettings.Theme == mode,
                Margin = new Thickness(0, 0, 0, 2),
                MinWidth = 0,
                UseSystemFocusVisuals = false,
                FocusVisualPrimaryThickness = new Thickness(0),
                FocusVisualSecondaryThickness = new Thickness(0),
            };
            radio.Checked += (s, e) =>
            {
                if (AppSettings.Theme == mode) return;
                AppSettings.SetTheme(mode);
                // ApplyThemeMode raises ActualThemeChanged → this flow rebuilds.
                MainWindow.Shell?.ApplyThemeMode(mode);
            };
            body.Children.Add(radio);
        }
    }

    /// <summary>
    /// Step 4: the console's own protection setup — scan model plus the very same
    /// flag rows the Settings page shows. The flag list is fed by the service, so
    /// it rebuilds itself when the payload lands (and on every poll that changes
    /// it), exactly like the Settings page does.
    /// </summary>
    private void BuildProtection(StackPanel body)
    {
        var vm = MainWindow.Shell?.Vm;

        // ---- scan model ----
        var modelGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        modelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        info.Children.Add(new TextBlock
        {
            Text = T("Set_ScanModel"),
            FontSize = 13.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Palette.Brush("Text"),
        });
        info.Children.Add(new TextBlock
        {
            Text = T("Set_ScanModelDesc"),
            FontSize = 12,
            Foreground = Palette.Brush("Muted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        });

        var combo = new ComboBox
        {
            MinWidth = 250,
            FontSize = 12.5,
            Padding = new Thickness(10, 6, 6, 6),
            Background = Palette.Brush("Panel"),
            BorderBrush = Palette.Brush("Border"),
            BorderThickness = new Thickness(1),
            Foreground = Palette.Brush("Text"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            UseSystemFocusVisuals = false,
            FocusVisualPrimaryThickness = new Thickness(0),
            FocusVisualSecondaryThickness = new Thickness(0),
        };
        foreach (var (_, label) in SettingsMeta.ModelOptions)
        {
            combo.Items.Add(label);
        }
        combo.SelectedItem = ModelLabel(vm?.ScanModel ?? SettingsMeta.ModelOptions[0].Key);
        combo.SelectionChanged += async (s, e) =>
        {
            if (vm is null || combo.SelectedItem is not string label) return;
            var key = ModelKey(label);
            if (key is null || key == vm.ScanModel) return;
            // the service may refuse; the next poll resets the combo to its value
            await vm.SetScanModelAsync(key);
        };

        modelGrid.Children.Add(info);
        Grid.SetColumn(combo, 1);
        modelGrid.Children.Add(combo);
        body.Children.Add(modelGrid);

        // ---- protection flags ----
        var list = new StackPanel();
        BuildFlagRows(list);
        body.Children.Add(list);

        _flagList = list;
        if (vm is not null)
        {
            vm.SettingRows.CollectionChanged += OnSettingRowsChanged;
        }
    }

    private StackPanel? _flagList;
    private bool _suppressFlags;

    private void OnSettingRowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_flagList is null) return;
        BuildFlagRows(_flagList);
    }

    private void DetachProtection()
    {
        if (MainWindow.Shell?.Vm is { } vm)
        {
            vm.SettingRows.CollectionChanged -= OnSettingRowsChanged;
        }
        _flagList = null;
    }

    private void BuildFlagRows(StackPanel list)
    {
        list.Children.Clear();

        var rows = MainWindow.Shell?.Vm?.SettingRows;
        if (rows is null || rows.Count == 0)
        {
            list.Children.Add(new TextBlock
            {
                Text = T("Detail_Loading"),
                FontSize = 12.5,
                Foreground = Palette.Brush("Muted"),
                Margin = new Thickness(0, 4, 0, 0),
            });
            return;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var grid = new Grid { Padding = new Thickness(0, 9, 0, 9) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            info.Children.Add(new TextBlock
            {
                Text = row.Label,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Palette.Brush("Text"),
            });
            if (!string.IsNullOrWhiteSpace(row.Desc))
            {
                info.Children.Add(new TextBlock
                {
                    Text = row.Desc,
                    FontSize = 11.5,
                    Foreground = Palette.Brush("Muted"),
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    Margin = new Thickness(0, 2, 0, 0),
                });
            }

            var toggle = new ToggleSwitch
            {
                IsOn = row.Value,
                IsEnabled = !row.Forced,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
            };
            toggle.Toggled += async (s, e) =>
            {
                if (_suppressFlags) return;
                var ok = MainWindow.Shell?.Vm is { } model && await model.ApplyFlagAsync(row, toggle.IsOn);
                if (ok != true)
                {
                    _suppressFlags = true;
                    toggle.IsOn = !toggle.IsOn; // service refused; snap back
                    _suppressFlags = false;
                }
            };

            Grid.SetColumn(toggle, 1);
            grid.Children.Add(info);
            grid.Children.Add(toggle);

            var border = new Border
            {
                BorderBrush = Palette.Brush("Border"),
                BorderThickness = i == rows.Count - 1 ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                Child = grid,
            };
            list.Children.Add(border);
        }
    }

    private static string ModelLabel(string key)
    {
        foreach (var (k, label) in SettingsMeta.ModelOptions)
        {
            if (k == key) return label;
        }
        return SettingsMeta.ModelOptions[0].Label;
    }

    private static string? ModelKey(string label)
    {
        foreach (var (k, l) in SettingsMeta.ModelOptions)
        {
            if (l == label) return k;
        }
        return null;
    }

}
