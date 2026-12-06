using TokenUsage.Core.Providers;

namespace TokenUsage.Core.Usage;

public sealed record LocalUsageRefreshResult
{
    public LocalUsageRefreshResult(
        IReadOnlyList<DailyUsageRollup> rollups,
        DateOnly fromInclusive,
        DateOnly toInclusive,
        SourceKind sourceKind,
        UsageSourceReadStatus overallStatus,
        IReadOnlyList<UsageSourceDiagnostic> sourceDiagnostics,
        bool hasMultipleRealSources)
    {
        ArgumentNullException.ThrowIfNull(rollups);
        ArgumentNullException.ThrowIfNull(sourceDiagnostics);
        if (!Enum.IsDefined(sourceKind))
        {
            throw new ArgumentOutOfRangeException(nameof(sourceKind));
        }

        if (!Enum.IsDefined(overallStatus))
        {
            throw new ArgumentOutOfRangeException(nameof(overallStatus));
        }

        if (fromInclusive > toInclusive)
        {
            throw new ArgumentException(
                "FromInclusive cannot be after ToInclusive.",
                nameof(fromInclusive));
        }

        Rollups = rollups;
        FromInclusive = fromInclusive;
        ToInclusive = toInclusive;
        SourceKind = sourceKind;
        OverallStatus = overallStatus;
        SourceDiagnostics = sourceDiagnostics;
        HasMultipleRealSources = hasMultipleRealSources;
    }

    public IReadOnlyList<DailyUsageRollup> Rollups { get; }

    public DateOnly FromInclusive { get; }

    public DateOnly ToInclusive { get; }

    public SourceKind SourceKind { get; }

    public UsageSourceReadStatus OverallStatus { get; }

    public IReadOnlyList<UsageSourceDiagnostic> SourceDiagnostics { get; }

    public bool HasMultipleRealSources { get; }
}

/// <summary>
/// How far one local refresh has come: sources whose read finished, and whether stored history
/// is being rebuilt from a full read because the store's receipt no longer matches the source.
/// </summary>
public sealed record LocalUsageRefreshProgress(int SourcesRead, int SourceCount, bool IsRebuildingHistory = false);

/// <summary>
/// Domain refresh for local usage sources: ingest/reconcile, retention, and rollup query.
/// Presentation stays in App/CLI adapters.
/// </summary>
public sealed class LocalUsageRefresh
{
    private static readonly TimeSpan RetentionMinInterval = TimeSpan.FromHours(6);
    private readonly string _databasePath;
    private readonly IReadOnlyList<IUsageEventSource> _sources;
    private readonly TimeProvider _clock;

    public LocalUsageRefresh(
        string databasePath,
        IUsageEventSource source,
        TimeProvider clock)
        : this(databasePath, [source], clock)
    {
    }

    public LocalUsageRefresh(
        string databasePath,
        IReadOnlyList<IUsageEventSource> sources,
        TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0 || sources.Any(source => source is null))
        {
            throw new ArgumentException("At least one usage source is required.", nameof(sources));
        }

        if (sources.FirstOrDefault(source => !SourceReadPersister.Supports(source)) is { } unsupported)
        {
            throw new ArgumentException(
                $"Usage source '{unsupported.AgentId.Value}' declares a persistence strategy it does not implement.",
                nameof(sources));
        }

        _databasePath = databasePath;
        _sources = sources;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public SourceKind SourceKind => HasMultipleRealSources
        ? SourceKind.LocalLog
        : _sources[0].SourceKind;

    public bool HasMultipleRealSources => _sources.Count > 1
        && _sources.All(source => source.SourceKind is
            SourceKind.OfficialLocalApi or SourceKind.LocalLog or SourceKind.LocalDatabase);

