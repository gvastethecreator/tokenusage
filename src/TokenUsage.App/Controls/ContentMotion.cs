using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace TokenUsage.App.Controls;

/// <summary>
/// Shared Fluent motion for content that appears, leaves or moves inside the flyout and
/// the report. It uses composition implicit animations for rows that show, hide or shift,
/// and one entrance for content swapped in place. All of it stays off while
/// <see cref="IsActive"/> is false: the change still happens, only without motion.
/// </summary>
internal static class ContentMotion
{
    private const string OffsetKey = "Offset";
    private const float RevealDistance = -8;

    private static Compositor? _compositor;
    private static ImplicitAnimationCollection? _layout;
    private static Vector3KeyFrameAnimation? _shift;
    private static CompositionAnimationGroup? _show;
    private static CompositionAnimationGroup? _hide;
    private static CompositionAnimation[] _showAnimations = [];
    private static CompositionAnimation[] _hideAnimations = [];
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _hideResume;

    /// <summary>
    /// True while the window is visible and Windows animation effects are on. Implicit
    /// motion runs only then; a hidden flyout never animates. UI thread only.
    /// </summary>
    public static bool IsActive { get; private set; }

    /// <summary>Turns the shared implicit motion on or off for every attached element.</summary>
    public static void SetActive(bool active)
    {
        if (IsActive == active)
        {
            return;
        }

        IsActive = active;
        ApplyActive();
    }

    /// <summary>
    /// Holds back the row fade while a whole view collapses, such as a navigation, a tab or a
    /// scope switch. A collapsing ancestor also plays its rows' hide animation, which would
    /// keep the old view drawn over the new one until the fade ends.
    /// </summary>
    public static void SuspendHide(Microsoft.UI.Dispatching.DispatcherQueue queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (_hide is null)
        {
            return;
        }

        _hide.RemoveAll();
        if (_hideResume is null)
        {
            _hideResume = queue.CreateTimer();
            _hideResume.IsRepeating = false;
            _hideResume.Tick += (_, _) => ApplyActive();
        }

        _hideResume.Interval = MotionSettings.ViewTransitionDuration;
        _hideResume.Stop();
        _hideResume.Start();
    }

    /// <summary>
    /// Gives the logical children of <paramref name="root"/> a reveal when they become
    /// visible, a fade when they collapse and, inside stacked panels, a glide when a
    /// neighbor changes their place. Items hosts and control templates are skipped, so
    /// long lists keep plain layout.
    /// </summary>
    public static void AttachLayout(UIElement root)
    {
        ArgumentNullException.ThrowIfNull(root);
        EnsureAnimations(root);
        Walk(root);

        static void Walk(UIElement element)
        {
            switch (element)
            {
                case ItemsRepeater or ItemsControl:
                    return;
                case Panel panel:
                    bool stacked = panel is StackPanel or OptionRowPanel;
                    foreach (UIElement child in panel.Children)
                    {
                        Attach(child, includeHide: true, shift: stacked);
                        Walk(child);
                    }

                    return;
                case Border { Child: { } child }:
                    Walk(child);
                    return;
                case UserControl { Content: { } content }:
                    Walk(content);
                    return;
                case ContentControl { Content: UIElement content } when element is not Button:
                    Walk(content);
                    return;
            }
        }
    }

    /// <summary>Gives one element the reveal when it becomes visible, and optionally the fade when it collapses.</summary>
    public static void AttachReveal(UIElement element, bool includeHide)
    {
        ArgumentNullException.ThrowIfNull(element);
        EnsureAnimations(element);
        Attach(element, includeHide, shift: false);
    }

