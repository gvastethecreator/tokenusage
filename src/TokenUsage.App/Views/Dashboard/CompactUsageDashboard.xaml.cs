using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using TokenUsage.App.Controls;
using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.App.ViewModels.Reports;
using TokenUsage.App.ViewModels.Surfaces;
using TokenUsage.Core.Appearance;

namespace TokenUsage.App.Views.Dashboard;

public sealed partial class CompactUsageDashboard : UserControl
{
    private readonly ObservableCollection<DashboardProviderSummary> _visibleProviderTabs = [];
    private DashboardSurfaceViewModel? _viewModel;
    private Storyboard? _providerTabsStoryboard;
    private Storyboard? _providerLimitsStoryboard;
    private Storyboard? _visualizationTransitionStoryboard;
    private int _contentSwapToken;
    private int _providerTabsTransitionToken;
    private int _providerLimitsTransitionToken;
    private int _visualizationTransitionToken;
    private int _providerTabPageSize = ProviderTabCarouselLayout.MaximumPageSize;
    private int _providerTabStartIndex;
    private double _providerTabItemWidth = 64;
    private bool _isProviderLimitsHeightAnimating;
    private bool _suppressProviderLimitsPropertyTransition;
    private bool _suppressVisualizationPropertyTransition;
    private object? _regularProviderRowTemplate;
    private bool _largeText;
    private bool? _stackedProviders;
    private bool? _stackedTotals;

