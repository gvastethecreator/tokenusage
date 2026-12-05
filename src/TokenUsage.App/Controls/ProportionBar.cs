using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TokenUsage.App.ViewModels.Dashboard;

namespace TokenUsage.App.Controls;

/// <summary>
/// Thin split bar under the compact total: one rounded segment per provider, sized by its spend.
/// It is decoration; the provider list and donut carry the same numbers for assistive technology.
/// </summary>
public sealed class ProportionBar : Grid
{
    private const double Gap = 3;

    public static readonly DependencyProperty SlicesProperty = DependencyProperty.Register(
        nameof(Slices), typeof(IReadOnlyList<SpendSlice>), typeof(ProportionBar),
        new PropertyMetadata(null, (element, _) => ((ProportionBar)element).Rebuild()));

    public ProportionBar()
    {
        Height = 4;
        ColumnSpacing = Gap;
        IsHitTestVisible = false;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(
            this, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
    }

    public IReadOnlyList<SpendSlice>? Slices
    {
        get => (IReadOnlyList<SpendSlice>?)GetValue(SlicesProperty);
        set => SetValue(SlicesProperty, value);
    }

    private void Rebuild()
    {
        Children.Clear();
        ColumnDefinitions.Clear();
        SpendSlice[] slices = Slices?.Where(slice => slice.Amount > 0).ToArray() ?? [];
        Visibility = slices.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        double total = slices.Sum(slice => slice.Amount);
        if (total <= 0) return;

        for (int index = 0; index < slices.Length; index++)
        {
            SpendSlice slice = slices[index];
            // Keep tiny shares visible as a dot instead of letting them vanish into the gap.
            ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(Math.Max(slice.Amount / total, 0.012), GridUnitType.Star),
                MinWidth = 4,
            });
            var segment = new Border
            {
                Background = new SolidColorBrush(ProviderColorPalette.Parse(
                    ProviderColorPalette.GetEffectiveHex(slice.ProviderId, slice.ColorHex))),
                CornerRadius = new CornerRadius(2),
            };
            SetColumn(segment, index);
            Children.Add(segment);
        }
    }
}
