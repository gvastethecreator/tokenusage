using System.ComponentModel;
using TokenUsage.Core.Appearance;
using System.Globalization;

using TokenUsage.App.ViewModels.Sample;

namespace TokenUsage.App.ViewModels.Dashboard;

// Live + sample dashboard projection models (neutral names).

public enum DashboardScopeMode
{
    Global,
    Provider,
}

public sealed record SpendSlice(
    string ProviderId,
    string ProviderName,
    double Amount,
    string AmountText,
    string? ColorHex = null,
    string CompactAmountText = "")
{
    public string LegendAmountText => string.IsNullOrWhiteSpace(CompactAmountText)
        ? AmountText
        : CompactAmountText;
}

public sealed record UsageHeatmapCell(
    DateOnly Date,
    int Level,
    long TotalTokens,
    int EventCount,
    string AutomationId,
    string AccessibleName,
    decimal? TotalCostUsd = null,
    long CachedInputTokens = 0,
    long UncachedInputTokens = 0,
    long OutputTokens = 0,
    long ReasoningTokens = 0,
    string TooltipText = "",
    IReadOnlyList<string>? ProviderIds = null,
    TooltipContent? Tooltip = null,
    string? DominantProviderId = null)
{
    public bool HasActivity => Level > 0;

    public IReadOnlyList<string> ActiveProviderIds => ProviderIds ?? [];
}

public sealed record DashboardProviderSummary(
    string ProviderId,
    string Name,
    decimal CostUsd,
    long TotalTokens,
    double SharePercent,
    string CostText,
    string TokensText,
    string DetailText,
    string AccessibleName,
    string ColorHex,
    string AutomationId,
    bool HasData = true,
    bool HasCostData = true,
    bool IsPartial = false,
    bool HasUnpricedData = false)
{
    public long UnpricedTokens { get; init; }
    public IReadOnlyList<long?> DailyTokens { get; init; } = [];
    public string? TrendDetail { get; init; }

    /// <summary>Tokens, cost and share for the row; the cost column shows it on hover.</summary>
    public TooltipContent Tooltip { get; init; } = new(Name);

    /// <summary>Date ranges and token counts for the selected period.</summary>
    public TooltipContent? TrendTooltip { get; init; }
}

public sealed record DashboardProviderOption(
    string ProviderId,
    string Name,
    bool IsSelected = false);

public sealed record DashboardActivitySummary(
    int Days,
    string AutomationId,
    string Label,
    string Value,
    string Detail,
    bool IsEnabled)
{
    public string AccessibleName => $"{Label}, {Value} {Detail}".TrimEnd();
}

public sealed record UsageHeatmapModel(
    string Title,
    string Summary,
    string AccessibleName,
    string AutomationId,
    IReadOnlyList<UsageHeatmapCell> Cells)
{
    public static UsageHeatmapModel Empty { get; } = new("", "", "", "", []);

    public bool HasData => Cells.Count > 0;

    public string TotalTokensText => UsageValueFormatter.CompactTokens(Cells.Sum(cell => cell.TotalTokens));
    public string PeakTokensText => UsageValueFormatter.CompactTokens(Cells.Count == 0 ? 0 : Cells.Max(cell => cell.TotalTokens));

    public string DateRangeText
    {
        get
        {
            if (Cells.Count == 0)
            {
                return string.Empty;
            }

            DateOnly first = Cells[0].Date;
            DateOnly last = Cells[^1].Date;
            return first.Year == last.Year
                ? $"{first.ToString("d MMM", CultureInfo.CurrentCulture)} – {last.ToString("d MMM yyyy", CultureInfo.CurrentCulture)}"
                : $"{first.ToString("d MMM yyyy", CultureInfo.CurrentCulture)} – {last.ToString("d MMM yyyy", CultureInfo.CurrentCulture)}";
        }
    }
}

public enum QuotaIconWindowRole
{
    Weekly,
    Session,
}

