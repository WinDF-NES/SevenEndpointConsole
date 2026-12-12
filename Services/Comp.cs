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
            try { done(); }
            catch (Exception ex)
            {
                // an escaped tick exception becomes a CoreMessaging stowed
                // fail-fast (0xC000027B); log instead and keep the shell up
                App.DevLog("comp tick: " + ex.Message);
            }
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
    /// True cross-fade between two stacked layers. The incoming layer rises
    /// 0→1 on a decelerate curve while the outgoing one falls 1→0 on a
    /// complementary accelerate curve, so their combined opacity stays close
    /// to 1 and the dark background never flashes through. A sequential
    /// fade-out → swap → fade-in dips to empty in the middle and reads as a
    /// hard blink; this does not. One rooted timer drives both layers and
    /// commits the resting opacities on completion.
    /// </summary>
    public static void CrossFade(UIElement outgoing, UIElement incoming, int ms,
                                 Action? done = null)
    {
        var outV = ElementCompositionPreview.GetElementVisual(outgoing);
        var inV = ElementCompositionPreview.GetElementVisual(incoming);
        var comp = outV.Compositor;

        // Incoming lands softly: quick to become visible, gentle at the end.
        var inEase = Ease(comp, new Vector2(0.10f, 0.90f), new Vector2(0.20f, 1.00f));
        var inAnim = comp.CreateScalarKeyFrameAnimation();
        inAnim.InsertKeyFrame(0f, 0f);
        inAnim.InsertKeyFrame(1f, 1f, inEase);
        inAnim.Duration = TimeSpan.FromMilliseconds(ms);
        inV.StartAnimation("Opacity", inAnim);

        // Outgoing holds for a beat then leaves — complementary to the rise.
        var outEase = Ease(comp, new Vector2(0.40f, 0f), new Vector2(0.90f, 0.60f));
        var outAnim = comp.CreateScalarKeyFrameAnimation();
        outAnim.InsertKeyFrame(0f, 1f);
        outAnim.InsertKeyFrame(1f, 0f, outEase);
        outAnim.Duration = TimeSpan.FromMilliseconds(ms);
        outV.StartAnimation("Opacity", outAnim);

        Schedule(ms, () =>
        {
            outV.StopAnimation("Opacity");
            inV.StopAnimation("Opacity");
            // Commit both ends so an interrupted run never freezes mid-fade.
            outgoing.Opacity = 0;
            incoming.Opacity = 1;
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

    // Fluent standard decelerate curve — the one Windows 11 entrance motion
    // uses. Shared so every entrance in the shell reads as one motion language
    // instead of each call site hand-picking control points.
    private static readonly Vector2 DecelC1 = new(0.10f, 0.90f);
    private static readonly Vector2 DecelC2 = new(0.20f, 1.00f);

    /// <summary>
    /// Staggered entrance for sibling cards: each element fades in while
    /// rising 14 px, starting <paramref name="stepMs"/> after the previous one.
    /// Composition-driven, so the cascade stays smooth even while the UI
    /// thread rebuilds data behind it. Elements are parked at opacity 0 first,
    /// so there is no flash frame between layout and the first tick.
    /// </summary>
    public static void StaggerEntrance(IReadOnlyList<UIElement> targets,
                                       int stepMs = 45, int ms = 320,
                                       Action? done = null)
    {
        if (targets.Count == 0) { done?.Invoke(); return; }

        for (var i = 0; i < targets.Count; i++)
        {
            // Park each element before its run starts — a visible element that
            // only starts fading 200 ms in would flash at full opacity first.
            ElementCompositionPreview.GetElementVisual(targets[i]).Opacity = 0f;
        }

        var remaining = targets.Count;
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            FadeDelayed(target, 0, 1, ms, i * stepMs, () =>
            {
                if (--remaining == 0) done?.Invoke();
            });
            // The fade alone leaves the card static; run the rise concurrently
            // on the same visual. Both write opacity — identical values, so the
            // double writer is harmless.
            FadeSlide(target, 0, 1, 14, 0, ms, DecelC1, DecelC2);
        }
    }

    /// <summary>Entrance for one element: fade in while rising 14 px on the
    /// Fluent decelerate curve. The default page/card arrival motion.</summary>
    public static void RiseIn(UIElement target, int ms = 320, double yFrom = 14,
                              Action? done = null)
        => FadeSlide(target, 0, 1, yFrom, 0, ms, DecelC1, DecelC2, done);

    /// <summary>Clips a XAML element and everything inside it to a rounded
    /// rectangle. WinUI draws a Border's CornerRadius only for its own
    /// background/border — children paint over the arc, which is how a
    /// full-bleed gradient or scrim square-off an otherwise rounded card.
    /// There is no XAML rounded Clip in WinUI 3, so the shape comes from a
    /// composition geometric clip; it is re-sized from SizeChanged because the
    /// geometry is in DIPs and never follows layout by itself.</summary>
    /// <summary>Popup arrival: fade plus a 96%→100% scale anchored on the top
    /// edge, so a drop-down grows from its anchor row instead of its centre.
    /// Parks the target at the "from" state first — no flash frame.</summary>
    public static void PopIn(UIElement target, int ms = 180)
    {
        var visual = ElementCompositionPreview.GetElementVisual(target);
        visual.CenterPoint = new Vector3(
            (float)(target is FrameworkElement fe ? fe.ActualWidth / 2 : 0),
            0f, 0f);
        visual.Scale = new Vector3(0.96f);
        Fade(target, 0, 1, ms);
        ScaleIn(target, 0.96f, 1f, ms, DecelC1, DecelC2);
    }
}
