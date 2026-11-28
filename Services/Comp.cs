using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Shared composition-driven animation helpers.
///
/// XAML storyboards tick on the UI thread, so every animated frame competes with
/// layout, data rebuilds and polling work — on a transparent overlay sitting on
/// Mica that showed up as visible stutter. These helpers drive the same curves
/// with composition animations, which run on the render thread and stay smooth
/// while the UI thread is busy. Completion callbacks use a one-shot dispatcher
/// timer rather than composition batches — same timing, and it does not depend
/// on the scoped-batch projection.
/// </summary>
public static class Comp
{
    // One-shot timers must stay rooted until they fire: a collected timer never
    // ticks, and anything waiting on its completion (e.g. an entrance that hands
    // opacity back to the layout system) would silently never finish.
    private static readonly System.Collections.Generic.List<Microsoft.UI.Dispatching.DispatcherQueueTimer> Live = new();

    private static Microsoft.UI.Dispatching.DispatcherQueueTimer Schedule(int ms, Action done)
    {
        var timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(ms);
        timer.IsRepeating = false;
        timer.Tick += (s, e) =>
        {
            timer.Stop();
            Live.Remove(timer);
            done();
        };
        Live.Add(timer);
        timer.Start();
        return timer;
    }

    private static CompositionEasingFunction Ease(Compositor comp, Vector2 c1, Vector2 c2)
        => comp.CreateCubicBezierEasingFunction(c1, c2);

    /// <summary>
    /// Fades a target while sliding it vertically by (yTo − yFrom) device pixels.
    /// The offset is animated relative to the element's layout offset, so centred
    /// content keeps its position. <paramref name="done"/> fires when the run ends.
    /// </summary>
    public static void FadeSlide(UIElement target, double oFrom, double oTo,
                                 double yFrom, double yTo, int ms,
                                 Vector2 c1, Vector2 c2, Action? done = null)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        var comp = visual.Compositor;
        var ease = Ease(comp, c1, c2);
        var baseOffset = visual.Offset;

