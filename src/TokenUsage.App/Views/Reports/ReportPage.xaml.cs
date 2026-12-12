using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Microsoft.Windows.ApplicationModel.Resources;
using TokenUsage.App.Controls;
using TokenUsage.App.Services;
using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Reports;
using TokenUsage.Core.Appearance;

namespace TokenUsage.App.Views.Reports;

public sealed partial class ReportPage : Page
{
    private readonly ResourceLoader _resources = new();
    // With the header's column spacing, the 18 DIP gap the toolbar groups keep between them.
    private const double ToolbarCaptionGap = 6;
    // Reserve room for the date range even while the report's data is loading.
    private const double MinimumInlineHeaderWidth = 1100;
    // The sections, full period selector and share control must fit on the same row.
    private const double MinimumInlineFilterWidth = 640;
    private bool _capturing;
    private TextBlock? _subtitleProbe;

    public ReportPage(ReportViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        SizeChanged += (_, args) =>
            CostChart.Height = Math.Clamp(args.NewSize.Height - 340, 230, 390);
        ReportKpis.SizeChanged += (_, args) => UpdateKpiColumns(args.NewSize.Width);
        ReportSubtitle.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => UpdateHeaderLayout());
        Loaded += async (_, _) => await ViewModel.LoadAsync();
        ViewModel.ContentReplaced += (_, _) => OnContentReplaced();
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ViewModel.Section)) UpdateKpiColumns(ReportKpis.ActualWidth);
            if (args.PropertyName == nameof(ViewModel.Grouping)) RevealContent([ReportDetailCard], vertical: true);
            if (args.PropertyName is nameof(ViewModel.ShowModels) or nameof(ViewModel.ModelFocus))
                RevealContent([ReportHistoryCard], vertical: true);
        };
    }

    public ReportViewModel ViewModel { get; }

    /// <summary>The header row, which drags the window.</summary>
    public FrameworkElement TitleBar => ReportHeaderRoot;

    public CaptionButtons CaptionButtons => ReportCaptionButtons;

    /// <summary>The controls inside <see cref="TitleBar"/> that take clicks instead of dragging.</summary>
    public IEnumerable<FrameworkElement> TitleBarControls =>
        [ReportSectionHost, ReportPeriodHost, ReportShareButton, .. ReportCaptionButtons.Buttons];

    private void UpdateKpiColumns(double width)
    {
        double itemWidth = ReportKpiLayout.MinItemWidth + ReportKpiLayout.MinColumnSpacing;
        int capacity = (int)((width + ReportKpiLayout.MinColumnSpacing) / itemWidth);
        ReportKpiLayout.MaximumRowsOrColumns = ViewModel.Section == ReportSection.Limits
            ? capacity >= 3 ? 3 : 1
            : capacity >= 4 ? 4 : capacity >= 2 ? 2 : 1;
    }

    public void ApplyAppearance(AppearanceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        RequestedTheme = settings.Theme switch
        {
            AppThemeMode.Light => ElementTheme.Light,
            AppThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        // The shared backdrop brush handles the material and tint.
    }

    public static Style ToneStyle(ReportTone tone) => (Style)Application.Current.Resources[tone switch
    {
        ReportTone.Up or ReportTone.Warning => "ReportWarningTextStyle",
        ReportTone.Critical => "ReportCriticalTextStyle",
        _ => "ReportSecondaryTextStyle",
    }];

    private static readonly SolidColorBrush RowRestBrush = new(Microsoft.UI.Colors.Transparent);

    private void OnRowPointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is Panel row) row.Background = RowHoverBrushProxy.Background;
    }

    private void OnRowPointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (sender is Panel row) row.Background = RowRestBrush;
    }

    /// <summary>Daily rows already represent a single date and have no per-row comparison.</summary>
    public static Visibility HasActiveDays(ReportGrouping grouping) => VisibleWhen(grouping != ReportGrouping.Day);
    public static Visibility HasDelta(ReportGrouping grouping, bool comparison) => VisibleWhen(comparison && grouping != ReportGrouping.Day);
    private string DateHeader(ReportGrouping grouping) => grouping == ReportGrouping.Day ? _resources.GetString("ReportColumnDate") : "";

    private static GridLength OptionalColumn(Visibility visibility) =>
        visibility == Visibility.Visible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

    public static GridLength ValueWidth(string value) => OptionalColumn(Show(value));
    public static GridLength DeltaWidth(ReportGrouping grouping, bool comparison) => OptionalColumn(HasDelta(grouping, comparison));
    public static GridLength ActiveDaysWidth(ReportGrouping grouping) => OptionalColumn(HasActiveDays(grouping));

    public static Visibility Show(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;

    public static Style ChangeStyle(long tokens) => ToneStyle(tokens > 0 ? ReportTone.Up : ReportTone.Neutral);

    public static string FormatTokenChange(long tokens) => tokens switch
    {
        > 0 => "+" + UsageValueFormatter.CompactTokens(tokens),
        < 0 => "−" + UsageValueFormatter.CompactTokens(-(double)tokens),
        _ => UsageValueFormatter.CompactTokens(0),
    };

    private string OverviewLegend(ReportDaily? daily) =>
        daily?.HasComparison == true ? _resources.GetString("ReportComparisonLegend") : "";

    private string TokenHistoryTitle(ReportDaily? daily) => _resources.GetString(
        daily?.Days.Any(day => day.EndDate > day.Date) == true ? "ReportBucketedTokensTitle" : "ReportDailyTokensTitle");

    private string CostHistoryTitle(ReportDaily? daily) => _resources.GetString(
        daily?.Days.Any(day => day.EndDate > day.Date) == true ? "ReportBucketedCostTitle" : "ReportDailyCostTitle");

    private string SectionSubtitle(string subtitle, ReportSection section) =>
        section == ReportSection.Limits ? _resources.GetString("ReportLimitsSubtitle") : subtitle;

    private string NoLimitsText => _resources.GetString("ReportNoLimits");
    private string NoCostText => _resources.GetString("ReportNoCost");
    private string NoResetsText => _resources.GetString("ReportNoResets");

    private static Visibility VisibleWhen(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility ShowOverview(ReportSection section, ReportDaily? daily) => VisibleWhen(HasTokenData(section, daily));
    private static bool HasTokenData(ReportSection section, ReportDaily? daily) =>
        section == ReportSection.Tokens && daily?.Days.Any(day => day.HasUsage) == true;
    public static Visibility ShowTokensOrCost(ReportSection section) => VisibleWhen(section != ReportSection.Limits);
    public static Visibility ShowTokens(ReportSection section) => VisibleWhen(section == ReportSection.Tokens);
    public static Visibility ShowCost(ReportSection section) => VisibleWhen(section == ReportSection.Cost);
    public static Visibility ShowLimits(ReportSection section) => VisibleWhen(section == ReportSection.Limits);
    public static Visibility ShowKpis(ReportSection section, bool hasPaces) => VisibleWhen(section != ReportSection.Limits || hasPaces);
    public static Visibility ShowWhenEmpty(bool hasRows) => VisibleWhen(!hasRows);
    public static Visibility ShowPlaceholder(bool isPlaceholder) => VisibleWhen(isPlaceholder);
    public static Visibility ShowNoCost(ReportDaily? daily) => VisibleWhen(daily?.HasCost != true);
    public static Visibility ShowNoTokens(ReportDaily? daily) => VisibleWhen(daily?.Days.Any(day => day.HasUsage) != true);

    private string MissingChartText(string? loadedMessage, bool loading) =>
        loading ? _resources.GetString("ReportPending") : loadedMessage ?? _resources.GetString("ReportNoUsageYet");

    private string EmptyComparison(bool hasComparison, bool loading, bool hasSteps) => _resources.GetString(
        loading ? "ReportPending" : hasSteps ? "ReportNoMovers"
            : hasComparison ? "ReportNoComparisonData" : "ReportNoComparisonPeriod");
    public static ReportDaily? TokenChartData(ReportDaily? daily, ReportSection section) =>
        HasTokenData(section, daily) ? daily : null;
    public static ReportDaily? CostChartData(ReportDaily? daily, ReportSection section) =>
        section == ReportSection.Cost && daily?.HasCost == true ? daily : null;
    public static ReportSeries[] CostLegend(ReportDaily? daily) => daily is null ? []
        : daily.Series.Where((_, index) => daily.Days.Any(day => day.Costs[index].HasValue)).ToArray();

    private string TokenHistoryLegend(ReportDaily? daily, bool showModels) => showModels
        ? _resources.GetString("ReportModelHistoryLegend")
        : daily?.HasComparison == true ? _resources.GetString("ReportDailyComparisonLegend") : "";

    public static ReportDaily? AgentChartData(ReportDaily? daily, bool showModels, ReportSection section) =>
        showModels ? null : TokenChartData(daily, section);
    public static ReportModelSelection? ModelChartData(ReportDaily? daily, bool showModels, int modelFocus, ReportSection section)
    {
        if (!showModels || daily is null || !HasTokenData(section, daily)) return null;
        return new ReportModelSelection(daily, SelectedModels(daily, modelFocus));
    }

    public static IReadOnlyList<ReportSeries>? HistoryLegend(ReportDaily? daily, bool showModels, int modelFocus) =>
        showModels && daily is not null ? SelectedModels(daily, modelFocus).Select(index => daily.Models[index]).ToArray()
            : daily?.Series;

    private static IReadOnlyList<int> SelectedModels(ReportDaily daily, int choice) =>
        choice > 0 && choice <= daily.Models.Count ? (int[])[choice - 1] : daily.LeadingModels;

    private string[] ModelChoices(ReportDaily? daily) =>
        [_resources.GetString("ReportLeadingModels"), .. (daily?.Models.Select(model => model.Name) ?? Enumerable.Empty<string>())];

    public static Visibility AgentChartVisibility(bool showModels) => showModels ? Visibility.Collapsed : Visibility.Visible;

    private string ChangeSummary(IReadOnlyList<ReportStep> steps)
    {
        if (steps.Count < 2) return "";
        ReportStep previous = steps[0], current = steps[^1];
        return string.Format(CultureInfo.CurrentCulture, _resources.GetString("ReportChangeSummaryFormat"),
            previous.Label, UsageValueFormatter.CompactTokens(previous.Tokens),
            current.Label, UsageValueFormatter.CompactTokens(current.Tokens),
            FormatTokenChange(current.Tokens - previous.Tokens));
    }

    public static ReportStep[] ChangeMovers(IReadOnlyList<ReportStep> steps) => steps.Where(step => !step.IsTotal).ToArray();

    public static Visibility ShowChangeSummary(IReadOnlyList<ReportStep> steps) => VisibleWhen(steps.Count >= 2);

    public static Visibility ShowMovers(IReadOnlyList<ReportStep> steps) =>
        steps.Any(step => !step.IsTotal) ? Visibility.Visible : Visibility.Collapsed;

    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e) => UpdateHeaderLayout();

    // The toolbar sits beside the title only while the whole subtitle still fits there: the header
    // drags the window, so a trimmed subtitle could not show its full text in a tooltip.
    private void UpdateHeaderLayout()
    {
        double width = ReportHeaderRoot.ActualWidth;
        if (width <= 0) return;
        _subtitleProbe ??= new TextBlock();
        _subtitleProbe.FontFamily = ReportSubtitle.FontFamily;
        _subtitleProbe.FontSize = ReportSubtitle.FontSize;
        _subtitleProbe.FontWeight = ReportSubtitle.FontWeight;
        _subtitleProbe.CharacterSpacing = ReportSubtitle.CharacterSpacing;
        _subtitleProbe.Text = ReportSubtitle.Text;
        _subtitleProbe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        Thickness padding = ReportHeaderRoot.Padding;
        double toolbarWidth = ReportSectionHost.DesiredSize.Width
            + ReportToolbar.ColumnSpacing + ReportActionSlot.DesiredSize.Width;
        double beside = padding.Left + padding.Right + _subtitleProbe.DesiredSize.Width + (2 * ReportHeaderRoot.ColumnSpacing)
            + toolbarWidth + ToolbarCaptionGap + ReportCaptionButtons.DesiredSize.Width;
        bool belowTitle = width < Math.Max(MinimumInlineHeaderWidth, Math.Ceiling(beside));
        bool separateFilters = width < Math.Max(MinimumInlineFilterWidth, Math.Ceiling(padding.Left + padding.Right + toolbarWidth));
        Grid.SetRow(ReportToolbar, belowTitle ? 1 : 0);
        Grid.SetColumn(ReportToolbar, belowTitle ? 0 : 1);
        Grid.SetColumnSpan(ReportToolbar, belowTitle ? 3 : 1);
        Grid.SetColumnSpan(ReportTitleBlock, belowTitle ? 2 : 1);
        Grid.SetRow(ReportActionSlot, separateFilters ? 1 : 0);
        Grid.SetColumn(ReportActionSlot, separateFilters ? 0 : 1);
        Grid.SetColumnSpan(ReportActionSlot, separateFilters ? 2 : 1);
        ReportToolbar.HorizontalAlignment = belowTitle ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ReportToolbar.Margin = belowTitle ? new Thickness(0, 8, 0, 0) : new Thickness(0, 0, ToolbarCaptionGap, 0);
        ReportActionSlot.Margin = separateFilters ? new Thickness(0, 4, 0, 0) : new Thickness();
    }

    private void OnPeriodChecked(object sender, RoutedEventArgs e)
    {
        if (!_capturing && sender is RadioButton { Tag: string tag } && int.TryParse(tag, CultureInfo.InvariantCulture, out int days)
            && days != ViewModel.PeriodDays)
        {
            _revealNextContent = true;
            ViewModel.PeriodDays = days;
        }
    }

    private void OnGroupingChecked(object sender, RoutedEventArgs e)
    {
        if (!_capturing && sender is RadioButton { Tag: string tag } && Enum.TryParse(tag, out ReportGrouping grouping))
            ViewModel.Grouping = grouping;
    }

    private void OnSectionChecked(object sender, RoutedEventArgs e)
    {
        if (_capturing || sender is not RadioButton { Tag: string tag } || !Enum.TryParse(tag, out ReportSection section))
            return;
        if (section == ViewModel.Section) return;
        int direction = section > ViewModel.Section ? 1 : -1;
        ViewModel.Section = section;
        ReportScrollViewer?.ChangeView(null, 0, null, true);
        SlideSectionIn(direction);
    }

    private async void OnShareClick(object sender, RoutedEventArgs e)
    {
        if (MotionSettings.IsCapturing || !ViewModel.TryBeginCapture()) return;
        _capturing = true;
        Visibility actionSlotVisibility = ReportActionSlot.Visibility;
        bool allowOverflow = ReportScrollViewer.CanContentRenderOutsideBounds;
        double scrollOffset = ReportScrollViewer.VerticalOffset;
        double headerWidth = ReportHeaderRoot.Width;
        double bodyWidth = ReportCaptureRoot.Width;
        var repeaters = new[] { ReportChangeRows, ReportResetRows, ReportDetailRows };
        Layout[] layouts = repeaters.Select(repeater => repeater.Layout).ToArray();
        Brush? headerBackground = ReportHeaderRoot.Background;
        Brush? bodyBackground = ReportCaptureRoot.Background;
        var background = App.GetShellColor(ActualTheme);
        ReportActionSlot.Visibility = Visibility.Collapsed;
        ReportCaptionButtons.Visibility = Visibility.Collapsed;
        ReportCaptureBrand.Visibility = Visibility.Visible;
        ReportScrollViewer.IsHitTestVisible = false;
        ReportHeaderRoot.IsHitTestVisible = false;
        ShareStatus.IsOpen = false;
        MotionSettings.IsCapturing = true;
        bool showStatus = true;
        try
        {
            var captureBackground = new SolidColorBrush(background);
            ReportHeaderRoot.Background = captureBackground;
            ReportCaptureRoot.Background = captureBackground;
            double captureWidth = ReportScrollViewer.ViewportWidth;
            if (captureWidth > 0 && double.IsFinite(captureWidth))
            {
                ReportHeaderRoot.Width = captureWidth;
                ReportCaptureRoot.Width = captureWidth;
            }
            for (int index = 0; index < repeaters.Length; index++)
                repeaters[index].Layout = new ReportCaptureStackLayout(Orientation.Vertical, 0);
            ReportScrollViewer.CanContentRenderOutsideBounds = true;
            // Realize the KPI repeater, which may be outside the viewport when sharing starts.
            _ = ReportScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
            await Task.Yield();
            ReportScrollViewer.UpdateLayout();
            DataReveal.CompleteAll(XamlRoot);
            ShareCaptureResult result = await ShareCaptureService.CaptureAsync(
                new FrameworkElement[] { ReportHeaderRoot, ReportCaptureRoot }, "report", background);
            showStatus = !App.TryShowCaptureNotification(result);
            if (showStatus)
            {
                ShareStatus.Severity = result.CopiedToClipboard ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
                ShareStatus.Message = string.Format(CultureInfo.CurrentCulture,
                    _resources.GetString(result.CopiedToClipboard ? "ShareCaptureSuccessFormat" : "ShareCaptureSavedFormat"), result.FilePath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            ShareStatus.Severity = InfoBarSeverity.Error;
            ShareStatus.Message = _resources.GetString("ShareCaptureError");
        }
        finally
        {
            MotionSettings.IsCapturing = false;
            ReportHeaderRoot.Background = headerBackground;
            ReportCaptureRoot.Background = bodyBackground;
            ReportHeaderRoot.Width = headerWidth;
            ReportCaptureRoot.Width = bodyWidth;
            ReportScrollViewer.CanContentRenderOutsideBounds = allowOverflow;
            for (int index = 0; index < repeaters.Length; index++)
                repeaters[index].Layout = layouts[index];
            ReportScrollViewer.IsHitTestVisible = true;
            ReportHeaderRoot.IsHitTestVisible = true;
            ReportActionSlot.Visibility = actionSlotVisibility;
            ReportCaptureBrand.Visibility = Visibility.Collapsed;
            ReportCaptionButtons.Visibility = Visibility.Visible;
            ShareStatus.IsOpen = showStatus;
            ReportScrollViewer.UpdateLayout();
            _ = ReportScrollViewer.ChangeView(null, scrollOffset, null, disableAnimation: true);
            _capturing = false;
            ViewModel.EndCapture();
        }
    }
}

/// <summary>Measure each legend or quota verdict instead of assuming the first item is the tallest.</summary>
public sealed partial class ReportWrapPanel : Panel
{
    public bool PairCharts { get; set; }

    protected override Size MeasureOverride(Size availableSize) => LayoutItems(availableSize.Width, false);

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutItems(finalSize.Width, true);
        return finalSize;
    }

    private Size LayoutItems(double width, bool arrange)
    {
        double gap = PairCharts ? 24 : 8;
        double limit = PairCharts && width >= 560 + gap ? (width - gap) / 2 : width;
        double x = 0, y = 0, rowHeight = 0, widest = 0;
        foreach (UIElement child in Children)
        {
            if (!arrange) child.Measure(new Size(limit, double.PositiveInfinity));
            double itemWidth = PairCharts && double.IsFinite(limit) ? limit : child.DesiredSize.Width;
            if (x > 0 && x + itemWidth > width)
            {
                y += rowHeight + gap;
                x = 0;
                rowHeight = 0;
            }
            double height = child.DesiredSize.Height;
            if (arrange) child.Arrange(new Rect(x, y, itemWidth, height));
            rowHeight = Math.Max(rowHeight, height);
            widest = Math.Max(widest, x + itemWidth);
            x += itemWidth + gap;
        }

        return new Size(widest, y + rowHeight);
    }
}
