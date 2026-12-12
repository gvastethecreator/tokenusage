using System.Globalization;
using TokenUsage.Core.Automation;
using TokenUsage.Core.Layout;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.Catalog;

namespace TokenUsage.App.ViewModels.Reports;

public enum ReportTone { Neutral, Up, Down, Warning, Critical }
public enum ReportSection { Tokens, Cost, Limits }

/// <summary>Inclusive civil-day range. The comparison period is the same length, right before it.</summary>
public sealed record ReportPeriod(DateOnly From, DateOnly To)
{
    public const int AllHistoryDays = 0;
    public bool IsAllHistory { get; init; }
    public int Days => To.DayNumber - From.DayNumber + 1;
    public ReportPeriod? Previous => IsAllHistory ? null : new(From.AddDays(-Days), From.AddDays(-1));
    public static ReportPeriod LastDays(DateOnly today, int days) => days == AllHistoryDays
        ? new(DateOnly.MinValue, today) { IsAllHistory = true }
        : new(today.AddDays(-(days - 1)), today);
}

public sealed record ReportKpi(string Label, string Value, string Detail, ReportTone Tone, ReportSection Section = ReportSection.Tokens)
{
    public bool IsPlaceholder { get; init; }
}

public sealed record ReportSeries(string AgentId, string Name, string ColorHex);

public sealed record ReportDay(DateOnly Date, IReadOnlyList<long?> Tokens, long PreviousTotal)
{
    public DateOnly? EndDate { get; init; }
    public bool HasUsage { get; init; } = true;
    public bool HasPreviousUsage { get; init; } = true;
    public IReadOnlyList<long?> ModelTokens { get; init; } = [];
    public IReadOnlyList<decimal?> Costs { get; init; } = [];
    public long Total => Tokens.Sum() ?? 0;
}

public sealed record ReportDaily(IReadOnlyList<ReportSeries> Series, IReadOnlyList<ReportDay> Days)
{
    public bool HasComparison { get; init; } = true;
    public IReadOnlyList<ReportSeries> Models { get; init; } = [];
    public IReadOnlyList<int> LeadingModels { get; init; } = [];
    public bool HasCost => Days.Any(day => day.Costs.Any(cost => cost.HasValue));
}

public sealed record ReportModelSelection(ReportDaily Daily, IReadOnlyList<int> Models);

public sealed record ReportStep(string Label, string Detail, long Tokens, bool IsTotal);

public sealed record ReportRow(string Name, string? ProviderId, string Tokens, string Delta, ReportTone DeltaTone,
    string Share, string ActiveDays, double SharePercent);

public enum ReportGrouping { Agent, Model, Day }

/// <summary>Used percent over the fraction of a cycle that had elapsed (both 0..1 and 0..100).</summary>
public readonly record struct ReportPoint(double Elapsed, double Used);

public sealed record ReportCurve(IReadOnlyList<ReportPoint> Points);

public sealed record ReportPace(string Title, string ProviderId, string Used, string Verdict, ReportTone Tone,
    ReportCurve Current, IReadOnlyList<ReportCurve> Previous, double? ProjectedAtReset)
{
    public DateTimeOffset? Start { get; init; }
    public DateTimeOffset? End { get; init; }
    public DateTimeOffset? ExpectedResetAt { get; init; }
    public TimeSpan? UntilDepletion { get; init; }
}

public sealed record ReportReset(string Quota, string Cycle, string EndUsed, string Tokens, string TokensPerPercent,
    string Change, ReportTone ChangeTone);

/// <summary>One quota window's cycles with their observations and, when attributable, the tokens spent in each.</summary>
public sealed record ReportQuotaInput(string Title, string ProviderId, IReadOnlyList<QuotaResetCycle> Cycles,
    IReadOnlyDictionary<DateTimeOffset, IReadOnlyList<QuotaObservation>> Observations,
    IReadOnlyDictionary<DateTimeOffset, long>? CycleTokens);

/// <summary>
/// Turns two period reports and the recorded quota cycles into what the report shows. Pure: no
/// I/O and no UI types, so every number on the page can be checked here.
/// </summary>
public static class ReportProjection
{
    public const int WaterfallMovers = 5;

