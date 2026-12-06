using TokenUsage.Core.Providers;

namespace TokenUsage.Core.Usage;

/// <summary>Whether the source checkpoint may advance, and the read to report instead of the
/// source's own read when stored history stays unresolved.</summary>
internal readonly record struct SourceReadPersistence(bool CanCommitCheckpoint, UsageSourceReadResult? Unresolved = null);

/// <summary>
/// Stores one source read with the <see cref="UsagePersistenceStrategy"/> the source declares.
/// Each strategy only reports whether the source checkpoint may advance; the caller couples that
/// answer to the checkpoint.
/// </summary>
internal sealed class SourceReadPersister(UsageRepository repository, DateOnly today,
    TimeZoneInfo groupingTimeZone, TimeProvider clock, CancellationToken cancellationToken,
    Action? rebuildingHistory = null)
{
    public static bool Supports(IUsageEventSource source) => source.PersistenceStrategy switch
    {
        UsagePersistenceStrategy.Ingest or UsagePersistenceStrategy.Snapshot => true,
        UsagePersistenceStrategy.Windowed or UsagePersistenceStrategy.HistoryPreserving =>
            source is IWindowedSnapshotUsageEventSource,
        UsagePersistenceStrategy.SourceScoped => source is ISourceScopedUsageEventSource,
        _ => false,
    };

    public async Task<SourceReadPersistence> PersistAsync(IUsageEventSource source, UsageSourceReadResult read)
    {
        UsageSourceReadResult result = await repository.ResolveSourceReadAsync(read, rebuildingHistory, cancellationToken)
            .ConfigureAwait(false);
        UsageSourceInstanceId? sourceInstance = result.SourceInstance;
        if (sourceInstance is not null && (source is not ISourceScopedUsageEventSource scoped
            || scoped.SourceInstance != sourceInstance))
            throw new InvalidDataException("Read authority does not match the configured source.");
        if (result.Events.Any(row => row.DetailMetadata.SourceInstance != sourceInstance))
            throw new InvalidDataException("Read events do not belong to the source's declared authority.");
        await repository.UpsertAccountUsageAsync(result.AccountAggregates, cancellationToken).ConfigureAwait(false);
        return (source.PersistenceStrategy, source) switch
        {
            (UsagePersistenceStrategy.SourceScoped, ISourceScopedUsageEventSource scopedSource) =>
                await PersistSourceScopedAsync(scopedSource, result).ConfigureAwait(false),
            (UsagePersistenceStrategy.Snapshot, _) =>
                await PersistSnapshotAsync(source.AgentId, result).ConfigureAwait(false),
            (UsagePersistenceStrategy.Windowed, IWindowedSnapshotUsageEventSource windowedSource) =>
                await PersistWindowedAsync(windowedSource, result).ConfigureAwait(false),
            (UsagePersistenceStrategy.HistoryPreserving, IWindowedSnapshotUsageEventSource windowedSource) =>
                await PersistHistoryPreservingAsync(windowedSource, result).ConfigureAwait(false),
            (UsagePersistenceStrategy.Ingest, _) => await IngestAsync(result).ConfigureAwait(false),
            _ => throw new InvalidOperationException("The source declares an unsupported persistence strategy."),
        };
    }

    private async Task<SourceReadPersistence> PersistSourceScopedAsync(
        ISourceScopedUsageEventSource source, UsageSourceReadResult result)
    {
        UsageSourceInstanceId? sourceInstance = result.SourceInstance;
        if (sourceInstance is null)
            return new(false, result.Events.Count > 0 ? UnresolvedSourceRead(result) : null);
        if (result.Status == UsageSourceReadStatus.NoData)
            return new(true);
        DateOnly from = UsagePeriodPolicy.ReconciliationStart(today, source.ReconciliationWindowDays);
        UsageEvent[] admittedWindow = result.Events.Where(row =>
        {
            DateOnly date = EventDate(row);
            return date >= from && date <= today;
        }).ToArray();
        bool allInWindow = admittedWindow.Length == result.Events.Count;
        UsageSourceStoreResult stored = await repository.StoreSourceObservationsAsync(source.AgentId,
            sourceInstance, source.EventParserVersion, from, today, admittedWindow,
            complete: result.Status == UsageSourceReadStatus.Complete && allInWindow,
            observationMode: result.ObservationMode,
            progress: allInWindow ? result.Progress : null, token: cancellationToken).ConfigureAwait(false);
        return new(allInWindow && stored.WithheldCount == 0,
            stored.HasUnresolvedHistory || !allInWindow ? UnresolvedSourceRead(result) : null);
    }

    private async Task<SourceReadPersistence> PersistSnapshotAsync(AgentId agentId, UsageSourceReadResult result)
    {
        if (result.Status != UsageSourceReadStatus.Complete || result.Events.Count == 0)
            return new(result.Events.Count == 0);
        await repository.UpsertAgentSnapshotAsync(
            agentId,
            result.Events,
            result.SupersededEventKeys,
            progress: null, cancellationToken).ConfigureAwait(false);
        return new(true);
    }

    private async Task<SourceReadPersistence> PersistWindowedAsync(
        IWindowedSnapshotUsageEventSource source, UsageSourceReadResult result)
    {
        var (events, canCommitCheckpoint) = await SelectWindowAsync(source, result).ConfigureAwait(false);
        if (events is null)
            return new(result.Events.Count == 0);
        await repository.UpsertAgentSnapshotAsync(
            source.AgentId,
            events,
            result.Status == UsageSourceReadStatus.Complete
                ? result.SupersededEventKeys : [],
            canCommitCheckpoint ? result.Progress : null, cancellationToken).ConfigureAwait(false);
        return new(canCommitCheckpoint);
    }

    private async Task<SourceReadPersistence> PersistHistoryPreservingAsync(
        IWindowedSnapshotUsageEventSource source, UsageSourceReadResult result)
    {
        var (events, canCommitCheckpoint) = await SelectWindowAsync(source, result).ConfigureAwait(false);
        if (events is null)
            return new(result.Events.Count == 0);
        UsageRecoveryResult recovered = await repository.RecoverAgentEventsAsync(source.AgentId,
            events,
            clock.GetUtcNow().ToUniversalTime(),
            progress: canCommitCheckpoint ? result.Progress : null,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return recovered.Exclusions.ConflictingIdentity > 0 || recovered.Exclusions.ConflictingPriceEvidence > 0
            ? new(false, UnresolvedSourceRead(result))
            : new(canCommitCheckpoint);
    }

    private async Task<SourceReadPersistence> IngestAsync(UsageSourceReadResult result)
    {
        await repository.IngestAsync(result.Events, cancellationToken)
            .ConfigureAwait(false);
        return new(true);
    }

    /// <summary>Events dated through today, in-window first, or null when this read must not
    /// replace stored events. A future-dated event holds the checkpoint.</summary>
    private async Task<(UsageEvent[]? Events, bool CanCommitCheckpoint)> SelectWindowAsync(
        IWindowedSnapshotUsageEventSource source, UsageSourceReadResult result)
    {
        DateOnly reconcileFrom = UsagePeriodPolicy.ReconciliationStart(
            today,
            source.ReconciliationWindowDays);
        UsageEvent[] eventsInWindow = result.Events
            .Where(usageEvent =>
            {
                DateOnly eventDate = EventDate(usageEvent);
                return eventDate >= reconcileFrom && eventDate <= today;
            })
            .ToArray();
        UsageEvent[] olderEvents = result.Events
            .Where(usageEvent =>
            {
                DateOnly eventDate = EventDate(usageEvent);
                return eventDate < reconcileFrom && eventDate <= today;
            })
            .ToArray();
        bool canCommitCheckpoint = eventsInWindow.Length + olderEvents.Length == result.Events.Count;
        bool store = (eventsInWindow.Length > 0 || olderEvents.Length > 0 || result.Progress is not null)
            && (result.Status == UsageSourceReadStatus.Complete || !await repository.HasDifferentParserInRangeAsync(source.AgentId,
                source.EventParserVersion, reconcileFrom, today, cancellationToken).ConfigureAwait(false));
        return (store ? eventsInWindow.Concat(olderEvents).ToArray() : null, canCommitCheckpoint);
    }

    private DateOnly EventDate(UsageEvent usageEvent) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(usageEvent.OccurredAtUtc, groupingTimeZone).DateTime);

    private static UsageSourceReadResult UnresolvedSourceRead(UsageSourceReadResult result) =>
        new(result.Events, UsageSourceReadStatus.Partial, UsageSourceIssueKind.UnresolvedHistory)
        { SourceInstance = result.SourceInstance, AccountAggregates = result.AccountAggregates, Checkpoint = result.Checkpoint,
            ObservationMode = result.ObservationMode, Progress = result.Progress, GroupingTimeZoneId = result.GroupingTimeZoneId };
}