public sealed record QuotaWindow(
    string Title,
    double RemainingPercent,
    string RemainingText,
    string ResetText,
    string AutomationName,
    bool IsNearLimit,
    string? PaceText = null,
    bool IsPaceBehind = false,
    string PaceAutomationId = "",
    string LayoutMetricId = "",
    bool IsHighlighted = false,
    string HighlightLabel = "",
    DateTimeOffset? ResetAtUtc = null,
    double? QuotaRemainingPercent = null,
    string UsedText = "",
    string LabelEvidenceText = "")
{
    public QuotaDisplayStyle DisplayStyle { get; init; } = QuotaDisplayStyle.Rings;
    public bool ShowRing => DisplayStyle == QuotaDisplayStyle.Rings && CompactRemainingLabel is null;
    public bool ShowBar => DisplayStyle == QuotaDisplayStyle.Bars && CompactRemainingLabel is null;
    // The detailed quota rows retain their numeric text when neither meter is shown.
    public bool ShowIcons => DisplayStyle == QuotaDisplayStyle.Icons;
    public QuotaIconWindowRole IconRole { get; init; } = QuotaIconWindowRole.Weekly;
    /// <summary>Replaces the session, weekly or model letter for a window that is none of those.</summary>
    public string? IconLetter { get; init; }
    public double IndicatorWidth => DisplayStyle == QuotaDisplayStyle.Rings ? 44 : 24;
    public bool IsDepleted => CompactRemainingLabel is null && ColorRemainingPercent <= 0;

    public bool IsWithinLimit => !IsNearLimit;

    public bool HasPace => !string.IsNullOrWhiteSpace(PaceText);

    public bool HasUsedText => !string.IsNullOrWhiteSpace(UsedText);

    public string ProviderId { get; init; } = string.Empty;
    public string ProfileLabel { get; init; } = string.Empty;
    public string ActiveSuffix { get; init; } = string.Empty;
    public string TooltipProfilePlan { get; init; } = string.Empty;
    public string BankedResetsText { get; init; } = string.Empty;
    public QuotaReading? Reading { get; init; }
    /// <summary>What the user can do about a reading that is not current; shown as "!" after the label.</summary>
    public string AttentionText { get; init; } = string.Empty;
    public bool HasAttention => Reading?.NeedsAttention == true || !string.IsNullOrWhiteSpace(AttentionText);
    public string? CompactRemainingLabel { get; init; }
    public string CompactRemainingText => CompactRemainingLabel
        ?? RemainingText.Split('·', 2, StringSplitOptions.TrimEntries)[0];
    public string WindowDetailText => string.IsNullOrEmpty(BankedResetsText) ? Title : $"{Title} / {BankedResetsText}";

    public bool IsPaceWithinLimit => HasPace && !IsPaceBehind;

    public string PaceAutomationName => $"{Title}: {PaceText}";

    public string CompactPaceText => string.IsNullOrWhiteSpace(PaceText)
        ? string.Empty
        : PaceText.Split('·', 2, StringSplitOptions.TrimEntries)[0];

    public bool HasHighlight => IsHighlighted && !string.IsNullOrWhiteSpace(HighlightLabel);

    public bool HasLabelEvidence => !string.IsNullOrWhiteSpace(LabelEvidenceText);

    public string DisplayAutomationName => TextParts.Sentences(
        AutomationName,
        LabelEvidenceText,
        Reading?.AutomationDescription,
        AttentionText,
        HasHighlight ? HighlightLabel : null);

    /// <summary>"57% left · resets in 6 d 7 h": the share and the reset on one line.</summary>
    public string SummaryText => TextParts.Join(" · ", RemainingText, TextParts.Continue(ResetText));

    /// <summary>
    /// The window's hover card: who and which window, the reading, then the details the tile has
    /// no room for. The label-source evidence stays in the accessible name only.
    /// </summary>
    public TooltipContent Tooltip => new(TextParts.Join(" · ", ProfileLabel + ActiveSuffix, TooltipProfilePlan, Title))
    {
        Rows = Reading is null ? [] : Reading.Rows.Append(new TooltipRow(Reading.QuotaLabel, SummaryText)).ToArray(),
        IsStatusAttention = HasAttention,
        Summary = Reading is null ? SummaryText : string.Empty,
        Note = TextParts.Lines(UsedText, PaceText, BankedResetsText, HasHighlight ? HighlightLabel : null, AttentionText),
    };

    public double ColorRemainingPercent => QuotaRemainingPercent ?? RemainingPercent;

    /// <summary>Stable identity of this window across refreshes, for a meter that shows its remaining share.</summary>
    public string RemainingMeterKey => "left|" + MeterKey;

    private string MeterKey => $"{ProviderId}|{ProfileLabel}|{LayoutMetricId}|{Title}";
}

