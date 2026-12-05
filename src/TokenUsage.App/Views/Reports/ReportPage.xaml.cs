using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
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
    private bool _capturing;
    private GridLength _captionInset = new(0);

    public ReportPage(ReportViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        SizeChanged += (_, args) =>
            CostChart.Height = Math.Clamp(args.NewSize.Height - 340, 230, 390);
        ReportKpis.SizeChanged += (_, args) => UpdateKpiColumns(args.NewSize.Width);
        Loaded += async (_, _) => await ViewModel.LoadAsync();
        ViewModel.ContentReplaced += (_, _) => AnimateContent();
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ViewModel.Section)) UpdateKpiColumns(ReportKpis.ActualWidth);
            if (args.PropertyName == nameof(ViewModel.Grouping)) AnimateContent(ReportDetailCard);
            if (args.PropertyName is nameof(ViewModel.ShowModels) or nameof(ViewModel.ModelFocus))
                AnimateContent(ReportHistoryCard);
        };
    }

    public ReportViewModel ViewModel { get; }

    public UIElement DragRegion => ReportDragRegion;

    public void SetCaptionInset(double width)
    {
        _captionInset = new GridLength(width);
        if (!_capturing)
            ReportCaptionInset.Width = _captionInset;
    }

    private void UpdateKpiColumns(double width)
    {
        double itemWidth = ReportKpiLayout.MinItemWidth + ReportKpiLayout.MinColumnSpacing;
        int capacity = (int)((width + ReportKpiLayout.MinColumnSpacing) / itemWidth);
        ReportKpiLayout.MaximumRowsOrColumns = ViewModel.Section == ReportSection.Limits
            ? capacity >= 3 ? 3 : 1
            : capacity >= 4 ? 4 : capacity >= 2 ? 2 : 1;
    }

    public void ApplyAppearance(AppearanceSettings settings, bool transparencyActive)
    {
        ArgumentNullException.ThrowIfNull(settings);
        RequestedTheme = settings.Theme switch
        {
            AppThemeMode.Light => ElementTheme.Light,
            AppThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        if (transparencyActive)
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        else
            ClearValue(BackgroundProperty);
    }

    public static Brush ToneBrush(ReportTone tone) => (Brush)Application.Current.Resources[tone switch
    {
        ReportTone.Up or ReportTone.Warning => "ReportToneAmberBrush",
        ReportTone.Critical => "QuotaCriticalBrush",
        _ => "TextFillColorSecondaryBrush",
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

    /// <summary>Width of the share mini bar for a "42%"-style share text; unknown text draws nothing.</summary>
    public static double ShareBarWidth(string? share, double trackWidth)
    {
        string digits = new((share ?? "").Where(c => char.IsDigit(c) || c == '.' || c == ',').ToArray());
        return double.TryParse(digits, NumberStyles.Float, CultureInfo.CurrentCulture, out double percent)
            ? Math.Clamp(percent, 0, 100) / 100 * trackWidth
            : 0;
    }

    public static Visibility Show(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;

    public static Brush ChangeBrush(long tokens) => ToneBrush(tokens > 0 ? ReportTone.Up : ReportTone.Neutral);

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
    private static bool HasTokenData(ReportSection section, ReportDaily? daily) =>
        section == ReportSection.Tokens && daily?.Days.Any(day => day.HasUsage) == true;
    public static Visibility ShowTokensOrCost(ReportSection section) => VisibleWhen(section != ReportSection.Limits);
    public static Visibility ShowTokens(ReportSection section) => VisibleWhen(section == ReportSection.Tokens);
    public static Visibility ShowCost(ReportSection section) => VisibleWhen(section == ReportSection.Cost);
    public static Visibility ShowLimits(ReportSection section) => VisibleWhen(section == ReportSection.Limits);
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

    private string TokenHistoryLegend(ReportDaily? daily, bool showModels) => _resources.GetString(showModels
        ? "ReportModelHistoryLegend"
        : daily?.HasComparison == true ? "ReportDailyComparisonLegend" : "ReportDailyAgentsLegend");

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


    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool belowTitle = e.NewSize.Width < 900;
        bool separateFilters = e.NewSize.Width < 545;
        Grid.SetRow(ReportToolbar, belowTitle ? 1 : 0);
        Grid.SetColumn(ReportToolbar, belowTitle ? 0 : 1);
        Grid.SetColumnSpan(ReportToolbar, belowTitle ? 3 : 1);
        Grid.SetColumnSpan(ReportDragRegion, belowTitle ? 2 : 1);
        Grid.SetRow(ReportActionSlot, separateFilters ? 1 : 0);
        Grid.SetColumn(ReportActionSlot, separateFilters ? 0 : 1);
        Grid.SetColumnSpan(ReportActionSlot, separateFilters ? 2 : 1);
        ReportToolbar.HorizontalAlignment = belowTitle ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ReportToolbar.Margin = belowTitle ? new Thickness(0, 8, 16, 0) : new Thickness(0, 0, 16, 0);
        ReportActionSlot.Margin = separateFilters ? new Thickness(0, 4, 0, 0) : new Thickness();
    }

    private void OnPeriodChecked(object sender, RoutedEventArgs e)
    {
        if (!_capturing && sender is RadioButton { Tag: string tag } && int.TryParse(tag, CultureInfo.InvariantCulture, out int days))
            ViewModel.PeriodDays = days;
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

    // Tokens, Cost and Limits sit left to right, so the next section slides in from its side.
    private void SlideSectionIn(int direction)
    {
        if (_capturing || XamlRoot is null) return;
        var offset = new System.Numerics.Vector2((float)(MotionSettings.ReportSwitchOffset * direction), 0);
        foreach (UIElement child in ReportCaptureRoot.Children)
        {
            if (child.Visibility != Visibility.Visible) continue;
            ContentMotion.PlayEntrance(
                child is Border { Child: not null } card ? card.Child : child,
                offset,
                MotionSettings.ReportSwitchDuration,
                (float)MotionSettings.ReportSwitchMinimumOpacity,
                inFlyout: false);
        }
    }

    private void AnimateContent(UIElement? element = null)
    {
        if (_capturing || XamlRoot is null || !MotionSettings.AreAnimationsEnabled()) return;
        if (element is not null) FadeContent(element);
        else foreach (UIElement child in ReportCaptureRoot.Children) FadeContent(child);

        static void FadeContent(UIElement element)
        {
            if (element.Visibility != Visibility.Visible) return;
            UIElement target = element is Border { Child: not null } card ? card.Child : element;
            var visual = ElementCompositionPreview.GetElementVisual(target);
            var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
            animation.Duration = MotionSettings.ReportContentFadeDuration;
            animation.InsertKeyFrame(0, 0.65f);
            animation.InsertKeyFrame(1, 1f);
            visual.StartAnimation(nameof(visual.Opacity), animation);
        }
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
        ReportCaptionInset.Width = GridLength.Auto;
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
            foreach (UIElement child in ReportCaptureRoot.Children)
            {
                ContentMotion.Settle(child is Border { Child: not null } card ? card.Child : child);
            }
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
            ReportCaptionInset.Width = _captionInset;
            ShareStatus.IsOpen = showStatus;
            ReportScrollViewer.UpdateLayout();
            _ = ReportScrollViewer.ChangeView(null, scrollOffset, null, disableAnimation: true);
            _capturing = false;
            ViewModel.EndCapture();
        }
    }
}