    public CompactUsageDashboard()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdateResponsiveLayout();
        Unloaded += OnUnloaded;
    }

    public event EventHandler? ReportRequested;

    public event EventHandler? LayoutAnimationProgressed;

    public object VisibleProviderTabs => _visibleProviderTabs;

    public DashboardSurfaceViewModel ViewModel
    {
        get => _viewModel ?? throw new InvalidOperationException("ViewModel is not assigned.");
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_viewModel, value))
            {
                return;
            }

            if (_viewModel is not null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }

            _viewModel = value;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            SynchronizeProviderTabs();
            if (IsLoaded)
            {
                SynchronizeProviderLimitsImmediately();
            }
        }
    }

    public void ApplyAppearance(AppearanceSettings settings)
    {
        bool isCompact = settings.Density == AppDensityMode.Compact;
        RootStack.Spacing = isCompact ? 10 : 12;
        ProviderScopeStack.Spacing = isCompact ? 8 : 10;
        ProviderDetailStack.Spacing = isCompact ? 8 : 10;
    }

    public void ApplyTextScale(bool isLargeText)
    {
        _largeText = isLargeText;
        UpdateResponsiveLayout();
    }

    private void UpdateResponsiveLayout()
    {
        // Totals fit side by side long after the provider name, chart and amounts stop fitting.
        bool stackTotals = _largeText || ActualWidth is > 0 and < 300;
        if (_stackedTotals != stackTotals)
        {
            _stackedTotals = stackTotals;
            _ = VisualStateManager.GoToState(this, stackTotals ? "StackedTotals" : "InlineTotals", useTransitions: false);
        }

        bool stackProviders = _largeText || ActualWidth is > 0 and < 436;
        if (_stackedProviders == stackProviders) return;
        _stackedProviders = stackProviders;
        _regularProviderRowTemplate ??= ProviderListRepeater.ItemTemplate;
        ProviderListRepeater.ItemTemplate = stackProviders
            ? (DataTemplate)Resources["CompactProviderRowStackedTemplate"]
            : _regularProviderRowTemplate;
        _ = VisualStateManager.GoToState(this, stackProviders ? "StackedProviders" : "InlineProviders", useTransitions: false);
    }

    // The live session can publish before this view receives its view model. Throwing here
    // aborted that refresh before it read Claude's limits, so an early reveal is a no-op.
    public void ScheduleReveal()
    {
        _ = _viewModel?.RevealToken;
    }

    /// <summary>
    /// Gives the live limits card a reveal and its rows the shared show, hide and glide.
    /// The cards above it keep their own transitions.
    /// </summary>
    internal void AttachMotion()
    {
        ContentMotion.AttachReveal(GlobalLimitsCard, includeHide: true);
        ContentMotion.AttachLayout(GlobalLimitsStack);
        // The global scope leaves toward the left as a provider opens; a provider leaves right.
        ContentMotion.SetViewExit(RootStack, -1);
        ContentMotion.SetViewExit(ProviderScopeStack, 1);
    }

    internal void SettleForCapture()
    {
        if (_viewModel is null) return;
        CancelContentTransitions();
        ContentMotion.Settle(RootStack);
        ContentMotion.Settle(ProviderScopeStack);
        SynchronizeVisualizationImmediately();
        SynchronizeProviderLimitsImmediately();
        CancelProviderTabsTransition();
        SettleQuotaMeters(this);
    }

    private static void SettleQuotaMeters(DependencyObject parent)
    {
        int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, index);
            if (child is TokenUsage.App.Controls.QuotaMeter meter) meter.Settle();
            else SettleQuotaMeters(child);
        }
    }

    private void OnGlobalClick(object sender, RoutedEventArgs e) => ShowGlobalWithTransition();

    private void OnPeriodPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (_viewModel is not null && args.Element is RadioButton button)
        {
            button.IsChecked = _viewModel.GlobalActivity[args.Index].Days == _viewModel.CompactPeriodDays;
        }
    }

    private void OnPeriodChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: int days } || _viewModel is null)
        {
            return;
        }

        int previousDays = _viewModel.CompactPeriodDays;
        if (previousDays == days)
        {
            return;
        }

        // The new totals and visualization arrive from the side of the chosen period, like a tab switch.
        int direction = IndexOfPeriod(days) < IndexOfPeriod(previousDays) ? -1 : 1;
        SwapContentWithReveal(
            () => _viewModel.SelectCompactPeriod(days),
            () => GetRevealRoots(includeChrome: false),
            direction);
    }

    private int IndexOfPeriod(int days)
    {
        IReadOnlyList<DashboardActivitySummary> periods = ViewModel.GlobalActivity;
        for (int index = 0; index < periods.Count; index++)
        {
            if (periods[index].Days == days) return index;
        }

        return -1;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SynchronizeProviderTabs();
        SynchronizeProviderLimitsImmediately();
        SynchronizeVisualizationImmediately();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelContentTransitions();
        CancelProviderTabsTransition();
        _visualizationTransitionToken++;
        _visualizationTransitionStoryboard?.Stop();
        _visualizationTransitionStoryboard = null;
    }

    private void OnViewModelPropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DashboardSurfaceViewModel.CompactPeriodDays))
        {
            int index = IndexOfPeriod(ViewModel.CompactPeriodDays);
            if (index >= 0 && PeriodRepeater.TryGetElement(index) is RadioButton button)
            {
                button.IsChecked = true;
            }
        }

        if (string.Equals(e.PropertyName, nameof(DashboardSurfaceViewModel.Scope), StringComparison.Ordinal))
        {
            // The global view collapses as a whole; its rows must not fade over the provider view.
            ContentMotion.SuspendHide(DispatcherQueue);
        }

        if (string.Equals(
                e.PropertyName,
                nameof(DashboardSurfaceViewModel.Visualization),
                StringComparison.Ordinal))
        {
            if (!_suppressVisualizationPropertyTransition)
            {
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (_viewModel is not null && IsLoaded)
                    {
                        SynchronizeVisualizationImmediately();
                    }
                });
            }

            return;
        }

        if (string.Equals(
                e.PropertyName,
                nameof(DashboardSurfaceViewModel.ProviderSummaries),
                StringComparison.Ordinal))
        {
            _ = DispatcherQueue.TryEnqueue(SynchronizeProviderTabs);
            return;
        }

        if (string.Equals(
                e.PropertyName,
                nameof(DashboardSurfaceViewModel.SelectedProvider),
                StringComparison.Ordinal))
        {
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                if (_viewModel is null)
                {
                    return;
                }

                SynchronizeProviderTabs();
            });
            return;
        }

        if (_suppressProviderLimitsPropertyTransition
            || !string.Equals(
                e.PropertyName,
                nameof(DashboardSurfaceViewModel.SelectedProviderLimits),
                StringComparison.Ordinal))
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_viewModel is null || !IsLoaded)
            {
                return;
            }

            if (!ViewModel.IsProviderScope)
            {
                SynchronizeProviderLimitsImmediately();
                return;
            }

            PlayProviderLimitsTransition(ViewModel.SelectedProviderHasLimits);
        });
    }

    private void OnHeatmapDayInvoked(object? sender, UsageHeatmapDayInvokedEventArgs e) =>
        ReportRequested?.Invoke(this, EventArgs.Empty);
}
