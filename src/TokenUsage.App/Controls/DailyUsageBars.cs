using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using TokenUsage.App.ViewModels.Dashboard;

namespace TokenUsage.App.Controls;

public sealed class DailyUsageBars : Canvas
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(DashboardProviderSummary), typeof(DailyUsageBars),
        new PropertyMetadata(null, (element, _) => ((DailyUsageBars)element).Redraw()));

    /// <summary>The series each provider's bars last showed. UI thread only; one entry per provider.</summary>
    private static readonly Dictionary<string, long?[]> ShownTrendByProvider = new(StringComparer.Ordinal);
    private bool _trendChanged;

    public DashboardProviderSummary? Data
    {
        get => (DashboardProviderSummary?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>
    /// Raises the bars from their baseline after <paramref name="delay"/>, as part of a data
    /// reveal. Bars that still show the same series stay as they are.
    /// </summary>
    internal void PlayGrow(TimeSpan delay)
    {
        if (Children.Count == 0 || !_trendChanged || !ContentMotion.CanAnimate(this)) return;
        _trendChanged = false;
        Visual visual = ElementCompositionPreview.GetElementVisual(this);
        visual.CenterPoint = new Vector3(0, (float)Height, 0);
        ScalarKeyFrameAnimation grow = visual.Compositor.CreateScalarKeyFrameAnimation();
        grow.Duration = MotionSettings.DailyBarsGrowDuration;
        grow.DelayTime = delay;
        grow.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        grow.InsertKeyFrame(0, 0);
        grow.InsertKeyFrame(1, 1, ContentMotion.Decelerate(visual.Compositor));
        visual.StartAnimation("Scale.Y", grow);
    }

    internal void FinishGrow()
    {
        Visual visual = ElementCompositionPreview.GetElementVisual(this);
        visual.StopAnimation("Scale.Y");
        visual.Scale = Vector3.One;
    }

    private void Redraw()
    {
        Children.Clear();
        long?[] tokens = Data?.DailyTokens.ToArray() ?? [];
        // Bars grow only to show new data; a recreated row (a period change rebuilds them) stays still.
        string key = Data?.ProviderId ?? string.Empty;
        _trendChanged = ShownTrendByProvider.TryGetValue(key, out long?[]? shown) && !tokens.SequenceEqual(shown);
        ShownTrendByProvider[key] = tokens;
        bool hasTrend = Data is { DailyTokens.Count: > 1 };
        Visibility = hasTrend ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(this, Data?.TrendTooltip is { } trend ? InfoTooltip.CreateToolTip(trend) : null);
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Content);
        AutomationProperties.SetName(this, Data?.TrendDetail ?? string.Empty);
        if (!hasTrend || Data is not { } provider) return;

        bool dense = tokens.Length > 7;
        double barWidth = dense ? 1.25 : 3.5;
        double step = dense ? 2 : 6.5;
        Height = 16;
        Width = provider.DailyTokens.Count * step - (step - barWidth);
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        long peak = Math.Max(provider.DailyTokens.Max() ?? 0, 1);
        var fill = new SolidColorBrush(ProviderColorPalette.Parse(provider.ColorHex));
        for (int index = 0; index < provider.DailyTokens.Count; index++)
        {
            long? value = provider.DailyTokens[index];
            var bar = new Border
            {
                Width = barWidth,
                Height = value.HasValue ? Math.Max(3.5, Height * value.Value / peak) : 1.5,
                Background = fill,
                Opacity = value.HasValue ? 1 : 0.26,
                CornerRadius = new CornerRadius(barWidth / 2),
            };
            SetLeft(bar, index * step);
            SetTop(bar, Height - bar.Height);
            Children.Add(bar);
        }
    }
}
