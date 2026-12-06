using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace TokenUsage.App.Controls;

/// <summary>
/// Shared Fluent motion for content that appears, leaves or moves inside the flyout and the
/// report. Explicit entrances move on the entrance spring; implicit show and layout motion
/// and all opacity follow the Fluent decelerate and accelerate curves. It uses composition implicit animations for rows that show, hide or shift, and
/// for whole views that leave while the next one arrives, so the two overlap. All of it
/// stays off while <see cref="IsActive"/> is false: the change still happens, only without
/// motion. Every animation runs on the compositor, off the UI thread.
/// </summary>
internal static partial class ContentMotion
{
    private const string OffsetKey = "Offset";
    private const string TranslationKey = "Translation";

    private static Compositor? _compositor;
    private static XamlRoot? _flyoutRoot;
    private static ImplicitAnimationCollection? _layout;
    private static Vector3KeyFrameAnimation? _shift;
    private static CompositionAnimationGroup? _show;
    private static CompositionAnimationGroup? _hide;
    private static CompositionAnimation[] _showAnimations = [];
    private static CompositionAnimation[] _hideAnimations = [];
    private static readonly Dictionary<int, CompositionAnimationGroup> ViewExits = [];
    private static readonly List<(UIElement View, int Direction)> ViewExitTargets = [];
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _hideResume;

    /// <summary>
    /// True while the window is visible and Windows animation effects are on. Implicit
    /// motion runs only then; a hidden flyout never animates. UI thread only.
    /// </summary>
    public static bool IsActive { get; private set; }

    /// <summary>Raised after <see cref="IsActive"/> changes. UI thread only.</summary>
    public static event EventHandler? ActiveChanged;

    /// <summary>Turns the shared implicit motion on or off for every attached element.</summary>
    public static void SetActive(bool active)
    {
        if (IsActive == active)
        {
            return;
        }

        IsActive = active;
        ApplyActive();
        if (!active)
        {
            _hideResume?.Stop();
            // A hidden flyout keeps nothing half way: items, numbers and charts land now.
            DataReveal.CompleteAll(_flyoutRoot);
        }

        ActiveChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Identifies the flyout, whose motion follows <see cref="IsActive"/>; other windows animate while shown.</summary>
    public static void RegisterFlyoutRoot(XamlRoot root) => _flyoutRoot = root;

    /// <summary>
    /// True when <paramref name="element"/> may animate now: Windows animation effects are on,
    /// nothing is being captured, and a flyout element only while the flyout is visible.
    /// </summary>
    public static bool CanAnimate(UIElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!MotionSettings.AreAnimationsEnabled())
        {
            return false;
        }

        XamlRoot? root = element.XamlRoot;
        return root is not null && (!ReferenceEquals(root, _flyoutRoot) || IsActive);
    }

    /// <summary>
    /// Holds back the row fade while a whole view collapses, such as a navigation, a tab or a
    /// scope switch. The view leaves with its own exit (<see cref="SetViewExit"/>); its rows
    /// fading as well would only make it vanish faster than the view's own exit.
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

