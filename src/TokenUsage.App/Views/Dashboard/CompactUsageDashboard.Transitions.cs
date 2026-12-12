using System.Collections.ObjectModel;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using TokenUsage.App.Controls;
using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.App.ViewModels.Surfaces;
using TokenUsage.Core.Appearance;

namespace TokenUsage.App.Views.Dashboard;

public sealed partial class CompactUsageDashboard
{
    public void CycleVisualizationWithTransition() =>
        SetVisualizationWithTransition(ViewModel.Visualization switch
        {
            DashboardVisualizationMode.List => DashboardVisualizationMode.Donut,
            DashboardVisualizationMode.Donut => DashboardVisualizationMode.Heatmap,
            _ => DashboardVisualizationMode.List,
        });

    private void SetVisualizationWithTransition(DashboardVisualizationMode mode)
    {
        if (mode == ViewModel.Visualization)
        {
            return;
        }

        if (!IsLoaded
            || !ViewModel.IsGlobalScope
            || !MotionSettings.AreAnimationsEnabled())
        {
            CommitVisualization(mode);
            SynchronizeVisualizationImmediately();
            return;
        }

        PlayVisualizationTransition(mode);
    }

    private void PlayVisualizationTransition(DashboardVisualizationMode mode)
    {
        int transitionToken = ++_visualizationTransitionToken;
        _visualizationTransitionStoryboard?.Stop();
        _visualizationTransitionStoryboard = null;

        FrameworkElement target = GetVisualizationContent(mode);
        bool targetWasVisible = target.Visibility == Visibility.Visible;
        FrameworkElement? outgoing = GetDominantOutgoingVisualization(target);
        foreach (FrameworkElement content in GetVisualizationContents())
        {
            bool participates = ReferenceEquals(content, target)
                || ReferenceEquals(content, outgoing);
            content.Visibility = participates ? Visibility.Visible : Visibility.Collapsed;
            content.IsHitTestVisible = ReferenceEquals(content, target);
            if (!participates)
            {
                content.Opacity = 1;
            }
        }

        double startHeight = Math.Max(0, VisualizationTransitionHost.ActualHeight);
        double availableWidth = Math.Max(1, VisualizationTransitionHost.ActualWidth);
        target.Visibility = Visibility.Visible;
        target.Measure(new Windows.Foundation.Size(availableWidth, double.PositiveInfinity));
        double targetHeight = target.DesiredSize.Height;
        if (!double.IsFinite(targetHeight) || targetHeight <= 0)
        {
            CommitVisualization(mode);
            SynchronizeVisualizationImmediately();
            return;
        }

        if (!double.IsFinite(startHeight) || startHeight <= 0)
        {
            startHeight = targetHeight;
        }

        double targetStartOpacity = targetWasVisible
            ? Math.Clamp(target.Opacity, 0, 1)
            : 0;
        target.Opacity = targetStartOpacity;
        VisualizationTransitionHost.Height = startHeight;
        bool shouldShowActivity = mode != DashboardVisualizationMode.Heatmap;
        bool activityWasVisible = ActivitySummaryTransitionHost.Visibility == Visibility.Visible;
        bool activityVisibilityChanges = activityWasVisible != shouldShowActivity;
        double activityStartHeight = activityWasVisible
            ? Math.Max(0, ActivitySummaryTransitionHost.ActualHeight)
            : 0;
        double activityTargetHeight = 0;
        if (activityVisibilityChanges && shouldShowActivity)
        {
            ActivitySummaryTransitionHost.Visibility = Visibility.Visible;
            ActivitySummaryTransitionHost.Height = double.NaN;
            ActivitySummaryTransitionHost.Measure(new Windows.Foundation.Size(
                Math.Max(1, RootStack.ActualWidth),
                double.PositiveInfinity));
            activityTargetHeight = Math.Max(
                0,
                ActivitySummaryTransitionHost.DesiredSize.Height);
        }

        double activityStartOpacity = 0;
        if (activityVisibilityChanges)
        {
            activityStartOpacity = activityWasVisible
                ? Math.Clamp(ActivitySummaryTransitionHost.Opacity, 0, 1)
                : 0;
            ActivitySummaryTransitionHost.Height = activityStartHeight;
            ActivitySummaryTransitionHost.Opacity = activityStartOpacity;
            ActivitySummaryTransitionHost.IsHitTestVisible = shouldShowActivity;
        }

        CommitVisualization(mode);

        var storyboard = new Storyboard();
        if (outgoing is not null && !ReferenceEquals(outgoing, target))
        {
            AddVisualizationOpacityAnimation(
                storyboard,
                outgoing,
                Math.Clamp(outgoing.Opacity, 0, 1),
                0);
        }

        AddVisualizationOpacityAnimation(
            storyboard,
            target,
            targetStartOpacity,
            1);

        DoubleAnimationUsingKeyFrames height = ContentMotion.CreateDecelerateAnimation(
            startHeight, targetHeight, MotionSettings.LayoutResizeDuration, dependent: true);
        Storyboard.SetTarget(height, VisualizationTransitionHost);
        Storyboard.SetTargetProperty(height, nameof(Height));
        storyboard.Children.Add(height);

        if (activityVisibilityChanges)
        {
            DoubleAnimationUsingKeyFrames activityHeight = ContentMotion.CreateDecelerateAnimation(
                activityStartHeight, activityTargetHeight, MotionSettings.LayoutResizeDuration, dependent: true);
            Storyboard.SetTarget(activityHeight, ActivitySummaryTransitionHost);
            Storyboard.SetTargetProperty(activityHeight, nameof(Height));
            storyboard.Children.Add(activityHeight);

            DoubleAnimationUsingKeyFrames activityOpacity = ContentMotion.CreateDecelerateAnimation(
                activityStartOpacity,
                shouldShowActivity ? 1 : 0,
                shouldShowActivity ? MotionSettings.EntranceFadeMinimum : MotionSettings.ExitDuration,
                dependent: false);
            Storyboard.SetTarget(activityOpacity, ActivitySummaryTransitionHost);
            Storyboard.SetTargetProperty(activityOpacity, nameof(Opacity));
            storyboard.Children.Add(activityOpacity);
        }

        storyboard.Completed += (_, _) =>
        {
            if (transitionToken != _visualizationTransitionToken
                || !ReferenceEquals(_visualizationTransitionStoryboard, storyboard))
            {
                return;
            }

            storyboard.Stop();
            _visualizationTransitionStoryboard = null;
            CompleteVisualizationTransition(mode);
        };
        _visualizationTransitionStoryboard = storyboard;
        storyboard.Begin();
    }

