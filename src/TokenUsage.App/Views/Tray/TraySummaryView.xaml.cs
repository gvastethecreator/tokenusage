using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TokenUsage.App.ViewModels.Tray;
using TokenUsage.App.ViewModels;
using TokenUsage.Core.Appearance;
using TokenUsage.Platform.Windows.Placement;

namespace TokenUsage.App.Views.Tray;

public sealed partial class TraySummaryView : UserControl
{
    private const double ItemWidthDips = 76d;
    private const double EmptyWidthDips = 186d;
    private const double MinimumContentHeightDips = 28d;
    private double _providersWidth;
    private double _providersHeight;
    private int _accountCount;
    private double _accountDesired;
    private double _accountHeight;

    public TraySummaryView()
    {
        InitializeComponent();
    }

    public ObservableCollection<TrayProviderSummary> Items { get; } = [];

    /// <summary>
    /// Content width the popover window needs. An empty strip still needs room for the
    /// "no provider detected" message.
    /// </summary>
    public double ContentWidthDips => _accountCount > 0 ? Math.Max(360d, _providersWidth)
        : Items.Count == 0 ? EmptyWidthDips : _providersWidth;

    /// <summary>
    /// Content height the popover window needs. Height follows how many lines each
    /// provider shows, so a configured popover is never clipped.
    /// </summary>
    public double ContentHeightDips => Math.Max(MinimumContentHeightDips, _providersHeight)
        + _accountHeight + (_accountCount > 0 ? 8d : 0d);

    public void Apply(
        IReadOnlyList<TrayProviderSummary> items,
        AppearanceSettings appearance,
        IReadOnlyList<AccountQuota>? accounts = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(appearance);
        RequestedTheme = appearance.Theme switch
        {
            AppThemeMode.Light => ElementTheme.Light,
            AppThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        Items.Clear();
        foreach (TrayProviderSummary item in items.Take(TrayPopoverSettings.MaxProviderCount))
        {
            Items.Add(item);
        }

        _accountCount = accounts?.Count ?? 0;
        AccountQuotas.Items = accounts;
        AccountScroll.Visibility = _accountCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool hasProviders = Items.Count > 0;
        ProviderStrip.Visibility = hasProviders ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = hasProviders || _accountCount > 0 ? Visibility.Collapsed : Visibility.Visible;
        MeasureContent();
    }

    public void MeasureContent()
    {
        ProviderStrip.ApplyTemplate();
        ProviderStrip.InvalidateMeasure();
        ProviderStrip.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        _providersWidth = Math.Max(Items.Count * ItemWidthDips, ProviderStrip.DesiredSize.Width);
        _providersHeight = ProviderStrip.DesiredSize.Height;
        AccountQuotas.InvalidateMeasure();
        AccountQuotas.Measure(new Windows.Foundation.Size(ContentWidthDips, double.PositiveInfinity));
        _accountDesired = AccountQuotas.DesiredSize.Height;
        ApplyAccountHeight(double.PositiveInfinity);
    }

    /// <summary>Shrinks the account list so the popover stays inside the work area and the rest scrolls.</summary>
    public void FitToHeight(double maxContentHeightDips)
    {
        MeasureContent();
        ApplyAccountHeight(maxContentHeightDips);
    }

    private void ApplyAccountHeight(double maxContentHeightDips)
    {
        _accountHeight = TrayPopoverPlacement.AccountViewportDips(
            _accountDesired, _providersHeight, maxContentHeightDips, _accountCount > 0);
        AccountScroll.Height = _accountHeight;
        AccountScroll.VerticalScrollBarVisibility = _accountDesired > _accountHeight + 0.5
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Hidden;
    }
}