    public static IReadOnlyList<ReportKpi> Kpis(UsageReport? current, UsageReport? previous, ReportPeriod period,
        DateTimeOffset now, IReadOnlyList<ReportPace> paces, Func<string, string> text)
    {
        long? tokens = current?.Totals.Tokens.Total;
        long previousTokens = previous?.Totals.Tokens.Total ?? 0;
        decimal? cost = KnownCost(current?.Totals), previousCost = KnownCost(previous?.Totals);
        string? costDetail = null;
        ReportTone costTone = ReportTone.Neutral;
        if (current is not null && previous is not null
            && (current.Totals.UnpricedTokens > 0 || previous.Totals.UnpricedTokens > 0))
            costDetail = text("ReportCostComparisonIncomplete");
        else if (cost is decimal spend && previousCost is decimal priorSpend && priorSpend > 0)
        {
            costDetail = Format(text("ReportCostDetailFormat"), Change(spend, priorSpend));
            costTone = Tone(spend, priorSpend);
        }

        DateOnly today = DateOnly.FromDateTime(now.ToLocalTime().DateTime);
        long todayTokens = current?.Days.FirstOrDefault(day => day.Date == today)?.Metrics.Tokens.Total ?? 0;
        UsageDayReport? tokenPeak = current?.Days.MaxBy(day => day.Metrics.Tokens.Total);
        UsageDayReport? costPeak = current?.Days.Where(day => KnownCost(day.Metrics).HasValue)
            .MaxBy(day => day.Metrics.TotalCostUsd);
        int atRisk = paces.Count(pace => pace.Tone is ReportTone.Warning or ReportTone.Critical);
        ReportPace? nextReset = paces.Where(pace => pace.ExpectedResetAt > now).MinBy(pace => pace.ExpectedResetAt);
        ReportPace? firstDepletion = paces.Where(pace => pace.UntilDepletion.HasValue).MinBy(pace => pace.UntilDepletion);

        return
        [
            Card("ReportKpiTokens", TokenText(tokens),
                tokens is long total && previousTokens > 0
                    ? Format(text("ReportVsPreviousFormat"), Change(total, previousTokens)) : null,
                Tone(tokens ?? 0, previousTokens)),
            Card("ReportKpiDaily", TokenText(tokens / (double)period.Days),
                tokens.HasValue ? Format(text("ReportTodayFormat"), UsageValueFormatter.CompactTokens(todayTokens)) : null),
            Card("ReportKpiPeakTokens", TokenText(tokenPeak?.Metrics.Tokens.Total),
                tokenPeak is null ? null : UsageValueFormatter.ShortDate(tokenPeak.Date)),
            Card("ReportKpiProviders", current?.Agents.Count.ToString("N0", CultureInfo.CurrentCulture)),
            Card("ReportKpiCost", CostText(cost), costDetail, costTone, ReportSection.Cost),
            Card("ReportKpiDailyCost", CostText(cost / period.Days),
                cost.HasValue ? text("ReportKpiPerCalendarDay") : null, section: ReportSection.Cost),
            Card("ReportKpiPeakCost", CostText(costPeak?.Metrics.TotalCostUsd),
                costPeak is null ? null : UsageValueFormatter.ShortDate(costPeak.Date), section: ReportSection.Cost),
            Card("ReportKpiUnpriced", TokenText(current?.Totals.UnpricedTokens),
                current is null ? null : text("ReportKpiUnpricedDetail"), section: ReportSection.Cost),
            Card("ReportKpiRisk", paces.Count == 0 ? null : Format(text("ReportRiskValueFormat"), atRisk, paces.Count),
                paces.Count == 0 ? null : text(atRisk == 0 ? "ReportRiskNone" : "ReportRiskSome"),
                atRisk == 0 ? ReportTone.Neutral : ReportTone.Warning, ReportSection.Limits),
            Card("ReportKpiNextReset", nextReset?.ExpectedResetAt is { } reset ? DurationText(reset - now) : null,
                nextReset?.Title, nextReset?.Tone ?? ReportTone.Neutral, ReportSection.Limits),
            // With readings but no projected depletion, the best case is stated rather than left blank.
            Card("ReportKpiDepletion", firstDepletion?.UntilDepletion is { } depletion
                    ? Format(text("ReportKpiProjectedDurationFormat"), DurationText(depletion))
                    : paces.Count > 0 ? text("ReportKpiDepletionNone") : null,
                firstDepletion?.Title ?? (paces.Count > 0 ? text("ReportKpiDepletionNoneDetail") : null),
                firstDepletion?.Tone ?? ReportTone.Neutral, ReportSection.Limits),
        ];

        ReportKpi Card(string label, string? value, string? detail = null, ReportTone tone = ReportTone.Neutral,
            ReportSection section = ReportSection.Tokens) => new(text(label), value ?? "—", detail ?? "", tone, section);
        static string? TokenText(double? value) => value is double count ? UsageValueFormatter.CompactTokens(count) : null;
        string? CostText(decimal? value) => value is decimal amount ? UsageValueFormatter.Usd(amount, text) : null;
        static decimal? KnownCost(UsageReportMetrics? metrics) =>
            metrics is { ReportedCostUsd: not null } or { EstimatedCostUsd: not null } ? metrics.TotalCostUsd : null;
    }

