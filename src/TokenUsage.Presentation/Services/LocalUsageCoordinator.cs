using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;

namespace TokenUsage.App.Services;

public sealed record LocalUsageDashboardResult(
    LocalUsageCard Card,
    IReadOnlyList<DailyUsageRollup> Rollups);

/// <summary>
/// App adapter: domain local-usage refresh plus UI card projection.
/// </summary>
public sealed class LocalUsageCoordinator
{
    private readonly LocalUsageRefresh _refresh;
    private readonly Func<ValueTask>? _endRefreshCycle;

    public LocalUsageCoordinator(
        string databasePath,
        IUsageEventSource source,
        TimeProvider clock)
        : this(databasePath, [source], clock)
    {
    }

    /// <param name="endRefreshCycle">
    /// Releases what provider reads kept open for one refresh cycle. The local scan is the last
    /// step of every cycle, so the live session calls it after the scan.
    /// </param>
    public LocalUsageCoordinator(
        string databasePath,
        IReadOnlyList<IUsageEventSource> sources,
        TimeProvider clock,
        Func<ValueTask>? endRefreshCycle = null)
    {
        _refresh = new LocalUsageRefresh(databasePath, sources, clock);
        _endRefreshCycle = endRefreshCycle;
    }

    public LocalUsageCoordinator(LocalUsageRefresh refresh)
    {
        _refresh = refresh ?? throw new ArgumentNullException(nameof(refresh));
    }

    public SourceKind SourceKind => _refresh.SourceKind;

    public ValueTask EndRefreshCycleAsync() => _endRefreshCycle?.Invoke() ?? ValueTask.CompletedTask;

    /// <summary>
    /// Presence-only provider card. This answers "which tools are installed" before the
    /// first scan, so a fresh install never reports an absent tool as detected.
    /// </summary>
    public LocalUsageCard DetectProviders(Func<string, string> getString)
    {
        ArgumentNullException.ThrowIfNull(getString);
        return LocalUsageCardProjector.CreateDetectionOnly(
            _refresh.DetectSources(),
            _refresh.Today,
            getString,
            _refresh.SourceKind,
            _refresh.HasMultipleRealSources);
    }

    public async Task<LocalUsageCard> RefreshAsync(
        Func<string, string> getString,
        CancellationToken cancellationToken = default)
        => (await RefreshDashboardAsync(getString, cancellationToken: cancellationToken).ConfigureAwait(false)).Card;

    /// <summary>
    /// Refreshes and projects on a worker thread. SQLite has no real asynchronous path, so its
    /// commands run on whichever thread starts them; awaiting this from the UI thread without a
    /// worker would hold the panel while the store is opened, migrated, and queried.
    /// </summary>
    public Task<LocalUsageDashboardResult> RefreshDashboardAsync(
        Func<string, string> getString,
        IProgress<LocalUsageRefreshProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        RefreshDashboardAsync(getString, progress, forceRefresh: false, cancellationToken);

    public Task<LocalUsageDashboardResult> RefreshDashboardAsync(Func<string, string> getString,
        IProgress<LocalUsageRefreshProgress>? progress, bool forceRefresh, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(getString);
        return Task.Run(
            () => RefreshDashboardCoreAsync(getString, progress, forceRefresh, cancellationToken),
            cancellationToken);
    }

    private async Task<LocalUsageDashboardResult> RefreshDashboardCoreAsync(
        Func<string, string> getString,
        IProgress<LocalUsageRefreshProgress>? progress,
        bool forceRefresh, CancellationToken cancellationToken)
    {
        LocalUsageRefreshResult result = await _refresh
            .RefreshAsync(progress, forceRefresh, cancellationToken)
            .ConfigureAwait(false);
        return ProjectDashboard(result, getString);
    }

    public async Task<LocalUsageCard?> ReadCachedAsync(
        Func<string, string> getString,
        CancellationToken cancellationToken = default)
        => (await ReadCachedDashboardAsync(getString, cancellationToken).ConfigureAwait(false))?.Card;

    public Task<LocalUsageDashboardResult?> ReadCachedDashboardAsync(
        Func<string, string> getString,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(getString);
        return Task.Run(
            () => ReadCachedDashboardCoreAsync(getString, cancellationToken),
            cancellationToken);
    }

    private async Task<LocalUsageDashboardResult?> ReadCachedDashboardCoreAsync(
        Func<string, string> getString,
        CancellationToken cancellationToken)
    {
        LocalUsageRefreshResult? result = await _refresh
            .ReadCachedAsync(cancellationToken)
            .ConfigureAwait(false);
        return result is null ? null : ProjectDashboard(result, getString);
    }

    private static LocalUsageDashboardResult ProjectDashboard(
        LocalUsageRefreshResult result,
        Func<string, string> getString)
    {
        return new LocalUsageDashboardResult(
            LocalUsageCardProjector.Create(
                result.Rollups,
                result.ToInclusive,
                getString,
                result.SourceKind,
                result.OverallStatus,
                hasMultipleRealSources: result.HasMultipleRealSources,
                sourceDiagnostics: result.SourceDiagnostics),
            result.Rollups);
    }

    /// <summary>
    /// Exact tokens one agent spent since each UTC instant, on a worker thread like
    /// every other store read.
    /// </summary>
    public Task<long[]> SumTokensSinceAsync(
        AgentId agentId,
        IReadOnlyList<DateTimeOffset> fromInclusiveUtc,
        CancellationToken cancellationToken = default) =>
        Task.Run(
            () => _refresh.SumTokensSinceAsync(agentId, fromInclusiveUtc, cancellationToken),
            cancellationToken);
}
