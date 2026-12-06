using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;

namespace TokenUsage.App.Controls;

// Whole views that leave while the next one arrives over them: navigations, tabs and scopes.
internal static partial class ContentMotion
{
    /// <summary>
    /// Makes <paramref name="view"/> fade out and drift toward <paramref name="direction"/>
    /// (-1 left, 1 right, 0 in place) when it collapses, so it overlaps the view that arrives
    /// in its place instead of leaving an empty frame. The exit plays only while motion is on.
    /// </summary>
    public static void SetViewExit(UIElement view, int direction)
    {
        ArgumentNullException.ThrowIfNull(view);
        EnsureAnimations(view);
        direction = Math.Sign(direction);
        ElementCompositionPreview.SetIsTranslationEnabled(view, true);
        ViewExitTargets.RemoveAll(entry => ReferenceEquals(entry.View, view));
        ViewExitTargets.Add((view, direction));
        ElementCompositionPreview.SetImplicitHideAnimation(view, IsActive ? ViewExits[direction] : null);
    }

    /// <summary>
    /// Makes the next time <paramref name="view"/> becomes visible slide in on the decelerate
    /// curve from <paramref name="offset"/> while it fades in; null, or motion off, shows it at once. Call it
    /// before the change that shows the view. Unlike <see cref="PlayEntrance"/>, it also resets
    /// a view that left on its exit, because the show replaces the exit's last frame.
    /// </summary>
    public static void SetViewEntrance(UIElement view, Vector2? offset)
    {
        ArgumentNullException.ThrowIfNull(view);
        EnsureAnimations(view);
        ElementCompositionPreview.SetIsTranslationEnabled(view, true);
        Compositor compositor = _compositor!;
        CompositionAnimationGroup group = compositor.CreateAnimationGroup();
        if (!IsActive || !MotionSettings.AreAnimationsEnabled() || offset is not { } from)
        {
            // Shown at once; the reset still clears the last frame of an earlier exit.
            ScalarKeyFrameAnimation opaque = compositor.CreateScalarKeyFrameAnimation();
            opaque.Target = nameof(Visual.Opacity);
            opaque.Duration = TimeSpan.FromMilliseconds(1);
            opaque.InsertKeyFrame(1, 1);
            Vector3KeyFrameAnimation home = compositor.CreateVector3KeyFrameAnimation();
            home.Target = TranslationKey;
            home.Duration = TimeSpan.FromMilliseconds(1);
            home.InsertKeyFrame(1, Vector3.Zero);
            group.Add(opaque);
            group.Add(home);
        }
        else
        {
            ScalarKeyFrameAnimation fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Target = nameof(Visual.Opacity);
            fade.Duration = MotionSettings.EntranceFade(from.Length());
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1, Decelerate(compositor));
            group.Add(fade);
            group.Add(CreateImplicitSlide(compositor, new Vector3(from, 0), fade.Duration));
        }

        ElementCompositionPreview.SetImplicitShowAnimation(view, group);
    }

    /// <summary>Removes the exit <see cref="SetViewExit"/> gave <paramref name="view"/>; it collapses at once again.</summary>
    public static void ClearViewExit(UIElement view)
    {
        ArgumentNullException.ThrowIfNull(view);
        ViewExitTargets.RemoveAll(entry => ReferenceEquals(entry.View, view));
        ElementCompositionPreview.SetImplicitHideAnimation(view, null);
    }

    /// <summary>
    /// A XAML animation from <paramref name="from"/> to <paramref name="to"/> on the Fluent
    /// decelerate curve, for the few sizes that layout must follow frame by frame.
    /// </summary>
    public static DoubleAnimationUsingKeyFrames CreateDecelerateAnimation(double from, double to, TimeSpan duration, bool dependent)
    {
        var animation = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = dependent };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
        animation.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = duration,
            Value = to,
            KeySpline = new KeySpline
            {
                ControlPoint1 = new Windows.Foundation.Point(MotionSettings.DecelerateStart.X, MotionSettings.DecelerateStart.Y),
                ControlPoint2 = new Windows.Foundation.Point(MotionSettings.DecelerateEnd.X, MotionSettings.DecelerateEnd.Y),
            },
        });
        return animation;
    }

    // One exit per direction (-1 left, 0 in place, 1 right), shared by every view that leaves that way.
    private static void CreateViewExits(Compositor compositor)
    {
        foreach (int direction in new[] { -1, 0, 1 })
        {
            CompositionAnimationGroup group = compositor.CreateAnimationGroup();
            ScalarKeyFrameAnimation fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Target = nameof(Visual.Opacity);
            fade.Duration = MotionSettings.ExitDuration;
            fade.InsertKeyFrame(1, 0, Accelerate(compositor));
            group.Add(fade);
            if (direction != 0)
            {
                Vector3KeyFrameAnimation drift = compositor.CreateVector3KeyFrameAnimation();
                drift.Target = TranslationKey;
                drift.Duration = MotionSettings.ExitDuration;
                // From wherever an interrupted entrance left it, never from a reset position.
                drift.InsertExpressionKeyFrame(
                    1,
                    $"this.StartingValue + Vector3({(MotionSettings.ViewExitOffset * direction).ToString(System.Globalization.CultureInfo.InvariantCulture)}, 0, 0)",
                    Accelerate(compositor));
                group.Add(drift);
            }

            ViewExits[direction] = group;
        }
    }

    // Implicit show and layout animations use key frames: a spring in an implicit collection
    // left views at their exit offset when they showed again.
    private static Vector3KeyFrameAnimation CreateImplicitSlide(Compositor compositor, Vector3 from, TimeSpan duration)
    {
        Vector3KeyFrameAnimation slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Target = TranslationKey;
        slide.Duration = duration;
        slide.InsertKeyFrame(0, from);
        slide.InsertKeyFrame(1, Vector3.Zero, Decelerate(compositor));
        return slide;
    }
}