        _hideResume.Interval = MotionSettings.ExitDuration + TimeSpan.FromMilliseconds(50);
        _hideResume.Stop();
        _hideResume.Start();
    }

    /// <summary>
    /// Gives the logical children of <paramref name="root"/> a reveal when they become
    /// visible, a fade when they collapse and, inside stacked panels, a glide when a
    /// neighbor changes their place. Items hosts and control templates are skipped, so long
    /// lists keep plain layout.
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

    /// <summary>Lets an element glide to its new place when layout moves it.</summary>
    public static void AttachShift(UIElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        EnsureAnimations(element);
        ElementCompositionPreview.GetElementVisual(element).ImplicitAnimations = _layout;
    }

    /// <summary>
    /// Slides <paramref name="element"/> in on the entrance spring from <paramref name="offset"/>
    /// while it fades in from <paramref name="fromOpacity"/>; a null opacity slides only, for
    /// content whose fade another transition owns. Without motion, or inside a hidden flyout
    /// (<paramref name="inFlyout"/> while not <see cref="IsActive"/>), it settles at once.
    /// Input is never blocked: the element is hit-testable during the whole entrance. The fade
    /// lasts <paramref name="fade"/>, or by default a length that grows with the distance. With
    /// <paramref name="slide"/>, the slide runs that long on the decelerate curve instead of the
    /// spring, so a stagger of several groups ends at a known time.
    /// </summary>
    public static void PlayEntrance(
        UIElement element,
        Vector2 offset,
        float? fromOpacity = 0,
        bool inFlyout = true,
        TimeSpan delay = default,
        TimeSpan? fade = null,
        TimeSpan? slide = null)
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

        if (fromOpacity is { } opacity)
        {
            ScalarKeyFrameAnimation fadeIn = compositor.CreateScalarKeyFrameAnimation();
            fadeIn.Duration = fade ?? MotionSettings.EntranceFade(offset.Length());
            fadeIn.DelayTime = delay;
            fadeIn.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            fadeIn.InsertKeyFrame(0, opacity);
            fadeIn.InsertKeyFrame(1, 1, Decelerate(compositor));
            visual.StartAnimation(nameof(Visual.Opacity), fadeIn);
        }

        if (slide is { } length)
        {
            Vector3KeyFrameAnimation glide = CreateImplicitSlide(compositor, new Vector3(offset, 0), length);
            glide.DelayTime = delay;
            glide.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            visual.StartAnimation(TranslationKey, glide);
            return;
        }

        SpringVector3NaturalMotionAnimation spring = CreateEntranceSpring(compositor);
        spring.InitialValue = new Vector3(offset, 0);
        spring.FinalValue = Vector3.Zero;
        spring.DelayTime = delay;
        spring.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation(TranslationKey, spring);
    }

    /// <summary>Stops an entrance and leaves the element at its final state.</summary>
    public static void Settle(UIElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        // "Translation" exists only once enabled; stopping it before that is an invalid argument.
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        Visual visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation(nameof(Visual.Opacity));
        visual.StopAnimation(TranslationKey);
        visual.Opacity = 1;
        visual.Properties.InsertVector3(TranslationKey, Vector3.Zero);
    }

    internal static CubicBezierEasingFunction Decelerate(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(MotionSettings.DecelerateStart, MotionSettings.DecelerateEnd);

    internal static CubicBezierEasingFunction Accelerate(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(MotionSettings.AccelerateStart, MotionSettings.AccelerateEnd);

    private static SpringVector3NaturalMotionAnimation CreateEntranceSpring(Compositor compositor)
    {
        SpringVector3NaturalMotionAnimation spring = compositor.CreateSpringVector3Animation();
        spring.DampingRatio = MotionSettings.EntranceDampingRatio;
        spring.Period = MotionSettings.EntrancePeriod;
        return spring;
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

        // Rows glide from their old place to the offset layout assigned.
        Vector3KeyFrameAnimation shift = compositor.CreateVector3KeyFrameAnimation();
        shift.Target = OffsetKey;
        shift.Duration = MotionSettings.LayoutShiftDuration;
        shift.InsertExpressionKeyFrame(1, "this.FinalValue", Decelerate(compositor));

        ScalarKeyFrameAnimation showFade = compositor.CreateScalarKeyFrameAnimation();
        showFade.Target = nameof(Visual.Opacity);
        showFade.Duration = MotionSettings.EntranceFade(MotionSettings.RevealDistance);
        showFade.InsertKeyFrame(0, 0);
        showFade.InsertKeyFrame(1, 1, Decelerate(compositor));

        Vector3KeyFrameAnimation showSlide = CreateImplicitSlide(
            compositor, new Vector3(0, MotionSettings.RevealDistance, 0), showFade.Duration);

        ScalarKeyFrameAnimation hideFade = compositor.CreateScalarKeyFrameAnimation();
        hideFade.Target = nameof(Visual.Opacity);
        hideFade.Duration = MotionSettings.ExitDuration;
        hideFade.InsertKeyFrame(1, 0, Accelerate(compositor));

        _compositor = compositor;
        _shift = shift;
        _showAnimations = [showFade, showSlide];
        _hideAnimations = [hideFade];
        _layout = compositor.CreateImplicitAnimationCollection();
        _show = compositor.CreateAnimationGroup();
        _hide = compositor.CreateAnimationGroup();
        CreateViewExits(compositor);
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
        foreach ((UIElement view, int direction) in ViewExitTargets)
        {
            ElementCompositionPreview.SetImplicitHideAnimation(view, IsActive ? ViewExits[direction] : null);
        }

        if (!IsActive)
        {
            return;
        }

        _layout[OffsetKey] = _shift;
        foreach (CompositionAnimation animation in _showAnimations) _show.Add(animation);
        foreach (CompositionAnimation animation in _hideAnimations) _hide.Add(animation);
    }
}