    public static ReportDaily Daily(UsageReport current, UsageReport? previous, ReportPeriod period)
    {
        ReportSeries[] series = current.Agents.OrderByDescending(agent => agent.Metrics.Tokens.Total)
            .Select(agent => new ReportSeries(agent.AgentId.Value, AgentName(agent.AgentId.Value),
                ProviderColorPreference.Resolve(agent.AgentId.Value, customColorHex: null)))
            .ToArray();
        var models = current.Models.OrderBy(model => model.AgentId.Value, StringComparer.Ordinal)
            .ThenBy(model => model.ModelId.Value, StringComparer.Ordinal)
            .ThenBy(model => model.ModelProviderId?.Value, StringComparer.Ordinal).ToArray();
        var modelIndex = models.Select((model, index) => ((model.AgentId, model.ModelProviderId, model.ModelId), index))
            .ToDictionary(item => item.Item1, item => item.index);
        var providerVariants = new Dictionary<string, int>(StringComparer.Ordinal);
        ReportSeries[] modelSeries = models.Select(model =>
        {
            string agent = model.AgentId.Value;
            string provider = model.ModelProviderId?.Value switch
            {
                "openai" => "codex",
                "anthropic" => "claude",
                "xai" => "grok",
                "google" => "antigravity",
                string id => id,
                _ => agent,
            };
            int variant = providerVariants.GetValueOrDefault(provider);
            providerVariants[provider] = variant + 1;
            return new ReportSeries(agent, $"{AgentName(agent)} · {model.ModelId.Value}",
                ModelColor(provider, variant));
        }).ToArray();
        int bucketSize = (period.Days + 89) / 90;
        int bucketCount = (period.Days + bucketSize - 1) / bucketSize;
        var seriesIndex = series.Select((item, index) => (item.AgentId, index))
            .ToDictionary(item => item.AgentId, item => item.index);
        var tokens = new long?[bucketCount][];
        var modelTokens = new long?[bucketCount][];
        var costs = new decimal?[bucketCount][];
        var present = new bool[bucketCount];
        for (int index = 0; index < bucketCount; index++)
        {
            tokens[index] = new long?[series.Length];
            modelTokens[index] = new long?[models.Length];
            costs[index] = new decimal?[series.Length];
        }

        foreach (UsageAgentDayReport day in current.AgentDays)
        {
            int offset = day.Date.DayNumber - period.From.DayNumber;
            if (offset < 0 || offset >= period.Days || !seriesIndex.TryGetValue(day.AgentId.Value, out int column)) continue;
            int index = offset / bucketSize;
            tokens[index][column] = checked((tokens[index][column] ?? 0) + day.Metrics.Tokens.Total);
            if (day.Metrics.ReportedCostUsd is not null || day.Metrics.EstimatedCostUsd is not null)
                costs[index][column] = (costs[index][column] ?? 0m) + day.Metrics.TotalCostUsd;
            present[index] = true;
        }

        foreach (UsageModelDayReport day in current.ModelDays)
        {
            int offset = day.Date.DayNumber - period.From.DayNumber;
            if (offset < 0 || offset >= period.Days) continue;
            int column = modelIndex[(day.AgentId, day.ModelProviderId, day.ModelId)];
            int index = offset / bucketSize;
            modelTokens[index][column] = checked((modelTokens[index][column] ?? 0) + day.Metrics.Tokens.Total);
        }

        var previousTokens = new long[bucketCount];
        var previousPresent = new bool[bucketCount];
        if (previous is not null && period.Previous is { } compare)
        {
            foreach (UsageDayReport day in previous.Days)
            {
                int offset = day.Date.DayNumber - compare.From.DayNumber;
                if (offset < 0 || offset >= period.Days) continue;
                int index = offset / bucketSize;
                previousTokens[index] = checked(previousTokens[index] + day.Metrics.Tokens.Total);
                previousPresent[index] = true;
            }
        }

        var days = new ReportDay[bucketCount];
        for (int index = 0; index < bucketCount; index++)
        {
            int offset = index * bucketSize;
            DateOnly date = period.From.AddDays(offset);
            days[index] = new ReportDay(date, tokens[index], previousTokens[index])
            {
                EndDate = bucketSize > 1 ? period.From.AddDays(Math.Min(period.Days, offset + bucketSize) - 1) : null,
                HasUsage = present[index],
                HasPreviousUsage = previousPresent[index],
                ModelTokens = modelTokens[index],
                Costs = costs[index],
            };
        }
        int[] leadingModels = Enumerable.Range(0, models.Length)
            .OrderByDescending(index => models[index].Metrics.Tokens.Total).Take(6).ToArray();
        return new ReportDaily(series, days)
        {
            HasComparison = previous is not null,
            Models = modelSeries,
            LeadingModels = leadingModels,
        };
    }