    private static void AddVisualizationOpacityAnimation(
        Storyboard storyboard,
        FrameworkElement target,
        double from,
        double to)
    {
        DoubleAnimationUsingKeyFrames opacity = ContentMotion.CreateDecelerateAnimation(
            from, to, to > from ? MotionSettings.EntranceFadeMinimum : MotionSettings.ExitDuration, dependent: false);
        Storyboard.SetTarget(opacity, target);
        Storyboard.SetTargetProperty(opacity, nameof(Opacity));
        storyboard.Children.Add(opacity);
    }

    private Border? GetDominantOutgoingVisualization(FrameworkElement target) =>
        GetVisualizationContents()
            .Where(content => content.Visibility == Visibility.Visible
                && !ReferenceEquals(content, target))
            .OrderByDescending(content => content.Opacity)
            .FirstOrDefault();

    private void CompleteVisualizationTransition(DashboardVisualizationMode mode)
    {
        FrameworkElement target = GetVisualizationContent(mode);
        foreach (FrameworkElement content in GetVisualizationContents())
        {
            bool isTarget = ReferenceEquals(content, target);
            content.Opacity = 1;
            content.Visibility = isTarget ? Visibility.Visible : Visibility.Collapsed;
            content.IsHitTestVisible = isTarget;
        }

        VisualizationTransitionHost.Height = double.NaN;
        GlobalSpendBar.Visibility = mode == DashboardVisualizationMode.List ? Visibility.Visible : Visibility.Collapsed;
        bool shouldShowActivity = mode != DashboardVisualizationMode.Heatmap;
        ActivitySummaryTransitionHost.Height = shouldShowActivity ? double.NaN : 0;
        ActivitySummaryTransitionHost.Opacity = shouldShowActivity ? 1 : 0;
        ActivitySummaryTransitionHost.Visibility = shouldShowActivity
            ? Visibility.Visible
            : Visibility.Collapsed;
        ActivitySummaryTransitionHost.IsHitTestVisible = shouldShowActivity;
        UpdateVisualizationClip(
            VisualizationTransitionHost.ActualWidth,
            VisualizationTransitionHost.ActualHeight);
        UpdateActivitySummaryClip(
            ActivitySummaryTransitionHost.ActualWidth,
            ActivitySummaryTransitionHost.ActualHeight);
        LayoutAnimationProgressed?.Invoke(this, EventArgs.Empty);
    }