        var fade = comp.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, (float)oFrom);
        fade.InsertKeyFrame(1f, (float)oTo, ease);
        fade.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("Opacity", fade);

        var slide = comp.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3(baseOffset.X, baseOffset.Y + (float)yFrom, 0));
        slide.InsertKeyFrame(1f, new Vector3(baseOffset.X, baseOffset.Y + (float)yTo, 0), ease);
        slide.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("Offset", slide);

        Schedule(ms, () =>
        {
            // StopAnimation alone is not enough: when the run was interrupted
            // (two navigations back to back, an occluded window) the compositor
            // commits the progress it reached as the base value, so the page
            // would stay stuck at that fraction — visibly washed out. Write the
            // resting value back onto the visual as well as the element.
            visual.StopAnimation("Opacity");
            visual.Opacity = (float)oTo;
            // Hand the offset back to the layout system instead of assigning it:
            // writing visual.Offset here froze the element wherever it sat when
            // the animation started, so any later layout shift (window resize,
            // an extra header row) left it permanently offset by that delta.
            visual.StopAnimation("Offset");
            target.Opacity = oTo;
            done?.Invoke();
        });
    }

    /// <summary>
    /// Horizontal twin of <see cref="FadeSlide"/>: fades the target while sliding
    /// it sideways. Step changes use this instead of the vertical version because
    /// two centred pages sliding on the same axis sit on top of each other and
    /// read as doubled text — moving them apart makes the direction legible.
    /// </summary>
    public static void FadeSlideX(UIElement target, double oFrom, double oTo,
                                  double xFrom, double xTo, int ms,
                                  Vector2 c1, Vector2 c2, Action? done = null)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        var comp = visual.Compositor;
        var ease = Ease(comp, c1, c2);
        var baseOffset = visual.Offset;

        var fade = comp.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, (float)oFrom);
        fade.InsertKeyFrame(1f, (float)oTo, ease);
        fade.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("Opacity", fade);

        var slide = comp.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3(baseOffset.X + (float)xFrom, baseOffset.Y, 0));
        slide.InsertKeyFrame(1f, new Vector3(baseOffset.X + (float)xTo, baseOffset.Y, 0), ease);
        slide.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("Offset", slide);

        Schedule(ms, () =>
        {
            visual.StopAnimation("Opacity");
            visual.Opacity = (float)oTo;
            visual.StopAnimation("Offset");
            target.Opacity = oTo;
            done?.Invoke();
        });
    }

    /// <summary>
    /// Horizontal carousel move: fades the target while translating it sideways.
    ///
    /// This animates the composition `Translation` property, not `Offset`.
    /// Offset is owned by the XAML layout system — a layout pass rewrites it and
    /// silently kills the animation, which is why an offset-based slide looked
    /// like a plain crossfade (both pages stacked in place). Translation is the
    /// documented way to move a XAML element from the render thread.
    /// </summary>
    public static void SlideFadeX(UIElement target, double oFrom, double oTo,
                                  double xFrom, double xTo, int ms,
                                  Vector2 c1, Vector2 c2, Action? done = null)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        ElementCompositionPreview.SetIsTranslationEnabled(target, true);
        var comp = visual.Compositor;
        var ease = Ease(comp, c1, c2);

        var fade = comp.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, (float)oFrom);
        fade.InsertKeyFrame(1f, (float)oTo, ease);
        fade.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("Opacity", fade);

        var slide = comp.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3((float)xFrom, 0, 0));
        slide.InsertKeyFrame(1f, new Vector3((float)xTo, 0, 0), ease);
        slide.Duration = TimeSpan.FromMilliseconds(ms);
        visual.Properties.StartAnimation("Translation", slide);

        Schedule(ms, () =>
        {
            visual.StopAnimation("Opacity");
            visual.Opacity = (float)oTo;
            target.Opacity = oTo;
            visual.Properties.StopAnimation("Translation");
            // hand the property back to layout, otherwise the (now zeroed)
            // translation would fight every later arrange pass
            ElementCompositionPreview.SetIsTranslationEnabled(target, false);
            done?.Invoke();
        });
    }

    /// <summary>Plain opacity run, same completion semantics as FadeSlide.</summary>
    public static void Fade(UIElement target, double from, double to, int ms, Action? done = null)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        var comp = visual.Compositor;
        var ease = Ease(comp, new Vector2(0.55f, 0f), new Vector2(1f, 1f));

        var fade = comp.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, (float)from);
        fade.InsertKeyFrame(1f, (float)to, ease);
        fade.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("Opacity", fade);

        Schedule(ms, () =>
        {
            visual.StopAnimation("Opacity");
            // same interrupted-run caveat as FadeSlide: commit the value
            visual.Opacity = (float)to;
            // element-level property, so the final state survives the animation
            target.Opacity = to;
            done?.Invoke();
        });
    }

    /// <summary>
    /// Fade that starts after <paramref name="delayMs"/>. Used when chrome has
    /// to wait for the page in front of it: fading the bottom bar back in the
    /// instant the next page starts rising makes it lead the content instead of
    /// following it.
    /// </summary>
    public static void FadeDelayed(UIElement target, double from, double to, int ms,
                                   int delayMs, Action? done = null)
        => Schedule(delayMs, () => Fade(target, from, to, ms, done));

    /// <summary>
    /// Uniform scale pop (from → to). The caller is responsible for parking the
    /// visual at the "from" scale before starting when a delay is involved.
    /// </summary>
    public static void ScaleIn(UIElement target, float from, float to, int ms,
                               Vector2 c1, Vector2 c2, Action? done = null)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        var comp = visual.Compositor;
        var ease = Ease(comp, c1, c2);

        var scale = comp.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0f, new Vector3(from));
        scale.InsertKeyFrame(1f, new Vector3(to), ease);
        scale.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("Scale", scale);

        Schedule(ms, () =>
        {
            visual.StopAnimation("Scale");
            visual.Scale = new Vector3(to);
            done?.Invoke();
        });
    }
}