public sealed record DashboardMetric(
    string Label,
    string Value,
    string AutomationId = "",
    string LayoutMetricId = "",
    bool IsHighlighted = false,
    string HighlightLabel = "")
{
    public bool HasHighlight => IsHighlighted && !string.IsNullOrWhiteSpace(HighlightLabel);

    public string AutomationName => TextParts.Sentences(
        TextParts.Join(": ", Label, Value),
        HasHighlight ? HighlightLabel : null);
}

public sealed record ProviderCreditSummary(
    string Title,
    string Value,
    string Detail,
    bool HasAvailableCredits,
    bool IsExpired)
{
    public string AutomationName => TextParts.Sentences(TextParts.Join(": ", Title, Value), Detail);
}

public sealed class DashboardMetricItem
{
    private DashboardMetricItem(QuotaWindow? window, DashboardMetric? metric)
    {
        Window = window;
        Metric = metric;
    }

    public QuotaWindow? Window { get; }

    public DashboardMetric? Metric { get; }

    public static DashboardMetricItem FromWindow(QuotaWindow window) =>
        new(window ?? throw new ArgumentNullException(nameof(window)), null);

    public static DashboardMetricItem FromMetric(DashboardMetric metric) =>
        new(null, metric ?? throw new ArgumentNullException(nameof(metric)));

    public string Title => Window?.Title ?? string.Empty;

    public double RemainingPercent => Window?.RemainingPercent ?? 0d;

    public double ColorRemainingPercent => Window?.ColorRemainingPercent ?? 0d;

    public string RemainingText => Window?.RemainingText ?? string.Empty;

    public string ResetText => Window?.ResetText ?? string.Empty;

    public bool IsWithinLimit => Window?.IsWithinLimit ?? false;

    public bool IsNearLimit => Window?.IsNearLimit ?? false;

    public string PaceText => Window?.PaceText ?? string.Empty;

    public string PaceAutomationId => Window?.PaceAutomationId ?? string.Empty;

    public string PaceAutomationName => Window?.PaceAutomationName ?? string.Empty;

    public bool HasPace => Window?.HasPace ?? false;

    public string Label => Metric?.Label ?? string.Empty;

    public string Value => Metric?.Value ?? string.Empty;

}

