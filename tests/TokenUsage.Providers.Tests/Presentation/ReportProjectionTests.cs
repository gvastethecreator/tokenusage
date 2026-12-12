using TokenUsage.App.ViewModels.Reports;
using TokenUsage.Core.Automation;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;

namespace TokenUsage.Architecture.Tests;

public sealed class ReportProjectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    private static UsageReportMetrics Metrics(long tokens) =>
        new(1, new TokenBreakdown(tokens, 0, 0, 0, 0), null, tokens / 1000m, 0, 0, CoverageKind.Complete);

    private static UsageReport Report(params (string Agent, string Model, long Tokens)[] models) => new(
        Metrics(models.Sum(model => model.Tokens)),
        models.GroupBy(model => model.Agent).Select(group => new UsageAgentReport(new AgentId(group.Key), Metrics(group.Sum(item => item.Tokens)))).ToArray(),
        models.Select(model => new UsageModelReport(new AgentId(model.Agent), null, new ModelId(model.Model), Metrics(model.Tokens))).ToArray(),
        [], [], []);

    [Fact]
    public void WaterfallChangesAddUpToTheDifferenceBetweenPeriods()
    {
        UsageReport previous = Report(("codex", "gpt-a", 60), ("claude", "opus", 40));
        UsageReport current = Report(("codex", "gpt-a", 100), ("claude", "opus", 30), ("claude", "sonnet", 20));

        IReadOnlyList<ReportStep> steps = ReportProjection.Waterfall(current, previous, key => key);

        Assert.Equal(100, steps[0].Tokens);
        Assert.Equal(150, steps[^1].Tokens);
        Assert.Equal([40L, 20L, -10L], steps.Skip(1).SkipLast(1).Select(step => step.Tokens));
        Assert.Equal("gpt-a", steps[1].Detail);

        UsageReport baseline = Report(("codex", "gpt-a", 10_000), ("claude", "opus", 10_000));
        UsageReport close = Report(("codex", "gpt-a", 9_980), ("claude", "opus", 10_001));
        var changes = ReportProjection.Rows(close, baseline, ReportGrouping.Agent, key => key);
        Assert.Equal($"↑ <{0.1m:0.0}%", changes[0].Delta);
        Assert.Equal($"-{0.2m:0.0}%", changes[1].Delta);
        Assert.Equal(ReportTone.Down, changes[1].DeltaTone);
    }

    [Theory]
    [InlineData(0, 0, "+100%", ReportTone.Up)]
    [InlineData(100, 0, "ReportCostComparisonIncomplete", ReportTone.Neutral)]
    [InlineData(0, 100, "ReportCostComparisonIncomplete", ReportTone.Neutral)]
    public void SpendKeepsKnownAmountButComparesOnlyFullyPricedPeriods(
        long unpricedNow, long unpricedBefore, string detail, ReportTone tone)
    {
        UsageReport current = Report() with { Totals = Metrics(2_000) with { UnpricedTokens = unpricedNow } };
        UsageReport previous = Report() with { Totals = Metrics(1_000) with { UnpricedTokens = unpricedBefore } };
        ReportPeriod period = ReportPeriod.LastDays(DateOnly.FromDateTime(Now.UtcDateTime), 7);
        ReportKpi spend = Assert.Single(ReportProjection.Kpis(current, previous, period, Now, [],
            key => key is "ReportCostDetailFormat" or "LocalUsageUsdFormat" ? "{0}" : key),
            card => card.Label == "ReportKpiCost");

        Assert.Equal("2", spend.Value);
        Assert.Equal(detail, spend.Detail);
        Assert.Equal(tone, spend.Tone);
    }

    [Theory]
    [InlineData(70, ReportTone.Warning)]
    [InlineData(100, ReportTone.Critical)]
    [InlineData(20, ReportTone.Neutral)]
    public void PaceProjectsTheCurrentAverageToTheReset(decimal used, ReportTone tone)
    {
        DateTimeOffset start = Now.AddDays(-3.5);
        var cycle = new QuotaResetCycle("claude", "quota.seven-day", start, Now, true, 10080m, used, Now,
            start.AddDays(7), null, null, null);
        var quota = new ReportQuotaInput("Claude · weekly", "claude", [cycle],
            new Dictionary<DateTimeOffset, IReadOnlyList<QuotaObservation>>(), null);

        ReportPace pace = Assert.IsType<ReportPace>(ReportProjection.Pace(quota, Now, key => key + " {0}"));

        Assert.Equal(tone, pace.Tone);
        Assert.Equal(used >= 100 ? null : (double)used * 2, pace.ProjectedAtReset);
        Assert.Equal(0.5, pace.Current.Points[^1].Elapsed, 3);
    }

    [Fact]
    public void PaceFollowsTheScheduleWhenAResetWentUnobserved()
    {
        // History still holds the start from 20 days ago, but the 30-day window restarted 3 days ago.
        var cycle = new QuotaResetCycle("codex", "quota.primary", Now.AddDays(-20), Now, true, 43200m, 10m, Now,
            Now.AddDays(27), null, null, null);
        var quota = new ReportQuotaInput("Codex", "codex", [cycle],
            new Dictionary<DateTimeOffset, IReadOnlyList<QuotaObservation>>(), null);

        ReportPace pace = Assert.IsType<ReportPace>(ReportProjection.Pace(quota, Now, key => key + " {0}"));

        Assert.Equal(Now.AddDays(-3), ReportProjection.Window(cycle, Now).Start);
        Assert.Equal(0.1, pace.Current.Points[^1].Elapsed, 3);
        Assert.Equal(100, pace.ProjectedAtReset!.Value, 3);
    }

    [Fact]
    public void ResetsShowTokensPerQuotaPointOnlyWhenTokensAreAttributable()
    {
        DateTimeOffset start = Now.AddDays(-7);
        var closed = new QuotaResetCycle("codex", "quota.weekly", start, Now, false, 10080m, 50m, Now, Now, null, null, null);
        var observations = new Dictionary<DateTimeOffset, IReadOnlyList<QuotaObservation>>();

        ReportReset attributable = Assert.Single(ReportProjection.Resets(new ReportQuotaInput("Codex", "codex", [closed], observations,
            new Dictionary<DateTimeOffset, long> { [start] = 50_000 }), 6, Now, key => key));
        ReportReset shared = Assert.Single(ReportProjection.Resets(new ReportQuotaInput("Codex · Profile 1", "codex", [closed],
            observations, null), 6, Now, key => key));

        Assert.Equal("1K", attributable.TokensPerPercent);
        Assert.Equal("ReportNotAttributable", shared.Tokens);
        Assert.Equal("—", shared.TokensPerPercent);
    }

    [Fact]
    public async Task ReportBeforeTheFirstRefreshIsEmptyInsteadOfAReadFailure()
    {
        string database = Path.Combine(Path.GetTempPath(), "tokenusage-report-first-run",
            Guid.NewGuid().ToString("N"), "scanner", "usage.v1.db");
        var period = ReportPeriod.LastDays(DateOnly.FromDateTime(Now.UtcDateTime), 30);

        ReportUsage usage = await ReportUsageReader.ReadAsync(database, period);

        Assert.False(usage.IsRecorded);
        Assert.Equal(0, usage.Current.Totals.Tokens.Total);
        Assert.Equal(0, Assert.IsType<UsageReport>(usage.Previous).Totals.Tokens.Total);
        Assert.False(File.Exists(database));
    }

    [Fact]
    public async Task HistoryKeepsAllRecordedTotalsAndGapsWithBoundedChartBuckets()
    {
        string folder = Directory.CreateTempSubdirectory("tokenusage-report").FullName;
        try
        {
            string database = Path.Combine(folder, "usage.v1.db");
            UsageRepository repository = await UsageRepository.OpenAsync(database);
            await repository.IngestAsync([Event('a', Now.AddDays(-365), 100), Event('b', Now.AddDays(-8), 50),
                Event('c', Now.AddDays(-1), 0), Event('d', Now, 11), Event('e', Now.AddDays(1), 1_000),
                Event('f', Now, 6, model: "gpt-6.2-astra"), Event('0', Now, 3, "claude", "claude-opus-4.7", 0.35m)]);
            DateOnly today = DateOnly.FromDateTime(Now.UtcDateTime);
            ReportPeriod history = ReportPeriod.LastDays(today, ReportPeriod.AllHistoryDays);
            ReportUsage all = await ReportUsageReader.ReadAsync(database, history);
            DateOnly first = Assert.IsType<DateOnly>(all.FirstRecordedDate);
            ReportDaily daily = ReportProjection.Daily(all.Current, all.Previous, history with { From = first });

            Assert.Equal(today.AddDays(-365), first);
            Assert.Equal(170, all.Current.Totals.Tokens.Total);
            Assert.Null(all.Previous);
            Assert.False(daily.HasComparison);
            Assert.InRange(daily.Days.Count, 1, 90);
            Assert.Equal(170, daily.Days.Sum(day => day.Total));
            Assert.Equal(170, daily.Days.Sum(day => day.ModelTokens.Sum()));
            Assert.Equal(0.35m, daily.Days.Sum(day => day.Costs.Sum()));
            Assert.Equal(3, daily.Models.Select(model => model.ColorHex).Distinct().Count());
            Assert.Contains(daily.Days, day => !day.HasUsage);
            Assert.All(daily.Days, day => Assert.False(day.HasPreviousUsage));

            ReportPeriod recent = ReportPeriod.LastDays(today, 7);
            ReportUsage compared = await ReportUsageReader.ReadAsync(database, recent);
            ReportDaily recentDaily = ReportProjection.Daily(compared.Current, compared.Previous, recent);
            Assert.Equal(20, compared.Current.Totals.Tokens.Total);
            Assert.Equal(50, Assert.IsType<UsageReport>(compared.Previous).Totals.Tokens.Total);
            Assert.True(recentDaily.Days[^2].HasUsage);
            Assert.Equal(0, recentDaily.Days[^2].Total);
            Assert.Contains(0m, recentDaily.Days[^2].Costs);
            Assert.Contains((decimal?)null, recentDaily.Days[^2].Costs);
            Assert.False(recentDaily.Days[^3].HasUsage);
            Assert.All(recentDaily.Days[^3].Costs, cost => Assert.Null(cost));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        static UsageEvent Event(char key, DateTimeOffset date, long tokens, string agent = "codex",
            string model = "gpt-6.2-sol", decimal cost = 0m) =>
            new(new UsageEventKey(new string(key, 64)), new AgentId(agent), new ModelProviderId(agent == "codex" ? "openai" : "anthropic"),
                new ModelId(model), date, "UTC", new TokenBreakdown(tokens, 0, 0, 0, 0),
                CostObservation.ProviderReported(cost), "fixture/1", CoverageKind.Complete, UsageTimePrecision.Timestamp);
    }
}
