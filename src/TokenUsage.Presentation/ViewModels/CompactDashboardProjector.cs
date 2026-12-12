using System.Globalization;
using TokenUsage.App.Controls;
using TokenUsage.App.Localization;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.App.ViewModels.Reports;
using TokenUsage.Core.Layout;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;

namespace TokenUsage.App.ViewModels;

public sealed record CompactDashboardProjection(
    IReadOnlyList<DashboardProviderSummary> ProviderSummaries,
    IReadOnlyList<DashboardProviderSummary> PeriodProviderSummaries,
    IReadOnlyList<DashboardProviderOption> ProviderOptions,
    IReadOnlyList<SpendSlice> GlobalSpendSlices,
    UsageHeatmapModel GlobalHeatmap,
    IReadOnlyList<DashboardActivitySummary> GlobalActivity,
    IReadOnlyList<QuotaWindow> GlobalCodexLimits,
    IReadOnlyList<QuotaWindow> GlobalClaudeLimits,
    IReadOnlyList<QuotaWindow> GlobalOtherLimits,
    string GlobalCostText,
    string GlobalDonutCenterText,
    string GlobalFooterText,
    string GlobalTokensText,
    string? GlobalCostBreakdownText,
    string? SelectedProviderId,
    UsageHeatmapModel SelectedProviderHeatmap,
    UsageReportTrendDataset SelectedProviderTrend,
    IReadOnlyList<QuotaWindow> SelectedProviderLimits,
    string EmptyPeriodText = "");

public static class CompactDashboardProjector
{
    /// <summary>Providers whose windows share one global group after Codex and Claude, in display order.</summary>
    public static IReadOnlyList<string> OtherLimitProviderIds { get; } =
        ["zcode", .. CliQuotaDashboardProjector.ProviderIds];

