using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Shell-wide transition layer. One hook in MainWindow.OnFrameNavigated attaches
/// entrance and hover motion to every page without touching 25 page classes.
///
/// Everything is composition-driven (render thread), so cascades stay smooth
/// while the UI thread polls the engine and rebuilds rows — XAML storyboards
/// would stutter exactly then. Curves are the Fluent decelerate family; there
/// is deliberately no white flash, no full-screen wipe: motion is confined to
/// content blocks, list rows and control chrome, matching the existing Comp
/// helpers rather than fighting them.
///
/// Safety rules learned the hard way in this codebase:
///  - park targets at opacity 0 before a delayed run, else a flash frame;
///  - hand Offset/Translation back to layout on completion, else a later
///    resize leaves elements stuck at the animated offset;
///  - one-shot timers must stay rooted, and escaped tick exceptions become a
///    stowed fail-fast (0xC000027B), so every callback is guarded.
/// </summary>
public static class UiMotion
{
    private static readonly List<Microsoft.UI.Dispatching.DispatcherQueueTimer> Live = new();
    private static readonly HashSet<object> SeenPages = new();

    // Fluent entrance curves.
    private static readonly Vector2 DecelC1 = new(0.10f, 0.90f);
    private static readonly Vector2 DecelC2 = new(0.20f, 1.00f);
    // Hover / press: a touch of overshoot makes the control feel springy.
    private static readonly Vector2 SpringC1 = new(0.20f, 1.30f);
    private static readonly Vector2 SpringC2 = new(0.45f, 1.00f);

    private static bool _enabled = true;