    private static string ModelColor(string provider, int variant)
    {
        string color = ProviderColorPreference.Resolve(provider, customColorHex: null);
        // Alternate tints and shades while keeping the provider hue.
        double amount = variant == 0 ? 0 : 0.48 * (1 - 1d / (1 + (variant + 1) / 2d));
        int target = variant % 2 == 0 ? 0 : 255;
        int Mix(int offset)
        {
            int channel = int.Parse(color.AsSpan(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return (int)Math.Round(channel + (target - channel) * amount);
        }
        return $"#{Mix(1):X2}{Mix(3):X2}{Mix(5):X2}";
    }

    /// <summary>Previous total, the largest changes by agent and model, the rest, then the current total.</summary>
    public static IReadOnlyList<ReportStep> Waterfall(UsageReport current, UsageReport previous, Func<string, string> text)
    {
        static string Key(UsageModelReport model) => model.AgentId.Value + "\n" + model.ModelId.Value;
        Dictionary<string, long> now = current.Models.GroupBy(Key).ToDictionary(group => group.Key, group => group.Sum(item => item.Metrics.Tokens.Total));
        Dictionary<string, long> before = previous.Models.GroupBy(Key).ToDictionary(group => group.Key, group => group.Sum(item => item.Metrics.Tokens.Total));
        (string Key, long Delta)[] deltas = now.Keys.Union(before.Keys)
            .Select(key => (key, now.GetValueOrDefault(key) - before.GetValueOrDefault(key)))
            .Where(item => item.Item2 != 0)
            .OrderByDescending(item => Math.Abs(item.Item2)).ToArray();
        var steps = new List<ReportStep> { new(text("ReportPreviousPeriod"), "", previous.Totals.Tokens.Total, true) };
        foreach ((string key, long delta) in deltas.Take(WaterfallMovers))
        {
            string[] parts = key.Split('\n');
            steps.Add(new ReportStep(AgentName(parts[0]), parts[1], delta, false));
        }
        long rest = deltas.Skip(WaterfallMovers).Sum(item => item.Delta);
        if (rest != 0) steps.Add(new ReportStep(text("ReportOther"), "", rest, false));
        steps.Add(new ReportStep(text("ReportThisPeriod"), "", current.Totals.Tokens.Total, true));
        return steps;
    }

    public static IReadOnlyList<ReportRow> Rows(UsageReport current, UsageReport? previous, ReportGrouping grouping,
        Func<string, string> text)
    {
        long total = Math.Max(1, current.Totals.Tokens.Total);
        ReportRow Row(string name, string? providerId, UsageReportMetrics metrics, long previousTokens, int? activeDays) =>
            new(name, providerId, UsageValueFormatter.CompactTokens(metrics.Tokens.Total),
                activeDays is null || previous is null ? "" : previousTokens == 0 ? text("ReportNew") : Change(metrics.Tokens.Total, previousTokens),
                activeDays is null ? ReportTone.Neutral : Tone(metrics.Tokens.Total, previousTokens),
                UsageValueFormatter.PercentText(metrics.Tokens.Total * 100m / total),
                activeDays?.ToString(CultureInfo.CurrentCulture) ?? "", metrics.Tokens.Total * 100d / total);
        return grouping switch
        {
            ReportGrouping.Agent => current.Agents.OrderByDescending(agent => agent.Metrics.Tokens.Total).Select(agent => Row(
                AgentName(agent.AgentId.Value), agent.AgentId.Value, agent.Metrics,
                previous?.Agents.Where(item => item.AgentId == agent.AgentId).Sum(item => item.Metrics.Tokens.Total) ?? 0,
                current.AgentDays.Count(day => day.AgentId == agent.AgentId && day.Metrics.Tokens.Total > 0))).ToArray(),
            ReportGrouping.Model => current.Models.OrderByDescending(model => model.Metrics.Tokens.Total).Select(model => Row(
                model.ModelId.Value, model.AgentId.Value, model.Metrics,
                previous?.Models.Where(item => item.AgentId == model.AgentId && item.ModelId == model.ModelId).Sum(item => item.Metrics.Tokens.Total) ?? 0,
                current.ModelDays.Count(day => day.AgentId == model.AgentId && day.ModelId == model.ModelId && day.Metrics.Tokens.Total > 0))).ToArray(),
            _ => current.Days.OrderByDescending(day => day.Date).Select(day => Row(
                day.Date.ToString(previous is null ? "ddd d MMM yyyy" : "ddd d MMM", CultureInfo.CurrentCulture),
                null, day.Metrics, 0, null)).ToArray(),
        };
    }

    /// <summary>
    /// The current cycle against earlier ones. The projection assumes the cycle keeps its average
    /// pace so far, which is the same reading a person makes from the curve.
    /// </summary>
    public static ReportPace? Pace(ReportQuotaInput quota, DateTimeOffset nowUtc, Func<string, string> text)
    {
        QuotaResetCycle? current = quota.Cycles.FirstOrDefault(cycle => cycle.IsCurrent);
        if (current is null) return null;
        TimeSpan duration = Duration(current);
        if (duration <= TimeSpan.Zero) return null;
        DateTimeOffset start = Window(current, nowUtc).Start;
        TimeSpan elapsed = nowUtc - start;
        double fraction = Math.Clamp(elapsed / duration, 0, 1);
        double used = (double)current.UsedPercent;
        TimeSpan untilReset = (current.ExpectedResetAtUtc ?? start + duration) - nowUtc;
        string resetsIn = Format(text("ReportResetsInFormat"), DurationText(untilReset));
        double? projected = fraction >= 0.02 && used < 100 ? used / fraction : null;
        TimeSpan? untilDepletion = projected >= 100 ? elapsed * (100 / used) - elapsed : null;
        (string verdict, ReportTone tone) = used >= 100
            ? (Format(text("ReportExhaustedFormat"), resetsIn), ReportTone.Critical)
            : untilDepletion is { } remaining
                ? (Format(text("ReportRunsOutFormat"), DurationText(remaining), resetsIn), ReportTone.Warning)
                : projected is double value
                    ? (Format(text("ReportOnPaceFormat"), Math.Round(value), resetsIn), ReportTone.Neutral)
                    : (resetsIn, ReportTone.Neutral);
        ReportCurve Curve(QuotaResetCycle cycle) => new(quota.Observations.GetValueOrDefault(cycle.FromUtc, [])
            .Select(point => new ReportPoint(
                Math.Clamp((point.ObservedAtUtc - Window(cycle, nowUtc).Start) / Duration(cycle), 0, 1), (double)point.UsedPercent))
            .Prepend(new ReportPoint(0, 0)).ToArray());
        ReportCurve[] previous = quota.Cycles.Where(cycle => !cycle.IsCurrent).OrderByDescending(cycle => cycle.FromUtc)
            .Take(3).Select(Curve).ToArray();
        ReportCurve currentCurve = new(Curve(current).Points.Append(new ReportPoint(fraction, used)).ToArray());
        return new ReportPace(quota.Title, quota.ProviderId, Format(text("ReportUsedFormat"), UsageValueFormatter.PercentText(current.UsedPercent)),
            verdict, tone, currentCurve, previous, projected)
        {
            Start = start,
            End = current.ExpectedResetAtUtc ?? start + duration,
            ExpectedResetAt = current.ExpectedResetAtUtc,
            UntilDepletion = untilDepletion,
        };
    }

    /// <summary>Recent cycles with tokens per quota point when local tokens belong to this quota alone.</summary>
    public static IReadOnlyList<ReportReset> Resets(ReportQuotaInput quota, int count, DateTimeOffset nowUtc,
        Func<string, string> text)
    {
        QuotaResetCycle[] cycles = quota.Cycles.OrderByDescending(cycle => cycle.FromUtc).Take(count + 1).ToArray();
        var rows = new List<ReportReset>();
        for (int index = 0; index < Math.Min(count, cycles.Length); index++)
        {
            QuotaResetCycle cycle = cycles[index];
            QuotaResetCycle? before = index + 1 < cycles.Length ? cycles[index + 1] : null;
            long? tokens = quota.CycleTokens?.GetValueOrDefault(cycle.FromUtc);
            decimal points = Math.Max(1m, cycle.UsedPercent);
            decimal change = before is null ? 0m : cycle.UsedPercent - before.UsedPercent;
            rows.Add(new ReportReset(quota.Title,
                Format(text(cycle.IsCurrent ? "ReportCycleCurrentFormat" : "ReportCycleRangeFormat"),
                    Window(cycle, nowUtc).Start.ToLocalTime().ToString("d MMM", CultureInfo.CurrentCulture),
                    cycle.ToUtc.ToLocalTime().ToString("d MMM", CultureInfo.CurrentCulture)),
                UsageValueFormatter.PercentText(cycle.UsedPercent),
                tokens is long value ? UsageValueFormatter.CompactTokens(value) : text("ReportNotAttributable"),
                tokens is long spent ? UsageValueFormatter.CompactTokens(spent / (double)points) : "—",
                before is null || cycle.IsCurrent ? "—" : Format(text("ReportPointsFormat"), change.ToString("+0;-0;0", CultureInfo.CurrentCulture)),
                before is null || cycle.IsCurrent || change == 0 ? ReportTone.Neutral : change > 0 ? ReportTone.Up : ReportTone.Down));
        }
        return rows;
    }

    /// <summary>
    /// The span a cycle covers. A reset that happened while nothing was observing leaves the
    /// stored start behind, so the provider's schedule (expected reset minus the window) wins
    /// when it starts later.
    /// </summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Window(QuotaResetCycle cycle, DateTimeOffset nowUtc)
    {
        DateTimeOffset end = cycle.IsCurrent ? nowUtc : cycle.ToUtc;
        DateTimeOffset scheduled = cycle.ExpectedResetAtUtc is { } reset ? reset - Duration(cycle) : cycle.FromUtc;
        DateTimeOffset start = scheduled > cycle.FromUtc && scheduled < end ? scheduled : cycle.FromUtc;
        return (start, end);
    }

    public static TimeSpan Duration(QuotaResetCycle cycle) => cycle.WindowDurationMinutes is decimal minutes && minutes > 0
        ? TimeSpan.FromMinutes((double)minutes)
        : (cycle.ExpectedResetAtUtc ?? cycle.ToUtc) - cycle.FromUtc;

    public static string AgentName(string agentId) =>
        ProviderModuleCatalog.Entries.FirstOrDefault(entry => entry.Id.Value == agentId)?.DisplayName ?? agentId;

    private static string Change(decimal value, decimal previous)
    {
        if (previous == 0m) return "—";
        if (value == previous) return "0%";

        decimal percent = (value / previous - 1m) * 100m;
        if (Math.Abs(percent) < 0.1m)
            return (value > previous ? "↑ <" : "↓ <") + 0.1m.ToString("0.0", CultureInfo.CurrentCulture) + "%";

        return percent.ToString(Math.Abs(percent) < 1m ? "+0.0'%';-0.0'%'" : "+0'%';-0'%'", CultureInfo.CurrentCulture);
    }

    private static ReportTone Tone(decimal value, decimal previous) =>
        previous == 0m || value == previous ? ReportTone.Neutral : value > previous ? ReportTone.Up : ReportTone.Down;

    private static string DurationText(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        return span.TotalDays >= 1
            ? string.Format(CultureInfo.CurrentCulture, "{0} d {1} h", (int)span.TotalDays, span.Hours)
            : span.TotalHours >= 1
                ? string.Format(CultureInfo.CurrentCulture, "{0} h {1} m", (int)span.TotalHours, span.Minutes)
                : string.Format(CultureInfo.CurrentCulture, "{0} m", Math.Max(1, span.Minutes));
    }

    private static string Format(string format, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, format, values);
}
