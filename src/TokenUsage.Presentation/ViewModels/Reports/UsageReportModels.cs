using TokenUsage.App.Controls;
using TokenUsage.Core.Usage;

namespace TokenUsage.App.ViewModels.Reports;

public enum UsageReportMetric
{
    Cost,
    Tokens,
    Share,
}

public sealed record UsageReportTrendDay(
    DateOnly Date,
    string Label,
    string? HoverText = null)
{
    public IReadOnlyList<UsageReportTrendReset> Resets { get; init; } = [];
    public string ResetText => string.Join("\n", Resets.Select(reset => reset.Text));
}

public sealed record UsageReportTrendSeries(
    string Id,
    string ProviderId,
    string Name,
    string ColorHex,
    IReadOnlyList<double> Values,
    string? ModelId = null)
{
    public IReadOnlyList<UsageTrendPointKind> PointKinds { get; init; } = [];

    public string? LegendName { get; init; }

    public bool IsReserve => ModelId == "gpt-reserve";
}

public sealed record UsageReportTrendDataset(
    UsageReportMetric Metric,
    IReadOnlyList<UsageReportTrendDay> Days,
    IReadOnlyList<UsageReportTrendSeries> Series,
    bool IsComparison = false,
    bool EmphasizeSmallValues = false)
{
    public string? UnavailableText { get; init; }
    public static UsageReportTrendDataset Empty { get; } = new(
        UsageReportMetric.Cost,
        [],
        []);
}