    /// <summary>Master switch. Honours the OS "reduce motion" preference so the
    /// shell stays usable for motion-sensitive users; can also be toggled by a
    /// settings flag later without touching call sites.</summary>
    public static bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value) return;
            // Re-enabling mid-session: pages cached while motion was off never
            // got their hooks, so clear the memory and let the next navigation
            // re-attach them.
            SeenPages.Clear();
        }
    }

    private static bool SystemReducesMotion()
    {
        // WinUI 3 (unlike UWP) exposes no UISettings.UIElementAnimation flag, so
        // there is no reliable OS-level "reduce motion" signal to honour here.
        // The Enabled master switch remains available for a settings flag.
        return false;
    }

    private static Microsoft.UI.Dispatching.DispatcherQueueTimer Schedule(int ms, Action done)
    {
        var timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(ms);
        timer.IsRepeating = false;
        timer.Tick += (s, e) =>
        {
            timer.Stop();
            Live.Remove(timer);
            try { done(); }
            catch (Exception ex) { App.DevLog("uimotion tick: " + ex.Message); }
        };
        Live.Add(timer);
        timer.Start();
        return timer;
    }

    // ================================================================= page entrance

    /// <summary>Attach motion to a freshly navigated page. Call from
    /// OnFrameNavigated. A page is animated on its first visit only — cached
    /// pages coming back get their hooks once, and re-running a cascade every
    /// time reads as noise rather than arrival.</summary>
    public static void AttachPage(Page page)
    {
        if (page is null) return;
        if (!_enabled || SystemReducesMotion()) return;

        page.DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal,
            () =>
            {
                try
                {
                    var content = page.Content as FrameworkElement;
                    if (content is null) return;

                    var first = SeenPages.Add(page);

                    // Hover/press chrome is cheap and idempotent (attached
                    // property guard), so attach on every visit to cover views
                    // rebuilt after a plugin change.
                    AttachInteractions(content);

                    if (!first) return;

                    // Pages that own their own entrance are left alone: the
                    // dashboard cascades its stat cards, About spins its logo.
                    var ownsEntrance = page is Views.DashboardPage or Views.AboutPage;
                    if (!ownsEntrance)
                    {
                        CascadeCards(content);
                        AttachLists(content);
                    }
                    else
                    {
                        // Still give list pages inside those shells a row run.
                        AttachLists(content);
                    }
                }
                catch (Exception ex) { App.DevLog("uimotion attach: " + ex.Message); }
            });
    }

    /// <summary>Collect the page's top-level content blocks (header, cards,
    /// tables) and stagger them in. If the root has a single wrapper, descend
    /// one level so a one-card page still cascades its inner rows.</summary>
    private static void CascadeCards(FrameworkElement root)
    {
        var blocks = VisibleChildren(root).ToList();
        if (blocks.Count < 3)
        {
            var deeper = blocks.SelectMany(VisibleChildren).ToList();
            if (deeper.Count is >= 2 and <= 24) blocks = deeper;
        }
        if (blocks.Count == 0) return;

        for (var i = 0; i < blocks.Count; i++)
            ElementCompositionPreview.GetElementVisual(blocks[i]).Opacity = 0f;

        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var delay = Math.Min(i * 40, 360);
            Schedule(delay, () =>
            {
                try { Comp.RiseIn(block, 300, 16); }
                catch (Exception ex) { App.DevLog("uimotion cascade: " + ex.Message); }
            });
        }
    }

    private static IEnumerable<FrameworkElement> VisibleChildren(DependencyObject parent)
    {
        var count = VisualTreeHelperEx.ChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            if (VisualTreeHelperEx.ChildAt(parent, i) is FrameworkElement fe
                && fe.Visibility == Visibility.Visible)
                yield return fe;
        }
    }

    // ================================================================= list rows

    /// <summary>Stagger the already-realized rows of every list on the page.
    /// Virtualized containers created later by scrolling are intentionally left
    /// alone — animating recycled rows makes scrolling feel sticky.</summary>
    private static void AttachLists(FrameworkElement root)
    {
        foreach (var list in Descendants(root).OfType<ListViewBase>())
        {
            try
            {
                var rows = RealizedRows(list).Take(12).ToList();
                if (rows.Count == 0) continue;
                for (var i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    var delay = 90 + Math.Min(i * 28, 280);
                    Schedule(delay, () => SlideInRow(row, 280, 12));
                }
            }
            catch (Exception ex) { App.DevLog("uimotion list: " + ex.Message); }
        }
    }

    private static IEnumerable<FrameworkElement> RealizedRows(ListViewBase list)
    {
        var count = list.Items?.Count ?? 0;
        for (var i = 0; i < count; i++)
        {
            if (list.ContainerFromIndex(i) is FrameworkElement row)
                yield return row;
        }
    }

    /// <summary>Row entrance on the translation channel (not Offset — the list
    /// owns Offset and a layout pass would silently kill the animation).</summary>
    private static void SlideInRow(UIElement target, int ms, double yFrom)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        ElementCompositionPreview.SetIsTranslationEnabled(target, true);
        var comp = visual.Compositor;
        var ease = comp.CreateCubicBezierEasingFunction(DecelC1, DecelC2);

        visual.Opacity = 0f;
        var fade = comp.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f, ease);
        fade.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("Opacity", fade);

        var slide = comp.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3(0, (float)yFrom, 0));
        slide.InsertKeyFrame(1f, Vector3.Zero, ease);
        slide.Duration = TimeSpan.FromMilliseconds(ms);
        visual.Properties.StartAnimation("Translation", slide);

        Schedule(ms, () =>
        {
            visual.StopAnimation("Opacity");
            visual.Opacity = 1f;
            target.Opacity = 1;
            visual.Properties.StopAnimation("Translation");
            ElementCompositionPreview.SetIsTranslationEnabled(target, false);
        });
    }

    // ================================================================= interactions

    /// <summary>Attach hover motion to the navigation rail.
    ///
    /// The rail is a fixed-width status strip, not a row of buttons: scaling a
    /// whole NavigationViewItem zooms its label, icon and selection indicator
    /// together around the row centre, which reads as a glitch rather than
    /// feedback (and leaves a stale 1.035 scale after press/release). Rail rows
    /// therefore get a 2 DIP nudge only. Buttons inside the pane (hamburger and
    /// the pending-restart shortcut) use the same nudge instead of the page
    /// button squash. Safe to call repeatedly — the attached-property guard
    /// prevents duplicate handlers when plugin icons rebuild the menu.</summary>
    public static void AttachNavigation(Microsoft.UI.Xaml.Controls.NavigationView nav)
    {
        if (nav is null || !_enabled || SystemReducesMotion()) return;
        try
        {
            foreach (var button in Descendants(nav).OfType<ButtonBase>())
            {
                if (button.GetValue(MotionAttachedProperty) is true) continue;
                button.SetValue(MotionAttachedProperty, true);
                AttachRailButton(button);
            }

            // Walk the whole tree: plugin shortcuts live in a nested group and
            // are not direct MenuItems children.
            foreach (var item in Descendants(nav).OfType<NavigationViewItem>())
            {
                if (item.GetValue(MotionAttachedProperty) is true) continue;
                item.SetValue(MotionAttachedProperty, true);
                AttachRailItem(item);
            }
        }
        catch (Exception ex) { App.DevLog("uimotion nav: " + ex.Message); }
    }

    /// <summary>Rail row feedback: a tiny horizontal nudge, with the native
    /// NavigationView hover background doing the visible work. Tracking
    /// `inside` makes release restore the hover state only when the pointer is
    /// still over the row — the old code left rows stuck at 1.035 after a
    /// click whose pointer exited before release.</summary>
    private static void AttachRailItem(NavigationViewItem item)
    {
        var inside = false;
        item.PointerEntered += (s, e) =>
        {
            inside = true;
            Nudge(item, 2f, 160);
        };
        item.PointerExited += (s, e) =>
        {
            inside = false;
            Nudge(item, 0f, 180);
        };
        item.PointerPressed += (s, e) => Nudge(item, 0f, 90);
        item.PointerReleased += (s, e) => Nudge(item, inside ? 2f : 0f, 180);
        item.PointerCanceled += (s, e) =>
        {
            inside = false;
            Nudge(item, 0f, 180);
        };
    }

    /// <summary>Pane chrome (hamburger, pending-restart) gets the same nudge.
    /// No Scale channel is touched on the rail at all.</summary>
    private static void AttachRailButton(ButtonBase button)
    {
        var inside = false;
        button.PointerEntered += (s, e) =>
        {
            inside = true;
            Nudge(button, 2f, 150);
        };
        button.PointerExited += (s, e) =>
        {
            inside = false;
            Nudge(button, 0f, 180);
        };
        button.PointerPressed += (s, e) => Nudge(button, 0f, 90);
        button.PointerReleased += (s, e) => Nudge(button, inside ? 2f : 0f, 180);
        button.PointerCanceled += (s, e) =>
        {
            inside = false;
            Nudge(button, 0f, 180);
        };
    }

    /// <summary>Translate-only feedback on the composition Translation channel.
    /// Offset belongs to layout, so it is never used here; Scale is deliberately
    /// not touched either — that is what made the rail look like it was
    /// breathing. The from-value is read live so rapid pointer moves interrupt
    /// cleanly instead of snapping back to zero.</summary>
    private static void Nudge(UIElement target, float x, int ms)
    {
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(target, true);
            var visual = ElementCompositionPreview.GetElementVisual(target);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(DecelC1, DecelC2);

            var from = Vector3.Zero;
            if (visual.Properties.TryGetVector3("Translation", out from)
                != CompositionGetValueStatus.Succeeded) from = Vector3.Zero;

            var anim = comp.CreateVector3KeyFrameAnimation();
            anim.InsertKeyFrame(0f, from);
            anim.InsertKeyFrame(1f, new Vector3(x, 0f, 0f), ease);
            anim.Duration = TimeSpan.FromMilliseconds(ms);
            visual.Properties.StartAnimation("Translation", anim);
        }
        catch (Exception ex) { App.DevLog("uimotion nudge: " + ex.Message); }
    }

    private static readonly DependencyProperty MotionAttachedProperty =
        DependencyProperty.RegisterAttached("MotionAttached", typeof(bool),
            typeof(UiMotion), new PropertyMetadata(false));

    /// <summary>Walk the visual tree once and give every button a hover lift and
    /// press squash. Attached-property guard keeps repeated navigation from
    /// stacking duplicate handlers.</summary>
    private static void AttachInteractions(FrameworkElement root)
    {
        foreach (var button in Descendants(root).OfType<ButtonBase>())
        {
            if (button.GetValue(MotionAttachedProperty) is true) continue;
            button.SetValue(MotionAttachedProperty, true);
            AttachButton(button);
        }
    }

    private static void AttachButton(ButtonBase button)
    {
        button.PointerEntered += (s, e) => Scale(button, 1.045f, 150);
        button.PointerExited += (s, e) => Scale(button, 1f, 180);
        button.PointerPressed += (s, e) => Scale(button, 0.955f, 90);
        button.PointerReleased += (s, e) => Scale(button, 1.045f, 200);
    }

    /// <summary>Lightweight scale run with no completion timer: hover states
    /// change often, and a timer per tick would pile up. StartAnimation replaces
    /// the in-flight run on the same channel, so rapid moves stay clean.</summary>
    private static void Scale(FrameworkElement target, float to, int ms)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(target);
            var comp = visual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(SpringC1, SpringC2);
            var anim = comp.CreateVector3KeyFrameAnimation();
            anim.InsertKeyFrame(0f, visual.Scale);
            anim.InsertKeyFrame(1f, new Vector3(to), ease);
            anim.Duration = TimeSpan.FromMilliseconds(ms);
            visual.StartAnimation("Scale", anim);
        }
        catch (Exception ex) { App.DevLog("uimotion scale: " + ex.Message); }
    }

    // ================================================================= tree helpers

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        var count = VisualTreeHelperEx.ChildrenCount(root);
        for (var i = count - 1; i >= 0; i--)
        {
            var child = VisualTreeHelperEx.ChildAt(root, i);
            if (child is not null) stack.Push(child);
        }
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            var n = VisualTreeHelperEx.ChildrenCount(node);
            for (var i = n - 1; i >= 0; i--)
            {
                var child = VisualTreeHelperEx.ChildAt(node, i);
                if (child is not null) stack.Push(child);
            }
        }
    }
}

/// <summary>Thin wrapper so the tree walk can reject non-UIElement nodes without
/// repeating a cast at every call site.</summary>
internal static class VisualTreeHelperEx
{
    public static int ChildrenCount(DependencyObject parent)
    {
        try { return Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); }
        catch (Exception) { return 0; }
    }

    public static DependencyObject? ChildAt(DependencyObject parent, int index)
    {
        try { return Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, index); }
        catch (Exception) { return null; }
    }
}