public sealed record ProviderCard(
    string ProviderId,
    string AutomationId,
    string Name,
    string PlanLabel,
    string CapabilityLabel,
    string? NoticeText,
    IReadOnlyList<QuotaWindow> Windows,
    IReadOnlyList<DashboardMetric> Metrics,
    IReadOnlyList<DashboardMetric>? SecondaryMetrics = null,
    string SourceLabel = "",
    string SourceValue = "",
    string ObservedLabel = "",
    string ObservedValue = "",
    string DetailsAutomationName = "",
    bool IsHighlighted = false,
    string HighlightLabel = "",
    IReadOnlyList<QuotaWindow>? SecondaryWindows = null,
    IReadOnlyList<DashboardMetricItem>? OrderedPrimaryMetrics = null,
    IReadOnlyList<DashboardMetricItem>? OrderedOnDemandMetrics = null,
    string? ProviderColorHex = null,
    UsageHeatmapModel? ActivityHeatmap = null,
    ProviderCreditSummary? CreditSummary = null) : INotifyPropertyChanged
{
    private bool _isOnDemandMetricsExpanded;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsOnDemandMetricsExpanded
    {
        get => _isOnDemandMetricsExpanded;
        set
        {
            if (_isOnDemandMetricsExpanded == value)
            {
                return;
            }

            _isOnDemandMetricsExpanded = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(IsOnDemandMetricsExpanded)));
            if (HasHeatmap)
            {
                PropertyChanged?.Invoke(
                    this,
                    new PropertyChangedEventArgs(nameof(IsHeatmapExpanded)));
            }
        }
    }

    public bool HasNotice => !string.IsNullOrWhiteSpace(NoticeText);

    public IReadOnlyList<DashboardMetric> SecondaryMetricItems => SecondaryMetrics ?? [];

    public IReadOnlyList<QuotaWindow> SecondaryWindowItems => SecondaryWindows ?? [];

    public IReadOnlyList<DashboardMetricItem> PrimaryMetricItems =>
        OrderedPrimaryMetrics
        ?? Windows.Select(DashboardMetricItem.FromWindow)
            .Concat(Metrics.Select(DashboardMetricItem.FromMetric))
            .ToArray();

    public IReadOnlyList<DashboardMetricItem> OnDemandMetricItems =>
        OrderedOnDemandMetrics
        ?? SecondaryWindowItems.Select(DashboardMetricItem.FromWindow)
            .Concat(SecondaryMetricItems.Select(DashboardMetricItem.FromMetric))
            .ToArray();

    public bool HasSecondaryMetrics => SecondaryMetricItems.Count > 0;

    public UsageHeatmapModel Heatmap => ActivityHeatmap ?? UsageHeatmapModel.Empty;

    public bool HasHeatmap => Heatmap.HasData;

    public bool IsHeatmapExpanded => IsOnDemandMetricsExpanded && HasHeatmap;

    public bool HasDetails =>
        !string.IsNullOrWhiteSpace(SourceValue) || !string.IsNullOrWhiteSpace(ObservedValue);

    public string DetailsAutomationId => $"{AutomationId}.Details";

    public bool HasHighlight => IsHighlighted && !string.IsNullOrWhiteSpace(HighlightLabel);

    public string CardAutomationName => TextParts.Sentences(Name, HasHighlight ? HighlightLabel : null);
}

public sealed record DashboardSnapshot(
    SampleScenario Scenario,
    string TotalSpendAmount,
    string PeriodLabel,
    string SpendAccessibleName,
    IReadOnlyList<SpendSlice> SpendSlices,
    IReadOnlyList<ProviderCard> Providers,
    string CompactTotalSpendAmount = "",
    long TodayTokens = 0,
    long PeriodTokens = 0,
    long? WeeklyTokens = null)
{
    public bool HasSpend => SpendSlices.Count > 0;

    public string DonutCenterAmount => string.IsNullOrWhiteSpace(CompactTotalSpendAmount)
        ? TotalSpendAmount
        : CompactTotalSpendAmount;
}

public sealed record LocalUsageCard(
    string Title,
    string SourceLabel,
    string PeriodLabel,
    string NoticeText,
    IReadOnlyList<DashboardMetric> Metrics,
    IReadOnlyList<LocalUsagePeriodRow> OtherPeriods,
    LocalUsageSpendBreakdown SpendBreakdown,
    IReadOnlyList<ProviderStatusRow> ProviderStatuses,
    UsageHeatmapModel? ActivityHeatmap = null,
    bool IsNoticeImportant = false)
{
    public bool HasData => Metrics.Count > 0;

    public DashboardMetric TotalTokensMetric => FindMetric(
        "UsageProductCard.TotalTokens");

    public UsageHeatmapModel Heatmap => ActivityHeatmap ?? UsageHeatmapModel.Empty;

    public string ExpandedNoticeText => IsNoticeImportant ? string.Empty : NoticeText;

    private DashboardMetric FindMetric(string automationId) => Metrics.FirstOrDefault(metric =>
        string.Equals(metric.AutomationId, automationId, StringComparison.Ordinal))
        ?? new DashboardMetric(string.Empty, string.Empty, automationId);
}

