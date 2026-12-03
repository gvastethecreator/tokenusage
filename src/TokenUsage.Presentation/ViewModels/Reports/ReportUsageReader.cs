using TokenUsage.Core.Automation;
using TokenUsage.Core.Usage;

namespace TokenUsage.App.ViewModels.Reports;

/// <summary>A period and the one before it. <see cref="IsRecorded"/> is false before the first refresh.</summary>
public sealed record ReportUsage(UsageReport Current, UsageReport? Previous, bool IsRecorded)
{
    public DateOnly? FirstRecordedDate => Current.Days.Count > 0 ? Current.Days[0].Date : null;
}

public static class ReportUsageReader
{
    /// <summary>
    /// Reads a period and the one before it. The usage database appears with the first refresh;
    /// until then nothing was recorded, so both periods are empty instead of a read failure.
    /// </summary>
    public static Task<ReportUsage> ReadAsync(string databasePath, ReportPeriod period,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(databasePath))
        {
            UsageReport empty = UsageReportQuery.Build([]);
            return new ReportUsage(empty, period.IsAllHistory ? null : empty, IsRecorded: false);
        }

        UsageRepository repository = await UsageRepository.OpenReadOnlyAsync(databasePath, cancellationToken);
        ReportPeriod? previous = period.Previous;
        IReadOnlyList<DailyUsageRollup> rollups = await repository.QueryDailyRollupsAsync(
            previous?.From ?? period.From, period.To, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (previous is null)
            return new ReportUsage(UsageReportQuery.Build(rollups), null, IsRecorded: true);

        return new ReportUsage(
            UsageReportQuery.Build(rollups.Where(row => row.Date >= period.From)),
            UsageReportQuery.Build(rollups.Where(row => row.Date < period.From)),
            IsRecorded: true);
    }, cancellationToken);
}