    public static CompactDashboardProjection Create(
        DateOnly today,
        IReadOnlyList<DailyUsageRollup> rollups,
        IReadOnlyList<string> detectedProviderIds,
        bool isSampleMode,
        DashboardSnapshot? activeSample,
        LocalUsageCard localUsage,
        string? selectedProviderId,
        Func<string, string> getString,
        Func<string, IReadOnlyList<QuotaWindow>> getProviderLimits,
        bool includeVisualizations = true,
        int periodDays = UsagePeriodPolicy.RollingDisplayDays)
    {
        ArgumentNullException.ThrowIfNull(rollups);
        ArgumentNullException.ThrowIfNull(detectedProviderIds);
        ArgumentNullException.ThrowIfNull(localUsage);
        ArgumentNullException.ThrowIfNull(getString);
        ArgumentNullException.ThrowIfNull(getProviderLimits);

        if (isSampleMode)
        {
            rollups = [];
            detectedProviderIds = [];
            localUsage = LocalUsageCardProjector.Create([], today, getString);
        }

        var limitsByProvider = new Dictionary<string, IReadOnlyList<QuotaWindow>>(
            StringComparer.Ordinal);
        IReadOnlyList<QuotaWindow> GetLimitsOnce(string providerId)
        {
            if (!limitsByProvider.TryGetValue(providerId, out IReadOnlyList<QuotaWindow>? limits))
            {
                limits = getProviderLimits(providerId);
                limitsByProvider.Add(providerId, limits);
            }

            return limits;
        }

        DateOnly from = UsagePeriodPolicy.RollingDisplayStart(today);
        DateOnly periodStart = isSampleMode ? from : today.AddDays(1 - periodDays);
        DailyUsageRollup[] windowed = rollups
            .Where(rollup => rollup.Date >= from && rollup.Date <= today)
            .ToArray();
        DashboardProviderSummary[] summaries = isSampleMode && windowed.Length == 0
            ? CreateFallbackProviderSummaries(activeSample, getString)
            : CreateProviderSummaries(windowed, detectedProviderIds, today, from, getString);
        DashboardProviderSummary[] periodSummaries = periodStart == from
            ? summaries
            : CreateProviderSummaries(windowed, detectedProviderIds, today, periodStart, getString);
        string? nextSelectedId = summaries.Any(summary => string.Equals(
            summary.ProviderId,
            selectedProviderId,
            StringComparison.Ordinal))
                ? selectedProviderId
                : summaries.FirstOrDefault(summary => string.Equals(
                    summary.ProviderId,
                    "codex",
                    StringComparison.Ordinal))?.ProviderId
                    ?? summaries.FirstOrDefault()?.ProviderId;
        DashboardProviderOption[] options = summaries
            .Select(summary => new DashboardProviderOption(
                summary.ProviderId,
                summary.Name,
                string.Equals(
                    summary.ProviderId,
                    nextSelectedId,
                    StringComparison.Ordinal)))
            .ToArray();
        string missing = getString("CodexUsageMissing");
        SpendSlice[] spendSlices = periodSummaries
            .Where(summary => summary.CostUsd > 0m)
            .Select(summary => new SpendSlice(
                summary.ProviderId,
                summary.Name,
                decimal.ToDouble(summary.CostUsd),
                summary.CostText,
                summary.ColorHex,
                summary.TokensText == missing
                    ? summary.CostText
                    : $"{summary.TokensText} · {summary.CostText}"))
            .ToArray();
        decimal totalCost = periodSummaries.Sum(summary => summary.CostUsd);
        long totalTokens = periodSummaries.Sum(summary => summary.TotalTokens);
        bool hasData = periodSummaries.Any(summary => summary.HasData);
        bool hasCostData = periodSummaries.Any(summary => summary.HasCostData);
        // A quiet period is a measured zero once any usage is stored, not missing data.
        DateOnly? lastActivity = hasData || isSampleMode || rollups.Count == 0
            ? null
            : rollups.Max(rollup => rollup.Date);
        string emptyPeriodText = lastActivity is DateOnly last
            ? string.Format(
                CultureInfo.CurrentCulture,
                getString(periodDays switch
                {
                    1 => "CompactEmptyTodayFormat",
                    7 => "CompactEmpty7DaysFormat",
                    _ => "CompactEmpty30DaysFormat",
                }),
                last.ToString("ddd d MMM", CultureInfo.CurrentCulture))
            : string.Empty;
        string globalCostText = isSampleMode && activeSample is not null
            ? activeSample.TotalSpendAmount
            : hasCostData || lastActivity is not null
                ? UsageValueFormatter.Usd(totalCost, getString)
                : getString(hasData
                    ? "CompactCostUnavailable"
                    : "CodexUsageMissing");
        // The headline blends provider-reported dollars with catalog estimates;
        // the split keeps subscription costs readable apart from API-list value.
        string? globalCostBreakdownText = null;
        if (windowed.Length > 0 && totalCost > 0m && activeSample is null)
        {
            var periodRollups = windowed.Where(rollup => rollup.Date >= periodStart);
            decimal reportedTotal = periodRollups.Sum(rollup => rollup.ReportedCostUsd ?? 0m);
            decimal estimatedTotal = periodRollups.Sum(rollup => rollup.EstimatedCostUsd ?? 0m);
            globalCostBreakdownText = string.Format(
                CultureInfo.CurrentCulture,
                getString("CompactGlobalCostBreakdownFormat"),
                UsageValueFormatter.Usd(reportedTotal, getString),
                UsageValueFormatter.Usd(estimatedTotal, getString));
        }

        string globalTokensText = isSampleMode && activeSample is not null
            ? FormatTokens(activeSample.PeriodTokens, getString)
            : hasData || lastActivity is not null
                ? FormatTokens(totalTokens, getString)
                : missing;
        UsageHeatmapModel heatmap = !includeVisualizations ? UsageHeatmapModel.Empty : windowed.Length == 0
            ? localUsage.Heatmap
            : UsageHeatmapProjector.Create(
                windowed,
                today,
                getString,
                "CompactUsageHeatmap");
        CompactSelectedProviderProjection selected = includeVisualizations ? CreateSelectedProvider(
            nextSelectedId,
            rollups,
            today,
            getString,
            GetLimitsOnce,
            periodDays) : new CompactSelectedProviderProjection(UsageHeatmapModel.Empty,
                UsageReportTrendDataset.Empty, nextSelectedId is null ? [] : GetLimitsOnce(nextSelectedId));
        return new CompactDashboardProjection(
            summaries,
            periodSummaries,
            options,
            spendSlices,
            heatmap,
            isSampleMode && windowed.Length == 0 && activeSample is not null
                ? CreateActivitySummaries(
                    activeSample.TodayTokens, activeSample.WeeklyTokens, activeSample.PeriodTokens, getString, false)
                : CreateActivitySummaries(
                    SumSince(windowed, today, 1) ?? 0,
                    SumSince(windowed, today, 7),
                    summaries.Sum(summary => summary.TotalTokens),
                    getString,
                    !isSampleMode),
            GetLimitsOnce("codex"),
            GetLimitsOnce("claude"),
            OtherLimitProviderIds.SelectMany(GetLimitsOnce).ToArray(),
            globalCostText,
            spendSlices.Length == 0 ? "—" : string.Format(CultureInfo.CurrentCulture,
                getString(spendSlices.Length == 1 ? "CompactSpendProvider" : "CompactSpendProviders"), spendSlices.Length),
            string.Format(
                CultureInfo.CurrentCulture,
                getString("CompactGlobalFooterFormat"),
                globalCostText),
            globalTokensText,
            globalCostBreakdownText,
            nextSelectedId,
            selected.Heatmap,
            selected.Trend,
            selected.Limits,
            emptyPeriodText);
    }

