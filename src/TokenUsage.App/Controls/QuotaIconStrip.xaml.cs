using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TokenUsage.App.ViewModels.Dashboard;

namespace TokenUsage.App.Controls;

public sealed partial class QuotaIconStrip : UserControl
{
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
        nameof(Items), typeof(IReadOnlyList<QuotaIconTile>), typeof(QuotaIconStrip),
        new PropertyMetadata(null, (owner, args) => ((QuotaIconStrip)owner).Tiles.ItemsSource = args.NewValue));

    public QuotaIconStrip() => InitializeComponent();

    public IReadOnlyList<QuotaIconTile>? Items
    {
        get => (IReadOnlyList<QuotaIconTile>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    private void OnTileClick(object sender, RoutedEventArgs e)
    {
        // The quota rows are read-only; the compact tile exposes the same detail on activation.
        if (sender is FrameworkElement element && ToolTipService.GetToolTip(element) is ToolTip tip)
        {
            tip.PlacementTarget = element;
            tip.IsOpen = true;
        }
    }
}