public sealed record ProviderCapabilityRow(
    string Label,
    string Value,
    string AutomationId)
{
    public string AutomationName => $"{Label}: {Value}";
}

public enum ProviderStatusKind
{
    Neutral,
    Available,
    Partial,
    Missing,
    Pending,
    Blocked,
}

public sealed record ProviderStatusRow(
    string ProviderId,
    string Name,
    string RootState,
    string RecoveryText,
    IReadOnlyList<ProviderCapabilityRow> Capabilities,
    string AutomationId)
{
    public ProviderStatusKind StatusKind { get; init; } = ProviderStatusKind.Neutral;

    public string CompactState { get; init; } = RootState;

    /// <summary>The claude-swap or code-swap accounts listed under this provider.</summary>
    public IReadOnlyList<ProviderAccountChoice> Accounts { get; init; } = [];
    public bool HasAccounts => Accounts.Count > 0;

    /// <summary>The one account the tool is signed in with, when it has no switcher accounts.</summary>
    public AccountIdentity? Identity { get; init; }
    public bool HasIdentity => Identity is not null && !HasAccounts;
    public string IdentityAutomationId => $"{AutomationId}.Identity";

    /// <summary>"3 accounts" under the name of a provider with switcher accounts.</summary>
    public string AccountsSummary { get; init; } = "";
    public bool HasAccountsSummary => AccountsSummary.Length > 0;

    /// <summary>The coverage is a kept earlier reading because the latest read did not complete.</summary>
    public bool IsLastReliable { get; init; }

    public string StatusGlyph => StatusKind switch
    {
        ProviderStatusKind.Available => "\uE73E",
        ProviderStatusKind.Partial => "\uE7BA",
        ProviderStatusKind.Missing => "\uE711",
        ProviderStatusKind.Pending => "\uE823",
        ProviderStatusKind.Blocked => "\uE711",
        _ => "\uE946",
    };

    public string DetailsAutomationId => $"{AutomationId}.Details";

    /// <summary>The same reading as the details flyout: state, one row per capability, then what to do.</summary>
    public TooltipContent Tooltip => new(Name)
    {
        Status = RootState,
        IsStatusAttention = StatusKind is ProviderStatusKind.Partial or ProviderStatusKind.Missing or ProviderStatusKind.Blocked,
        Rows = Capabilities.Select(capability => new TooltipRow(capability.Label, capability.Value)).ToArray(),
        Note = RecoveryText,
    };

    public string AutomationName => TextParts.Sentences(
        new[] { Name, RootState }
            .Concat(Capabilities.Select(capability => capability.AutomationName))
            .Append(RecoveryText));
}

public sealed record LocalUsagePeriodRow(
    string Label,
    string CostText,
    string DetailText,
    string AutomationId,
    string AutomationName);

public sealed record LocalUsageModelRow(
    string AgentId,
    string AgentName,
    string ModelName,
    string ReportedText,
    string EstimatedText,
    string CoverageText,
    string AutomationId,
    string Title,
    string AutomationName);

public sealed record LocalUsageSpendBreakdown(
    string Title,
    string SummaryText,
    string TotalText,
    string AccessibleName,
    IReadOnlyList<SpendSlice> AgentSlices,
    IReadOnlyList<LocalUsageModelRow> Models,
    string CompactTotalText = "")
{
    public bool HasAgentSpend => AgentSlices.Count > 0;

    public bool HasModels => Models.Count > 0;

    public bool HasContent => HasAgentSpend || HasModels;

}