    public static CompactSelectedProviderProjection CreateSelectedProvider(
        string? providerId,
        IReadOnlyList<DailyUsageRollup> rollups,
        DateOnly today,
        Func<string, string> getString,
        Func<string, IReadOnlyList<QuotaWindow>> getProviderLimits,
        int periodDays)
    {
        ArgumentNullException.ThrowIfNull(rollups);
        ArgumentNullException.ThrowIfNull(getString);
        ArgumentNullException.ThrowIfNull(getProviderLimits);
        if (string.IsNullOrWhiteSpace(providerId))
        {
            return CompactSelectedProviderProjection.Empty;
        }

        DailyUsageRollup[] providerRollups = rollups
            .Where(rollup => string.Equals(
                rollup.AgentId.Value,
                providerId,
                StringComparison.Ordinal))
            .ToArray();
        DateOnly periodStart = today.AddDays(1 - periodDays);
        UsageReportTrendDay[] days = Enumerable.Range(0, periodDays)
            .Select(offset => periodStart.AddDays(offset))
            .Select(date => new UsageReportTrendDay(
                date,
                date.ToString("d MMM", CultureInfo.CurrentCulture)))
            .ToArray();
        var dailyTokens = providerRollups
            .Where(rollup => rollup.Date >= periodStart && rollup.Date <= today)
            .GroupBy(rollup => rollup.Date)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Tokens.Total));
        (double Value, UsageTrendPointKind Kind)[] points = days
            .Select(day => dailyTokens.TryGetValue(day.Date, out long tokens)
                ? ((double)tokens, UsageTrendPointKind.Measured)
                : (0d, UsageTrendPointKind.Unobserved))
            .ToArray();
        return new CompactSelectedProviderProjection(
            providerRollups.Length == 0
                ? UsageHeatmapModel.Empty
                : UsageHeatmapProjector.Create(
                    providerRollups,
                    today,
                    getString,
                    $"ProviderUsageHeatmap.{providerId}"),
            providerRollups.Length == 0
                ? UsageReportTrendDataset.Empty
                : new UsageReportTrendDataset(
                    UsageReportMetric.Tokens,
                    days,
                    [
                        new UsageReportTrendSeries(
                            providerId,
                            providerId,
                            ProviderDisplayName.Resolve(providerId, getString),
                            ProviderColorPreference.Resolve(providerId, customColorHex: null),
                            points.Select(item => item.Value).ToArray())
                        {
                            PointKinds = points.Select(item => item.Kind).ToArray(),
                        },
                    ]),
            getProviderLimits(providerId));
    }

    private static DashboardProviderSummary[] CreateProviderSummaries(
        IReadOnlyList<DailyUsageRollup> rollups,
        IReadOnlyList<string> providerIds,
        DateOnly today,
        DateOnly periodStart,
        Func<string, string> getString)
    {
        var grouped = rollups
            .GroupBy(rollup => rollup.AgentId.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        decimal totalCost = rollups
            .Where(item => item.Date >= periodStart)
            .Sum(item => (item.ReportedCostUsd ?? 0m) + (item.EstimatedCostUsd ?? 0m));

        // Source presence can disappear after cleanup or a failed refresh. Stored
        // usage still belongs in the provider list and in the displayed totals.
        return providerIds.Concat(grouped.Keys).Distinct(StringComparer.Ordinal)
            .Select(providerId =>
            {
                DailyUsageRollup[] history = grouped.GetValueOrDefault(providerId) ?? [];
                DailyUsageRollup[] items = history.Where(item => item.Date >= periodStart).ToArray();
                bool hasData = items.Length > 0;
                bool hasCostData = items.Any(item =>
                    item.ReportedCostUsd is not null || item.EstimatedCostUsd is not null);
                bool isPartial = items.Any(item => item.Coverage is
                    CoverageKind.Partial or CoverageKind.SummaryOnly);
                bool hasUnpricedData = items.Any(item =>
                    item.UnpricedTokens > 0 || item.Coverage == CoverageKind.Unpriced);
                decimal cost = items.Sum(item =>
                    (item.ReportedCostUsd ?? 0m) + (item.EstimatedCostUsd ?? 0m));
                long tokens = items.Sum(item => item.Tokens.Total);
                double share = totalCost > 0 ? decimal.ToDouble(cost * 100m / totalCost) : 0d;
                string name = ProviderDisplayName.Resolve(providerId, getString);
                string costAccessibilityText = !hasData
                    ? getString("CodexUsageMissing")
                    : hasCostData
                        ? UsageValueFormatter.Usd(cost, getString)
                        : getString("CompactCostUnavailable");
                string costText = hasData && !hasCostData
                    ? "—"
                    : costAccessibilityText;
                string tokensText = hasData
                    ? FormatTokens(tokens, getString)
                    : getString("CodexUsageMissing");
                string detailText = !hasData ? "—"
                    : share is > 0d and < 0.1d ? string.Format(CultureInfo.CurrentCulture, "<{0:0.0}%", 0.1)
                    : string.Format(CultureInfo.CurrentCulture, "{0:0.#}%", share);
                var daily = new long?[today.DayNumber - periodStart.DayNumber + 1];
                foreach (DailyUsageRollup item in items)
                {
                    int index = item.Date.DayNumber - periodStart.DayNumber;
                    daily[index] = (daily[index] ?? 0) + item.Tokens.Total;
                }
                // Keep the tooltip on screen for a month of readings.
                int step = daily.Length > 7 ? 3 : 1;
                var trendRows = new List<TooltipRow>();
                for (int i = 0; i < daily.Length && hasData; i += step)
                {
                    DateOnly start = periodStart.AddDays(i);
                    long?[] readings = daily[i..Math.Min(i + step, daily.Length)];
                    string dates = step == 1 ? start.ToString("ddd d MMM", CultureInfo.CurrentCulture)
                        : $"{start:d MMM} – {start.AddDays(readings.Length - 1):d MMM}";
                    string value = readings.Any(v => v.HasValue)
                        ? readings.Sum().GetValueOrDefault().ToString("N0", CultureInfo.CurrentCulture)
                        : getString("CodexUsageMissing");
                    trendRows.Add(new TooltipRow(dates, value));
                }
                string trendTitle = TextParts.Join(" · ", name, getString(daily.Length switch
                {
                    1 => "CompactActivityToday",
                    7 => "LocalUsagePeriod7Days",
                    _ => "CompactPeriod30Days",
                }));
                string[] coverage =
                [
                    .. isPartial ? [getString("UsageReportCoveragePartial")] : Array.Empty<string>(),
                    .. hasUnpricedData ? [getString("UsageReportCoverageUnpriced")] : Array.Empty<string>(),
                ];
                TooltipContent tooltip = hasData
                    ? new TooltipContent(name)
                    {
                        Status = TextParts.Join(" · ", coverage),
                        IsStatusAttention = coverage.Length > 0,
                        Rows =
                        [
                            new(getString("UsageHeatmapTooltipTokensLabel"), tokens.ToString("N0", CultureInfo.CurrentCulture)),
                            new(getString("UsageHeatmapTooltipCostLabel"), hasCostData ? costAccessibilityText : getString("TooltipValueUnavailable")),
                            .. hasCostData ? [new TooltipRow(getString("ProviderTooltipShareLabel"), detailText)] : Array.Empty<TooltipRow>(),
                        ],
                    }
                    : new TooltipContent(name) { Summary = getString("ProviderStatusNoData") };
                return new DashboardProviderSummary(
                    providerId,
                    name,
                    cost,
                    tokens,
                    share,
                    costText,
                    tokensText,
                    detailText,
                    hasData
                        ? TextParts.Sentences($"{name}: {tokensText}, {costAccessibilityText}", TextParts.Join(", ", coverage))
                        : $"{name}: {getString("ProviderStatusNoData")}",
                    ProviderColorPreference.Resolve(providerId, customColorHex: null),
                    $"CompactProvider.{providerId}",
                    hasData,
                    hasCostData,
                    isPartial,
                    hasUnpricedData)
                {
                    UnpricedTokens = items.Sum(item => item.UnpricedTokens),
                    DailyTokens = hasData ? daily : [],
                    TrendDetail = hasData ? TextParts.Sentences(trendRows.Select(row => $"{row.Label}: {row.Value}").Prepend(trendTitle)) : null,
                    TrendTooltip = hasData ? new TooltipContent(trendTitle) { Rows = trendRows } : null,
                    Tooltip = tooltip,
                };
            })
            .ToArray();
    }

    private static DashboardProviderSummary[] CreateFallbackProviderSummaries(
        DashboardSnapshot? activeSample,
        Func<string, string> getString)
    {
        ArgumentNullException.ThrowIfNull(getString);
        if (activeSample?.SpendSlices is not { Count: > 0 } slices)
        {
            return [];
        }

        double total = slices.Sum(slice => Math.Max(0, slice.Amount));
        return slices.Select(slice =>
        {
            double share = total <= 0 ? 0 : slice.Amount * 100 / total;
            decimal cost = Convert.ToDecimal(slice.Amount, CultureInfo.InvariantCulture);
            string costText = string.IsNullOrWhiteSpace(slice.LegendAmountText)
                ? UsageValueFormatter.Usd(cost, getString)
                : slice.LegendAmountText;
            string? tokens = activeSample.Providers
                .FirstOrDefault(provider => provider.ProviderId == slice.ProviderId)?
                .Metrics.FirstOrDefault(metric => metric.LayoutMetricId == "usage.tokens.30d")?.Value;
            string tokensText = tokens is null
                ? getString("CodexUsageMissing")
                : $"{tokens} {getString("CompactActivityTokens")}";
            return new DashboardProviderSummary(
                slice.ProviderId,
                slice.ProviderName,
                cost,
                0,
                share,
                costText,
                tokensText,
                string.Format(CultureInfo.CurrentCulture, "{0:0.#}%", share),
                $"{slice.ProviderName}: {tokensText}, {costText}",
                slice.ColorHex ?? ProviderColorPreference.Resolve(slice.ProviderId, customColorHex: null),
                $"CompactProvider.{slice.ProviderId}")
            {
                Tooltip = TooltipProjector.SpendSlice(slice, share, getString),
            };
        }).ToArray();
    }

    private static string FormatTokens(long tokens, Func<string, string> getString) =>
        $"{UsageValueFormatter.CompactTokens(tokens)} {getString("CompactActivityTokens")}";

    private static long? SumSince(IReadOnlyList<DailyUsageRollup> rollups, DateOnly today, int days)
    {
        DateOnly from = today.AddDays(1 - days);
        long? total = null;
        foreach (DailyUsageRollup rollup in rollups)
        {
            if (rollup.Date >= from && rollup.Date <= today)
            {
                total = checked((total ?? 0) + rollup.Tokens.Total);
            }
        }

        return total;
    }

    private static IReadOnlyList<DashboardActivitySummary> CreateActivitySummaries(
        long todayTokens,
        long? weeklyTokens,
        long periodTokens,
        Func<string, string> getString,
        bool isEnabled) =>
        [
            new(
                1,
                "CompactPeriod.Today",
                getString("CompactActivityToday"),
                UsageValueFormatter.CompactTokens(todayTokens),
                getString("CompactActivityTokens"),
                isEnabled),
            new(
                7,
                "CompactPeriod.7Days",
                getString("LocalUsagePeriod7Days"),
                weeklyTokens is long observedTokens
                    ? UsageValueFormatter.CompactTokens(observedTokens)
                    : getString("CodexUsageMissing"),
                weeklyTokens.HasValue ? getString("CompactActivityTokens") : string.Empty,
                isEnabled),
            new(
                UsagePeriodPolicy.RollingDisplayDays,
                "CompactPeriod.30Days",
                getString("CompactActivity30Days"),
                UsageValueFormatter.CompactTokens(periodTokens),
                getString("CompactActivityTokens"),
                isEnabled),
        ];
}

public sealed record CompactSelectedProviderProjection(
    UsageHeatmapModel Heatmap,
    UsageReportTrendDataset Trend,
    IReadOnlyList<QuotaWindow> Limits)
{
    public static CompactSelectedProviderProjection Empty { get; } = new(
        UsageHeatmapModel.Empty,
        UsageReportTrendDataset.Empty,
        []);
}
