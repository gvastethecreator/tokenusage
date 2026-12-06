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

public sealed class WeeklyUsageBars : Canvas
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(DashboardProviderSummary), typeof(WeeklyUsageBars),
        new PropertyMetadata(null, (element, _) => ((WeeklyUsageBars)element).Redraw()));

    /// <summary>The week each provider's bars last showed. UI thread only; one entry per provider.</summary>
    private static readonly Dictionary<string, long?[]> ShownWeekByProvider = new(StringComparer.Ordinal);
    private bool _weekChanged;

    public DashboardProviderSummary? Data
    {
        get => (DashboardProviderSummary?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>
    /// Rises the week's bars from their baseline after <paramref name="delay"/>, as part of a data
    /// reveal. Bars that still show the week they showed before (a period change) stay as they are.
    /// </summary>
    internal void PlayGrow(TimeSpan delay)
    {
        if (Children.Count == 0 || !_weekChanged || !ContentMotion.CanAnimate(this)) return;
        _weekChanged = false;
        Visual visual = ElementCompositionPreview.GetElementVisual(this);
        visual.CenterPoint = new Vector3(0, (float)Height, 0);
        ScalarKeyFrameAnimation grow = visual.Compositor.CreateScalarKeyFrameAnimation();
        grow.Duration = MotionSettings.WeeklyBarsGrowDuration;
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
        long?[] tokens = Data?.WeekTokens.ToArray() ?? [];
        // Bars grow only to show a new week; a recreated row (a period change rebuilds them) stays still.
        string key = Data?.ProviderId ?? string.Empty;
        _weekChanged = ShownWeekByProvider.TryGetValue(key, out long?[]? shown) && !tokens.SequenceEqual(shown);
        ShownWeekByProvider[key] = tokens;
        bool hasWeek = Data is { WeekTokens.Count: > 0 };
        Visibility = hasWeek ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(this, Data?.WeekTooltip is { } week ? InfoTooltip.CreateToolTip(week) : null);
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Content);
        AutomationProperties.SetName(this, Data?.WeekDetail ?? string.Empty);
        if (!hasWeek || Data is not { } provider) return;

        const double BarWidth = 3.5, Step = 6.5;
        Height = 16;
        Width = provider.WeekTokens.Count * Step - (Step - BarWidth);
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        long peak = Math.Max(provider.WeekTokens.Max() ?? 0, 1);
        var fill = new SolidColorBrush(ProviderColorPalette.Parse(provider.ColorHex));
        for (int index = 0; index < provider.WeekTokens.Count; index++)
        {
            long? value = provider.WeekTokens[index];
            var bar = new Border
            {
                Width = BarWidth,
                Height = value.HasValue ? Math.Max(BarWidth, Height * value.Value / peak) : 1.5,
                Background = fill,
                Opacity = value.HasValue ? 1 : 0.26,
                CornerRadius = new CornerRadius(BarWidth / 2),
            };
            SetLeft(bar, index * Step);
            SetTop(bar, Height - bar.Height);
            Children.Add(bar);
        }
    }
}
