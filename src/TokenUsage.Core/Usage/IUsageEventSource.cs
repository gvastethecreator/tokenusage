using TokenUsage.Core.Providers;

namespace TokenUsage.Core.Usage;

public enum UsageSourceReadStatus
{
    Complete,
    Partial,
    NoData,
}

public enum UsageObservationMode
{
    Snapshot,
    Delta,
    Unchanged,
}

/// <summary>Durable source progress, matched against the destination's receipt before a delta is used.</summary>
public sealed record UsageSourceProgress(string CursorId, string? PreviousCursor, string Cursor,
    Func<IReadOnlyList<UsageEvent>> SnapshotEvents)
{
    /// <summary>Set by a source whose records can gain a price when its catalog changes.</summary>
    public UsagePriceReplay? PriceReplay { get; init; }

    /// <summary>The catalog this read already applied to the destination's unpriced rows.</summary>
    internal string? AppliedPriceCatalog { get; init; }
}

/// <summary>Reads again only the records on the days and models that the destination holds without a price.</summary>
public sealed record UsagePriceReplay(AgentId AgentId, string CatalogVersion,
    Func<IReadOnlySet<(DateOnly Date, string ModelId)>, IReadOnlyList<UsageEvent>> EventsFor);

public enum UsageSourceIssueKind
{
    None,
    RootUnavailable,
    Empty,
    PartialScan,
    AccessBlocked,
    UnsupportedSchema,
    ReadFailed,
    UnresolvedHistory,
}

public sealed record UsageSourceReadResult
{
    public string? GroupingTimeZoneId { get; init; }
    public UsageObservationMode ObservationMode { get; init; } = UsageObservationMode.Snapshot;
    [System.Text.Json.Serialization.JsonIgnore]
    public UsageSourceProgress? Progress { get; init; }
    /// <summary>The profile binding proved for this read, rather than merely the configured root.</summary>
    public UsageSourceInstanceId? SourceInstance { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IUsageReadCheckpoint? Checkpoint { get; init; }
    public UsageSourceReadResult(
        IReadOnlyList<UsageEvent> events,
        UsageSourceReadStatus status,
        UsageSourceIssueKind? issue = null)
    {
        Events = events ?? throw new ArgumentNullException(nameof(events));
        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }

        if (status == UsageSourceReadStatus.NoData && events.Count != 0)
        {
            throw new ArgumentException("No-data results cannot contain events.", nameof(events));
        }

        UsageSourceIssueKind resolvedIssue = issue ?? status switch
        {
            UsageSourceReadStatus.Complete => UsageSourceIssueKind.None,
            UsageSourceReadStatus.Partial => UsageSourceIssueKind.PartialScan,
            _ => UsageSourceIssueKind.Empty,
        };
        bool validIssue = status switch
        {
            UsageSourceReadStatus.Complete => resolvedIssue == UsageSourceIssueKind.None,
            UsageSourceReadStatus.Partial => resolvedIssue is UsageSourceIssueKind.PartialScan
                or UsageSourceIssueKind.AccessBlocked
                or UsageSourceIssueKind.UnsupportedSchema
                or UsageSourceIssueKind.UnresolvedHistory
                or UsageSourceIssueKind.ReadFailed,
            UsageSourceReadStatus.NoData => resolvedIssue is UsageSourceIssueKind.RootUnavailable
                or UsageSourceIssueKind.Empty
                or UsageSourceIssueKind.AccessBlocked
                or UsageSourceIssueKind.UnsupportedSchema
                or UsageSourceIssueKind.ReadFailed,
            _ => false,
        };
        if (!validIssue)
        {
            throw new ArgumentException("The issue is not valid for the read status.", nameof(issue));
        }

        Status = status;
        Issue = resolvedIssue;
    }

    public IReadOnlyList<AccountUsageAggregate> AccountAggregates { get; init; } = [];

    /// <summary>Previously emitted estimates explicitly replaced by this read's measurements.
    /// Missing source files alone never prove that a stored event is obsolete.</summary>
    public IReadOnlyList<UsageEventKey> SupersededEventKeys { get; init; } = [];

    public IReadOnlyList<UsageEvent> Events { get; }

    public UsageSourceReadStatus Status { get; }

    public UsageSourceIssueKind Issue { get; }
}

public interface IUsageReadCheckpoint
{
    /// <summary>Reject stale reads before running persistence under the source progress lock.
    /// The callback returns true only when all admitted numeric records are durable and
    /// source progress may advance. False preserves the cursor, but invalidates older reads.</summary>
    Task PersistAsync(Func<Task<bool>> persist, CancellationToken cancellationToken = default);
}

public sealed record UsageSourceDiagnostic(
    AgentId AgentId,
    UsageSourceReadStatus Status,
    UsageSourceIssueKind Issue,
    bool RetainsLastReliableSnapshot);

/// <summary>How a refresh stores a source's read and decides whether its checkpoint may advance.</summary>
public enum UsagePersistenceStrategy
{
    /// <summary>Events are ingested as read.</summary>
    Ingest,

    /// <summary>A complete read upserts the agent's events and its superseded keys; an incomplete
    /// read with events stores nothing and holds the checkpoint.</summary>
    Snapshot,

    /// <summary>Events through today are upserted when the read is complete or the stored
    /// reconciliation window has no other parser version.</summary>
    Windowed,

    /// <summary>As <see cref="Windowed"/>, but events are recovered into stored history, so a
    /// missing file never retires an event.</summary>
    HistoryPreserving,

    /// <summary>Window observations are stored under the profile authority the read proved.</summary>
    SourceScoped,
}

public interface IUsageEventSource
{
    AgentId AgentId { get; }

    SourceKind SourceKind { get; }

    UsagePersistenceStrategy PersistenceStrategy => UsagePersistenceStrategy.Ingest;

    Task<UsageSourceReadResult> ReadAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Refresh-aware sources may return a receipt-backed delta. Explicit reads keep their snapshot contract.</summary>
    Task<UsageSourceReadResult> ReadForRefreshAsync(bool forceRefresh, CancellationToken cancellationToken = default) =>
        ReadAsync(cancellationToken);
}

public interface IRootDetectingUsageEventSource : IUsageEventSource
{
    bool IsRootAvailable { get; }
}

/// <summary>
/// A source whose current files can revise events that were read before their
/// final usage counters were written. Reads merge by event identity: an absent
/// file does not invalidate previously collected history.
/// </summary>
public interface IWindowedSnapshotUsageEventSource : IUsageEventSource
{
    string EventParserVersion { get; }

    int ReconciliationWindowDays { get; }

    UsagePersistenceStrategy IUsageEventSource.PersistenceStrategy => UsagePersistenceStrategy.Windowed;
}

public interface ISourceScopedUsageEventSource : IWindowedSnapshotUsageEventSource
{
    UsageSourceInstanceId SourceInstance { get; }

    UsagePersistenceStrategy IUsageEventSource.PersistenceStrategy => UsagePersistenceStrategy.SourceScoped;
}
