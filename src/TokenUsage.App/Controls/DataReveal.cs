using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace TokenUsage.App.Controls;

/// <summary>
/// Staggered reveal for data on first open, a period change or a provider change. Each
/// visible group (a card's content, the totals, a chart) slides a short distance on the
/// decelerate curve while it fades in, its neighbor 28 ms behind, with the step tightened past
/// eight groups so the last one starts by 200 ms. Inside each group, meters, weekly bars, the
/// donut, the heatmap and the trend chart play their own entrance at the group's delay; in the
/// report's first reveal, numbers set in the numeric face also count up to their value. Groups
/// outside the viewport are left alone. The slides and fades run on the compositor; only the
/// count-up touches the UI thread, and only while it runs.
/// </summary>
internal static partial class DataReveal
{
    private static readonly List<UIElement> Started = [];
    private static readonly List<CountUp> Counts = [];
    private static bool _rendering;

    /// <summary>
    /// Reveals the visible <paramref name="groups"/>, the first data a window shows, without
    /// measuring or walking anything: the slides and fades go to the compositor with the next
    /// frame, so that frame already draws the data in place, faint and offset, and a busy UI
    /// thread cannot hold the reveal back. Numbers, meters and charts inside stay as they are.
    /// Returns false, changing nothing, when motion is off for this window.
    /// </summary>
    public static bool PlayFirst(IEnumerable<UIElement> groups, UIElement owner, Vector2 offset, float fromOpacity)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(owner);
        return ContentMotion.CanAnimate(owner)
            && Stagger(groups.Where(group => group.Visibility == Visibility.Visible).ToList(), offset, fromOpacity, inner: false);
    }

    /// <summary>
    /// Reveals the <paramref name="groups"/> that intersect <paramref name="viewport"/>, one
    /// group each, and lands the others at once. Meters and charts inside each group play their
    /// own entrance at the group's delay; numbers count up only with <paramref name="countNumbers"/>,
    /// since a count rewrites text on the UI thread every frame. Returns false, changing nothing,
    /// when motion is off for this window.
    /// </summary>
    public static bool Play(
        IEnumerable<UIElement> groups,
        FrameworkElement viewport,
        Vector2 offset,
        float fromOpacity = 0,
        bool countNumbers = false)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(viewport);
        if (!ContentMotion.CanAnimate(viewport))
        {
            return false;
        }

        var bounds = new Rect(0, 0, viewport.ActualWidth, viewport.ActualHeight);
        var items = new List<UIElement>();
        foreach (UIElement group in groups)
        {
            if (Intersects(group, viewport, bounds)) items.Add(group);
            else ContentMotion.Settle(group);
        }

        return Stagger(items, offset, fromOpacity, inner: true, countNumbers);
    }

    private static bool Stagger(List<UIElement> items, Vector2 offset, float fromOpacity, bool inner, bool countNumbers = false)
    {
        Started.RemoveAll(item => item.XamlRoot is null);

        double step = items.Count <= 1
            ? 0
            : Math.Min(
                MotionSettings.StaggerStep.TotalMilliseconds,
                MotionSettings.StaggerLastStart.TotalMilliseconds / (items.Count - 1));
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int index = 0; index < items.Count; index++)
        {
            TimeSpan delay = TimeSpan.FromMilliseconds(index * step);
            UIElement item = items[index];
            switch (item)
            {
                // The heatmap and the donut draw their own wave and sweep; the card stays put.
                case UsageHeatmap heatmap when inner:
                    heatmap.PlayWave(delay);
                    break;
                case SpendDonutChart donut when inner:
                    donut.PlayReveal(delay);
                    break;
                default:
                    ContentMotion.PlayEntrance(item, offset, fromOpacity, inFlyout: false, delay, MotionSettings.StaggerFade, MotionSettings.StaggerSlide);
                    if (inner) StartInner(item, delay, start, countNumbers);
                    break;
            }

            if (!Started.Contains(item)) Started.Add(item);
        }

        if (Counts.Count > 0 && !_rendering)
        {
            _rendering = true;
            CompositionTarget.Rendering += OnRendering;
        }

        return true;
    }

    /// <summary>
    /// Lands every reveal in <paramref name="root"/> (or every window, when null) at its final
    /// state: items in place, numbers at their value, meters and charts full.
    /// </summary>
    public static void CompleteAll(XamlRoot? root)
    {
        for (int index = Started.Count - 1; index >= 0; index--)
        {
            UIElement item = Started[index];
            if (root is not null && item.XamlRoot is not null && !ReferenceEquals(item.XamlRoot, root))
            {
                continue;
            }

            Started.RemoveAt(index);
            // A first-open reveal moves charts as plain groups; any group may be mid-slide.
            ContentMotion.Settle(item);
            switch (item)
            {
                case UsageHeatmap heatmap:
                    heatmap.FinishReveal();
                    break;
                case SpendDonutChart donut:
                    donut.FinishReveal();
                    break;
                default:
                    FinishInner(item);
                    break;
            }
        }

        for (int index = Counts.Count - 1; index >= 0; index--)
        {
            CountUp count = Counts[index];
            if (root is null || count.Root is null || ReferenceEquals(count.Root, root))
            {
                count.Finish();
                Counts.RemoveAt(index);
            }
        }

        StopRenderingWhenIdle();
    }

    private static bool Intersects(UIElement item, FrameworkElement viewport, Rect bounds)
    {
        if (item.Visibility != Visibility.Visible || item.ActualSize.Y <= 0)
        {
            return false;
        }

        try
        {
            Rect place = item.TransformToVisual(viewport).TransformBounds(
                new Rect(0, 0, item.ActualSize.X, item.ActualSize.Y));
            return place.Bottom > bounds.Top && place.Top < bounds.Bottom;
        }
        catch (ArgumentException)
        {
            // Not in the same tree any more.
            return false;
        }
    }

    // Charts, meters and numbers in an item, the item itself included, start with it.
    private static void StartInner(DependencyObject node, TimeSpan delay, long start, bool countNumbers)
    {
        switch (node)
        {
            case QuotaMeter meter:
                meter.PlayReveal(delay);
                return;
            case WeeklyUsageBars bars:
                bars.PlayGrow(delay);
                return;
            case UsageTrendChart chart:
                chart.PlayEntrance(delay);
                return;
            case SpendDonutChart donut:
                donut.PlayReveal(delay);
                return;
            case UsageHeatmap heatmap:
                heatmap.PlayWave(delay);
                return;
            case TextBlock text:
                if (countNumbers) StartCount(text, delay, start);
                return;
        }

        int children = VisualTreeHelper.GetChildrenCount(node);
        for (int index = 0; index < children; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(node, index);
            if (child is UIElement { Visibility: Visibility.Visible })
            {
                StartInner(child, delay, start, countNumbers);
            }
        }
    }

    private static void FinishInner(DependencyObject node)
    {
        switch (node)
        {
            case QuotaMeter meter:
                meter.Settle();
                return;
            case WeeklyUsageBars bars:
                bars.FinishGrow();
                return;
            case UsageTrendChart chart:
                chart.FinishReveal();
                return;
            case SpendDonutChart donut:
                donut.FinishReveal();
                return;
            case UsageHeatmap heatmap:
                heatmap.FinishReveal();
                return;
        }

        int children = VisualTreeHelper.GetChildrenCount(node);
        for (int index = 0; index < children; index++)
        {
            FinishInner(VisualTreeHelper.GetChild(node, index));
        }
    }

    // Values are set in the numeric face (Consolas) everywhere in the app; labels are not.
    private static bool IsNumericFace(FontFamily? family) =>
        family?.Source?.Contains("Consolas", StringComparison.OrdinalIgnoreCase) == true;

    private static void StartCount(TextBlock text, TimeSpan delay, long start)
    {
        // A plain numeric text counts as a whole; a value with a unit run counts only its number run.
        if (text.Inlines.Count <= 1 && IsNumericFace(text.FontFamily))
        {
            Add(new CountUp(text, text.XamlRoot, delay, start));
            return;
        }

        foreach (Inline inline in text.Inlines)
        {
            if (inline is Run run && IsNumericFace(run.FontFamily))
            {
                Add(new CountUp(run, text.XamlRoot, delay, start));
            }
        }

        static void Add(CountUp count)
        {
            if (!count.IsCountable)
            {
                return;
            }

            Counts.RemoveAll(other => ReferenceEquals(other.Target, count.Target));
            count.Write(0);
            Counts.Add(count);
        }
    }

    private static void OnRendering(object? sender, object e)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int index = Counts.Count - 1; index >= 0; index--)
        {
            if (Counts[index].Advance(now))
            {
                Counts.RemoveAt(index);
            }
        }

        StopRenderingWhenIdle();
    }

    private static void StopRenderingWhenIdle()
    {
        if (Counts.Count == 0 && _rendering)
        {
            _rendering = false;
            CompositionTarget.Rendering -= OnRendering;
        }
    }
}
