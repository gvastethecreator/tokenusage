using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TokenUsage.App.ViewModels.Dashboard;

namespace TokenUsage.App.Controls;

public sealed class WeeklyUsageBars : Canvas
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(DashboardProviderSummary), typeof(WeeklyUsageBars),
        new PropertyMetadata(null, (element, _) => ((WeeklyUsageBars)element).Redraw()));

    public DashboardProviderSummary? Data
    {
        get => (DashboardProviderSummary?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    private void Redraw()
    {
        Children.Clear();
        bool hasWeek = Data is { WeekTokens.Count: > 0 };
        Visibility = hasWeek ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(this, Data?.WeekDetail);
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Content);
        AutomationProperties.SetName(this, Data?.WeekDetail ?? string.Empty);
        if (!hasWeek || Data is not { } provider) return;

        Height = 12;
        Width = provider.WeekTokens.Count * 6 - 2;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        long peak = Math.Max(provider.WeekTokens.Max() ?? 0, 1);
        var fill = new SolidColorBrush(ProviderColorPalette.Parse(provider.ColorHex));
        for (int index = 0; index < provider.WeekTokens.Count; index++)
        {
            long? value = provider.WeekTokens[index];
            var bar = new Border
            {
                Width = 4,
                Height = value.HasValue ? Math.Max(2, Height * value.Value / peak) : 1,
                Background = fill,
                Opacity = value.HasValue ? 1 : 0.26,
                CornerRadius = new CornerRadius(1),
            };
            SetLeft(bar, index * 6);
            SetTop(bar, Height - bar.Height);
            Children.Add(bar);
        }
    }
}