    /// <summary>
    /// Slides <paramref name="element"/> in from <paramref name="offset"/> while it fades in
    /// from <paramref name="fromOpacity"/>; a null opacity slides only, for content whose
    /// fade another transition already owns. Without motion, or inside a hidden flyout
    /// (<paramref name="inFlyout"/> while not <see cref="IsActive"/>), it settles at once.
    /// </summary>
    public static void PlayEntrance(
        UIElement element,
        Vector2 offset,
        TimeSpan duration,
        float? fromOpacity = 0,
        bool inFlyout = true,
        TimeSpan delay = default)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!MotionSettings.AreAnimationsEnabled() || (inFlyout && !IsActive))
        {
            Settle(element);
            return;
        }

        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        Visual visual = ElementCompositionPreview.GetElementVisual(element);
        Compositor compositor = visual.Compositor;
        CompositionEasingFunction decelerate = Decelerate(compositor);

        if (fromOpacity is { } opacity)
        {
            ScalarKeyFrameAnimation fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = duration;
            fade.DelayTime = delay;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            fade.InsertKeyFrame(0, opacity);
            fade.InsertKeyFrame(1, 1, decelerate);
            visual.StartAnimation(nameof(Visual.Opacity), fade);
        }

        Vector3KeyFrameAnimation slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Duration = duration;
        slide.DelayTime = delay;
        slide.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        slide.InsertKeyFrame(0, new Vector3(offset, 0));
        slide.InsertKeyFrame(1, Vector3.Zero, decelerate);
        visual.StartAnimation("Translation", slide);
    }

    /// <summary>Stops an entrance and leaves the element at its final state.</summary>
    public static void Settle(UIElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        // "Translation" exists only once enabled; stopping it before that is an invalid argument.
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        Visual visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation(nameof(Visual.Opacity));
        visual.StopAnimation("Translation");
        visual.Opacity = 1;
        visual.Properties.InsertVector3("Translation", Vector3.Zero);
    }

    private static void Attach(UIElement element, bool includeHide, bool shift)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        ElementCompositionPreview.SetImplicitShowAnimation(element, _show);
        if (includeHide)
        {
            ElementCompositionPreview.SetImplicitHideAnimation(element, _hide);
        }

        if (shift)
        {
            ElementCompositionPreview.GetElementVisual(element).ImplicitAnimations = _layout;
        }
    }

    private static void EnsureAnimations(UIElement element)
    {
        if (_compositor is not null)
        {
            return;
        }

        Compositor compositor = ElementCompositionPreview.GetElementVisual(element).Compositor;
        CompositionEasingFunction decelerate = Decelerate(compositor);
        CompositionEasingFunction accelerate = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.7f, 0), new Vector2(1, 0.5f));

        Vector3KeyFrameAnimation shift = compositor.CreateVector3KeyFrameAnimation();
        shift.Target = OffsetKey;
        shift.Duration = MotionSettings.LayoutShiftDuration;
        shift.InsertExpressionKeyFrame(1, "this.FinalValue", decelerate);

        ScalarKeyFrameAnimation showFade = compositor.CreateScalarKeyFrameAnimation();
        showFade.Target = nameof(Visual.Opacity);
        showFade.Duration = MotionSettings.RevealDuration;
        showFade.InsertKeyFrame(0, 0);
        showFade.InsertKeyFrame(1, 1, decelerate);

        Vector3KeyFrameAnimation showSlide = compositor.CreateVector3KeyFrameAnimation();
        showSlide.Target = "Translation";
        showSlide.Duration = MotionSettings.RevealDuration;
        showSlide.InsertKeyFrame(0, new Vector3(0, RevealDistance, 0));
        showSlide.InsertKeyFrame(1, Vector3.Zero, decelerate);

        ScalarKeyFrameAnimation hideFade = compositor.CreateScalarKeyFrameAnimation();
        hideFade.Target = nameof(Visual.Opacity);
        hideFade.Duration = MotionSettings.HideDuration;
        hideFade.InsertKeyFrame(1, 0, accelerate);

        _compositor = compositor;
        _shift = shift;
        _showAnimations = [showFade, showSlide];
        _hideAnimations = [hideFade];
        _layout = compositor.CreateImplicitAnimationCollection();
        _show = compositor.CreateAnimationGroup();
        _hide = compositor.CreateAnimationGroup();
        ApplyActive();
    }

    private static void ApplyActive()
    {
        if (_layout is null || _show is null || _hide is null || _shift is null)
        {
            return;
        }

        _layout.Remove(OffsetKey);

        _show.RemoveAll();
        _hide.RemoveAll();
        if (!IsActive)
        {
            return;
        }

        _layout[OffsetKey] = _shift;
        foreach (CompositionAnimation animation in _showAnimations) _show.Add(animation);
        foreach (CompositionAnimation animation in _hideAnimations) _hide.Add(animation);
    }

    private static CubicBezierEasingFunction Decelerate(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1));
}