    private void CommitVisualization(DashboardVisualizationMode mode)
    {
        _suppressVisualizationPropertyTransition = true;
        try
        {
            ViewModel.SetVisualization(mode);
        }
        finally
        {
            _suppressVisualizationPropertyTransition = false;
        }
    }

    private Border GetVisualizationContent(DashboardVisualizationMode mode) => mode switch
    {
        DashboardVisualizationMode.List => ListVisualizationContent,
        DashboardVisualizationMode.Donut => DonutVisualizationContent,
        _ => HeatmapVisualizationContent,
    };

    private Border[] GetVisualizationContents() =>
        [ListVisualizationContent, DonutVisualizationContent, HeatmapVisualizationContent];

    private void SynchronizeVisualizationImmediately()
    {
        _visualizationTransitionToken++;
        _visualizationTransitionStoryboard?.Stop();
        _visualizationTransitionStoryboard = null;
        CompleteVisualizationTransition(ViewModel.Visualization);
    }

    private void OnVisualizationTransitionHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateVisualizationClip(e.NewSize.Width, e.NewSize.Height);
        if (_visualizationTransitionStoryboard is not null)
        {
            LayoutAnimationProgressed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void UpdateVisualizationClip(double width, double height) =>
        VisualizationTransitionClip.Rect = new Windows.Foundation.Rect(
            0,
            0,
            Math.Max(0, width),
            Math.Max(0, height));

    private void OnActivitySummaryTransitionHostSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateActivitySummaryClip(e.NewSize.Width, e.NewSize.Height);

    private void UpdateActivitySummaryClip(double width, double height) =>
        ActivitySummaryTransitionClip.Rect = new Windows.Foundation.Rect(
            0,
            0,
            Math.Max(0, width),
            Math.Max(0, height));

    /// <summary>
    /// Plays the first-open reveal with the window's first frame: the period selector, totals,
    /// the chosen visualization and limits in the global scope, or the provider card and its
    /// limits in a provider scope, one group per card, rising from below. It starts compositor
    /// animations and nothing else, so the first frame is not delayed and already shows the
    /// data in place, faint. A group cut off by a short screen animates unseen, at no cost.
    /// </summary>
    internal bool PlayDataReveal() =>
        DataReveal.PlayFirst(
            GetRevealRoots(includeChrome: true),
            this,
            new Vector2(0, MotionSettings.StaggerOffset),
            MotionSettings.RevealFromOpacity);

    private IEnumerable<UIElement> GetRevealRoots(bool includeChrome)
    {
        if (ViewModel.IsProviderScope)
        {
            if (includeChrome)
            {
                foreach (UIElement chrome in ProviderScopeStack.Children.Take(2)) yield return chrome;
            }

            foreach (UIElement content in GetProviderContentTargets()) yield return content;
            if (ProviderLimitsRevealHost.Visibility == Visibility.Visible && double.IsNaN(ProviderLimitsRevealHost.Height))
            {
                yield return ProviderLimitsStack;
            }

            yield break;
        }

        if (ActivitySummaryTransitionHost.Visibility == Visibility.Visible)
        {
            if (includeChrome) yield return PeriodSelectorHost;
            yield return HeroTotalsGrid;
            if (GlobalSpendBar.Visibility == Visibility.Visible) yield return GlobalSpendBar;
        }

        foreach (UIElement item in GetVisualizationRevealRoots()) yield return item;
        if (includeChrome && GlobalLimitsCard.Visibility == Visibility.Visible)
        {
            yield return GlobalLimitsStack;
        }
    }

    // The card frames stay; their content arrives as one group. The donut and its legend
    // arrive apart, so the legend follows the sweep.
    private IEnumerable<UIElement> GetVisualizationRevealRoots()
    {
        Border content = GetVisualizationContent(ViewModel.Visualization);
        if (content.Child is not StackPanel stack) yield break;
        if (ReferenceEquals(content, DonutVisualizationContent))
        {
            yield return stack.Children[0];
            yield return GlobalSpendDonut;
            yield return SpendProviderRepeater;
            yield break;
        }

        yield return stack;
    }

    private FrameworkElement[] GetProviderContentTargets() =>
        [ProviderIdentityContent, ProviderMetricsContent, ProviderTrendContent];

    private FrameworkElement RevealViewport => XamlRoot?.Content as FrameworkElement ?? this;

    /// <summary>
    /// Swaps data in place: <paramref name="commit"/> replaces the values at once, and the new
    /// items reveal in a stagger from the side of <paramref name="direction"/>, starting
    /// partly visible so the swap never shows an empty card. Input is never blocked.
    /// </summary>
    private void SwapContentWithReveal(Action commit, Func<IEnumerable<UIElement>> revealRoots, int direction)
    {
        _contentSwapToken++;
        commit();
        if (!ContentMotion.CanAnimate(this))
        {
            return;
        }

        UpdateLayout();
        _ = DataReveal.Play(
            revealRoots(),
            RevealViewport,
            new Vector2(MotionSettings.StaggerOffset * direction, 0),
            MotionSettings.RevealFromOpacity);
    }

    /// <summary>
    /// Moves between the global and a provider scope: the scope that leaves fades and drifts
    /// on its own exit while the next one fades in over it. A provider's card then reveals in a
    /// stagger from the right; the global scope slides back in from the left.
    /// </summary>
    private void SwitchScopeWithMotion(Action commit, bool toProvider)
    {
        _contentSwapToken++;
        if (toProvider)
        {
            ContentMotion.SetViewEntrance(ProviderScopeStack, Vector2.Zero);
        }
        else
        {
            ContentMotion.SetViewEntrance(RootStack, new Vector2((float)-MotionSettings.ViewTransitionOffset, 0));
        }

        commit();
        if (!toProvider || !ContentMotion.CanAnimate(this))
        {
            return;
        }

        UpdateLayout();
        _ = DataReveal.Play(
            GetRevealRoots(includeChrome: true),
            RevealViewport,
            new Vector2(MotionSettings.StaggerOffset, 0));
    }

    private void CancelContentTransitions()
    {
        _contentSwapToken++;
        StopProviderLimitsTransition();
        DataReveal.CompleteAll(XamlRoot);
    }

    private void PlayProviderLimitsTransition(bool shouldShow)
    {
        StopProviderLimitsTransition();
        // A data refresh while the flyout is hidden settles without motion.
        if (!MotionSettings.AreAnimationsEnabled() || !ContentMotion.CanAnimate(this))
        {
            SynchronizeProviderLimitsImmediately();
            return;
        }

        if (shouldShow)
        {
            PlayProviderLimitsReveal();
            return;
        }

        PlayProviderLimitsCollapse();
    }

    private void PlayProviderLimitsReveal()
    {
        bool wasVisible = ProviderLimitsRevealHost.Visibility == Visibility.Visible
            && ProviderLimitsRevealHost.ActualHeight > 0;
        if (wasVisible && double.IsNaN(ProviderLimitsRevealHost.Height))
        {
            ProviderLimitsRevealHost.Opacity = 1;
            ProviderLimitsRevealHost.IsHitTestVisible = true;
            return;
        }

        ProviderLimitsRevealHost.Visibility = Visibility.Visible;
        ProviderLimitsRevealHost.Height = double.NaN;
        double availableWidth = Math.Max(1, ProviderDetailStack.ActualWidth);
        ProviderLimitsRevealHost.Measure(new Windows.Foundation.Size(
            availableWidth,
            double.PositiveInfinity));
        double targetHeight = ProviderLimitsRevealHost.DesiredSize.Height;
        if (!double.IsFinite(targetHeight) || targetHeight <= 0)
        {
            SynchronizeProviderLimitsImmediately();
            return;
        }

        double startHeight = !wasVisible
            ? 0
            : Math.Min(ProviderLimitsRevealHost.ActualHeight, targetHeight);
        double startOpacity = !wasVisible
            ? 0
            : Math.Clamp(ProviderLimitsRevealHost.Opacity, 0, 1);
        ProviderLimitsRevealHost.Height = startHeight;
        ProviderLimitsRevealHost.Opacity = startOpacity;
        ProviderLimitsRevealHost.IsHitTestVisible = false;
        StartProviderLimitsStoryboard(
            startHeight,
            targetHeight,
            startOpacity,
            1,
            expanding: true);
    }

    private void PlayProviderLimitsCollapse()
    {
        if (ProviderLimitsRevealHost.Visibility != Visibility.Visible)
        {
            SynchronizeProviderLimitsImmediately();
            return;
        }

        double startHeight = ProviderLimitsRevealHost.ActualHeight;
        if (!double.IsFinite(startHeight) || startHeight <= 0)
        {
            SynchronizeProviderLimitsImmediately();
            return;
        }

        ProviderLimitsRevealHost.Height = startHeight;
        ProviderLimitsRevealHost.IsHitTestVisible = false;
        StartProviderLimitsStoryboard(
            startHeight,
            0,
            Math.Clamp(ProviderLimitsRevealHost.Opacity, 0, 1),
            0,
            expanding: false);
    }

    private void StartProviderLimitsStoryboard(
        double fromHeight,
        double toHeight,
        double fromOpacity,
        double toOpacity,
        bool expanding)
    {
        int transitionToken = ++_providerLimitsTransitionToken;
        _isProviderLimitsHeightAnimating = true;
        DoubleAnimationUsingKeyFrames height = ContentMotion.CreateDecelerateAnimation(
            fromHeight, toHeight, MotionSettings.LayoutResizeDuration, dependent: true);
        DoubleAnimationUsingKeyFrames opacity = ContentMotion.CreateDecelerateAnimation(
            fromOpacity, toOpacity, expanding ? MotionSettings.EntranceFadeMinimum : MotionSettings.ExitDuration, dependent: false);
        Storyboard.SetTarget(height, ProviderLimitsRevealHost);
        Storyboard.SetTargetProperty(height, nameof(Height));
        Storyboard.SetTarget(opacity, ProviderLimitsRevealHost);
        Storyboard.SetTargetProperty(opacity, nameof(Opacity));

        var storyboard = new Storyboard();
        storyboard.Children.Add(height);
        storyboard.Children.Add(opacity);
        storyboard.Completed += (_, _) =>
        {
            if (transitionToken != _providerLimitsTransitionToken
                || !ReferenceEquals(_providerLimitsStoryboard, storyboard))
            {
                return;
            }

            storyboard.Stop();
            _providerLimitsStoryboard = null;
            _isProviderLimitsHeightAnimating = false;
            ProviderLimitsRevealHost.Height = expanding ? double.NaN : 0;
            ProviderLimitsRevealHost.Opacity = expanding ? 1 : 0;
            ProviderLimitsRevealHost.Visibility = expanding
                ? Visibility.Visible
                : Visibility.Collapsed;
            ProviderLimitsRevealHost.IsHitTestVisible = expanding;
            UpdateProviderLimitsClip(
                ProviderLimitsRevealHost.ActualWidth,
                ProviderLimitsRevealHost.ActualHeight);
            LayoutAnimationProgressed?.Invoke(this, EventArgs.Empty);
        };
        _providerLimitsStoryboard = storyboard;
        storyboard.Begin();
    }

    private void StopProviderLimitsTransition()
    {
        _providerLimitsTransitionToken++;
        _providerLimitsStoryboard?.Stop();
        _providerLimitsStoryboard = null;
        _isProviderLimitsHeightAnimating = false;
    }

    private void SynchronizeProviderLimitsImmediately()
    {
        StopProviderLimitsTransition();
        bool shouldShow = _viewModel?.SelectedProviderHasLimits == true;
        ProviderLimitsRevealHost.Height = shouldShow ? double.NaN : 0;
        ProviderLimitsRevealHost.Opacity = shouldShow ? 1 : 0;
        ProviderLimitsRevealHost.Visibility = shouldShow
            ? Visibility.Visible
            : Visibility.Collapsed;
        ProviderLimitsRevealHost.IsHitTestVisible = shouldShow;
        UpdateProviderLimitsClip(
            ProviderLimitsRevealHost.ActualWidth,
            ProviderLimitsRevealHost.ActualHeight);
    }

    private void OnProviderLimitsRevealHostSizeChanged(
        object sender,
        SizeChangedEventArgs e)
    {
        UpdateProviderLimitsClip(e.NewSize.Width, e.NewSize.Height);
        if (_isProviderLimitsHeightAnimating)
        {
            LayoutAnimationProgressed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void UpdateProviderLimitsClip(double width, double height) =>
        ProviderLimitsClip.Rect = new Windows.Foundation.Rect(
            0,
            0,
            Math.Max(0, width),
            Math.Max(0, height));
}