    /// <summary>
    /// Today in the grouping zone daily rollups use. A caller that projects a card without a
    /// refresh result takes the date from here, so no surface has to fall back to the machine
    /// clock on its own.
    /// </summary>
    public DateOnly Today => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(_clock.GetUtcNow(), TimeZoneInfo.Local).DateTime);

    /// <summary>
    /// Presence probe for every configured source. This reads no usage file and needs no
    /// store, so a first install can separate "the tool is not installed" from
    /// "the tool is installed and not scanned yet" before any scan runs.
    /// </summary>
    public IReadOnlyList<UsageSourceDiagnostic> DetectSources() => _sources
        .Select(source => new UsageSourceDiagnostic(
            source.AgentId,
            UsageSourceReadStatus.NoData,
            ProbeRoot(source),
            RetainsLastReliableSnapshot: false))
        .ToArray();

    /// <summary>
    /// Exact token totals one agent recorded since each UTC instant. Quota windows
    /// reset mid-day, so the daily rollups cannot answer "spent this cycle"; this reads the
    /// stored events instead. A missing store or a start that has not passed yet means zero
    /// recorded usage, not an error.
    /// </summary>
    public async Task<long[]> SumTokensSinceAsync(
        AgentId agentId,
        IReadOnlyList<DateTimeOffset> fromInclusiveUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(agentId);
        ArgumentNullException.ThrowIfNull(fromInclusiveUtc);
        var totals = new long[fromInclusiveUtc.Count];
        DateTimeOffset toExclusiveUtc = _clock.GetUtcNow();
        int[] started = Enumerable.Range(0, totals.Length)
            .Where(index => fromInclusiveUtc[index] < toExclusiveUtc).ToArray();
        if (started.Length == 0)
        {
            return totals;
        }

        UsageRepository? repository = await OpenCachedRepositoryAsync(cancellationToken).ConfigureAwait(false);
        if (repository is null)
        {
            return totals;
        }

        long[] sums = await repository.SumTokensAsync(
            started.Select(index => fromInclusiveUtc[index]).ToArray(),
            toExclusiveUtc,
            agentId,
            cancellationToken).ConfigureAwait(false);
        for (int index = 0; index < started.Length; index++)
            totals[started[index]] = sums[index];
        return totals;
    }

    public async Task<LocalUsageRefreshResult?> ReadCachedAsync(
        CancellationToken cancellationToken = default)
    {
        UsageRepository? repository = await OpenCachedRepositoryAsync(cancellationToken).ConfigureAwait(false);
        if (repository is null)
        {
            return null;
        }

        DateOnly today = Today;
        DateOnly fromInclusive = UsagePeriodPolicy.QueryStart(today);
        IReadOnlyList<DailyUsageRollup> rollups = await repository.QueryDailyRollupsAsync(
            fromInclusive,
            today,
            cancellationToken).ConfigureAwait(false);
        if (rollups.Count == 0)
        {
            return null;
        }

        HashSet<AgentId> cachedAgents = rollups
            .Select(rollup => rollup.AgentId)
            .ToHashSet();
        UsageSourceDiagnostic[] diagnostics = _sources
            .Select(source => CreateCachedDiagnostic(source, cachedAgents))
            .ToArray();
        UsageSourceReadStatus status = diagnostics.Where(diagnostic =>
            diagnostic.Issue != UsageSourceIssueKind.RootUnavailable || cachedAgents.Contains(diagnostic.AgentId)).All(diagnostic =>
            diagnostic.Status == UsageSourceReadStatus.Complete)
                ? UsageSourceReadStatus.Complete
                : UsageSourceReadStatus.Partial;

        return new LocalUsageRefreshResult(
            rollups,
            fromInclusive,
            today,
            SourceKind,
            status,
            diagnostics,
            hasMultipleRealSources: HasMultipleRealSources);
    }

    private async Task<UsageRepository?> OpenCachedRepositoryAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_databasePath))
        {
            return null;
        }

        try
        {
            return await UsageRepository.OpenReadOnlyAsync(_databasePath, cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    public Task<LocalUsageRefreshResult> RefreshAsync(CancellationToken cancellationToken = default) =>
        RefreshAsync(progress: null, cancellationToken);

    /// <param name="progress">Told as each source read finishes, and when a source's stored
    /// history has to be rebuilt; a surface can say what the refresh is doing.</param>
    public Task<LocalUsageRefreshResult> RefreshAsync(
        IProgress<LocalUsageRefreshProgress>? progress,
        CancellationToken cancellationToken = default) => RefreshAsync(progress, forceRefresh: false, cancellationToken);

    public Task<LocalUsageRefreshResult> RefreshAsync(IProgress<LocalUsageRefreshProgress>? progress,
        bool forceRefresh, CancellationToken cancellationToken = default) =>
        LocalUsageRefreshGate.RunAsync(
            _databasePath,
            token => RefreshCoreAsync(progress, forceRefresh, token),
            cancellationToken);

    public Task<bool> TryRefreshAsync(CancellationToken cancellationToken = default) =>
        LocalUsageRefreshGate.TryRunAsync(
            _databasePath,
            token => RefreshCoreAsync(progress: null, forceRefresh: false, token),
            cancellationToken);

    private async Task<LocalUsageRefreshResult> RefreshCoreAsync(
        IProgress<LocalUsageRefreshProgress>? progress,
        bool forceRefresh, CancellationToken cancellationToken)
    {
        UsageRepository repository = await UsageRepository.OpenAsync(
            _databasePath,
            cancellationToken).ConfigureAwait(false);
        var progressGate = new Lock();
        int sourcesRead = 0;
        progress?.Report(new(0, _sources.Count));
        UsageSourceReadResult[] readResults = await Task.WhenAll(
            _sources.Select(async source =>
            {
                UsageSourceReadResult read = await ReadSourceSafelyAsync(source, forceRefresh, cancellationToken)
                    .ConfigureAwait(false);
                // Reported in order, so a surface never steps backwards.
                lock (progressGate)
                {
                    progress?.Report(new(++sourcesRead, _sources.Count));
                }

                return read;
            }))
            .ConfigureAwait(false);
        UsageEvent[] events = readResults.SelectMany(result => result.Events).ToArray();
        string[] groupingTimeZoneIds = events
            .Select(usageEvent => usageEvent.GroupingTimeZoneId)
            .Concat(readResults.Select(result => result.GroupingTimeZoneId).OfType<string>())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (groupingTimeZoneIds.Length > 1)
        {
            throw new InvalidDataException(
                "Local usage sources must use one grouping time zone per refresh.");
        }

        string groupingTimeZoneId = groupingTimeZoneIds.Length == 0
            ? TimeZoneInfo.Local.Id
            : groupingTimeZoneIds[0];
        TimeZoneInfo groupingTimeZone = TimeZoneInfo.FindSystemTimeZoneById(groupingTimeZoneId);
        DateOnly today = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(_clock.GetUtcNow(), groupingTimeZone).DateTime);

        var persister = new SourceReadPersister(repository, today, groupingTimeZone, _clock, cancellationToken,
            () => progress?.Report(new(_sources.Count, _sources.Count, IsRebuildingHistory: true)));
        for (int index = 0; index < _sources.Count; index++)
        {
            IUsageEventSource source = _sources[index];
            UsageSourceReadResult result = readResults[index];
            async Task<bool> PersistSourceAsync()
            {
                SourceReadPersistence persisted = await persister.PersistAsync(source, result).ConfigureAwait(false);
                if (persisted.Unresolved is { } unresolved)
                    readResults[index] = unresolved;
                return persisted.CanCommitCheckpoint;
            }
            if (result.Checkpoint is { } checkpoint)
                await checkpoint.PersistAsync(PersistSourceAsync, cancellationToken).ConfigureAwait(false);
            else
                await PersistSourceAsync().ConfigureAwait(false);
        }

        UsageSourceReadResult[] availableReads = readResults
            .Where(result => result.Issue != UsageSourceIssueKind.RootUnavailable).ToArray();
        UsageSourceReadStatus readStatus = availableReads.Any(
            result => result.Status == UsageSourceReadStatus.Partial)
                ? UsageSourceReadStatus.Partial
                : availableReads.All(result => result.Status == UsageSourceReadStatus.NoData)
                    ? UsageSourceReadStatus.NoData
                    : availableReads.Length > 1 && availableReads.Any(
                        result => result.Status == UsageSourceReadStatus.NoData)
                        ? UsageSourceReadStatus.Partial
                    : UsageSourceReadStatus.Complete;

        await repository.RecordCollectionsAsync(_sources.Select((source, index) => new UsageCollectionState(
            source.AgentId.Value, _clock.GetUtcNow().ToUniversalTime(),
            readResults[index].Status, readResults[index].Issue)).ToArray(), cancellationToken).ConfigureAwait(false);

        // Only authoritative range reconciliation may replace existing evidence.
        await repository.ApplyRetentionIfDueAsync(
                _clock.GetUtcNow().ToUniversalTime(),
                RetentionMinInterval,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        DateOnly fromInclusive = UsagePeriodPolicy.QueryStart(today);
        IReadOnlyList<DailyUsageRollup> rollups = await repository.QueryDailyRollupsAsync(
            fromInclusive,
            today,
            cancellationToken).ConfigureAwait(false);

        HashSet<AgentId> unavailableAgents = _sources
            .Where((source, index) => readResults[index].Issue == UsageSourceIssueKind.RootUnavailable)
            .Select(source => source.AgentId)
            .ToHashSet();
        if (rollups.Any(rollup => unavailableAgents.Contains(rollup.AgentId)))
            readStatus = UsageSourceReadStatus.Partial;

        UsageSourceDiagnostic[] diagnostics = _sources.Select((source, index) =>
            new UsageSourceDiagnostic(
                source.AgentId,
                readResults[index].Status,
                readResults[index].Issue,
                source.PersistenceStrategy != UsagePersistenceStrategy.Ingest)).ToArray();

        return new LocalUsageRefreshResult(
            rollups,
            fromInclusive,
            today,
            SourceKind,
            readStatus,
            diagnostics,
            hasMultipleRealSources: HasMultipleRealSources);
    }

    /// <summary>
    /// Cached rollups prove past usage, not current presence. The root probe keeps an
    /// uninstalled tool from reporting a detected source while retained history stays visible.
    /// </summary>
    private static UsageSourceDiagnostic CreateCachedDiagnostic(
        IUsageEventSource source,
        HashSet<AgentId> cachedAgents)
    {
        bool hasCachedData = cachedAgents.Contains(source.AgentId);
        UsageSourceIssueKind rootIssue = ProbeRoot(source);
        if (rootIssue != UsageSourceIssueKind.Empty)
        {
            return new UsageSourceDiagnostic(
                source.AgentId,
                UsageSourceReadStatus.NoData,
                rootIssue,
                RetainsLastReliableSnapshot: hasCachedData);
        }

        return hasCachedData
            ? new UsageSourceDiagnostic(
                source.AgentId,
                UsageSourceReadStatus.Complete,
                UsageSourceIssueKind.None,
                RetainsLastReliableSnapshot: true)
            : new UsageSourceDiagnostic(
                source.AgentId,
                UsageSourceReadStatus.NoData,
                UsageSourceIssueKind.Empty,
                RetainsLastReliableSnapshot: false);
    }

    private static UsageSourceIssueKind ProbeRoot(IUsageEventSource source)
    {
        if (source is not IRootDetectingUsageEventSource rootDetecting)
        {
            return UsageSourceIssueKind.Empty;
        }

        try
        {
            return rootDetecting.IsRootAvailable
                ? UsageSourceIssueKind.Empty
                : UsageSourceIssueKind.RootUnavailable;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return UsageSourceIssueKind.AccessBlocked;
        }
    }

    private static async Task<UsageSourceReadResult> ReadSourceSafelyAsync(
        IUsageEventSource source,
        bool forceRefresh, CancellationToken cancellationToken)
    {
        try
        {
            return await source.ReadForRefreshAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new UsageSourceReadResult(
                [],
                UsageSourceReadStatus.NoData,
                exception is UnauthorizedAccessException or System.Security.SecurityException or IOException
                    ? UsageSourceIssueKind.AccessBlocked
                    : UsageSourceIssueKind.ReadFailed);
        }
    }
}
