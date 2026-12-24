using TokenUsage.App.Services;
using TokenUsage.App.ViewModels.Dashboard;
using TokenUsage.App.ViewModels.Sample;
using TokenUsage.Core.Appearance;
using TokenUsage.Core.Cache;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Session;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.Claude;

namespace TokenUsage.App.ViewModels;

/// <summary>
/// Live dashboard refresh: owns multi-provider host events and combined publish inputs.
/// </summary>
public sealed class LiveDashboardSession : IDisposable
{
    private const string CodexProviderId = "codex";
    private const string ClaudeProviderId = "claude";
    private static readonly AgentId CodexAgentId = new(CodexProviderId);
    private static readonly AgentId ClaudeAgentId = new(ClaudeProviderId);

    private readonly object _updateSync = new();
    private readonly Lock _quotaSync = new();
    // Providers whose quota windows need local token counts keep session-tracked state.
    private readonly Dictionary<string, ProviderQuotaState> _quotas = new(StringComparer.Ordinal)
    {
        [CodexProviderId] = ProviderQuotaState.Empty,
        [ClaudeProviderId] = ProviderQuotaState.Empty,
    };
    private readonly AppSessionHost _host;
    private readonly LocalUsageCoordinator _localUsage;
    private readonly QuotaResetHistoryStore? _quotaResetHistory;
    private readonly IProviderAccountService? _accounts;
    private readonly SemaphoreSlim _claudeQuotaGate = new(1, 1);
    private bool _claudeQuotaIsStale;
    private CancellationTokenSource? _localRefreshCancellation;
    private Task? _startupLocalRefresh;
    private int _startupLocalRefreshVersion;
    private Task _pendingUpdates = Task.CompletedTask;
    private Func<string, string>? _getString;
    private Func<AppSessionUpdateEventArgs, Task>? _onProviderUpdate;
    private Action<LiveDashboardSession>? _onChanged;
    private SynchronizationContext? _synchronizationContext;
    private volatile bool _publishingEnabled;
    private bool _disposed;
    private int _refreshVersion;
    private int _forcedLocalRefreshVersion = -1;

    public LiveDashboardSession(
        AppSessionHost host,
        LocalUsageCoordinator localUsage,
        QuotaResetHistoryStore? quotaResetHistory = null,
        IProviderAccountService? accounts = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _localUsage = localUsage ?? throw new ArgumentNullException(nameof(localUsage));
        _quotaResetHistory = quotaResetHistory;
        _accounts = accounts;
        _host.Updated += OnSessionUpdated;
    }

    public TimeProvider Clock => _host.Clock;

    public bool UsesCodexAccounts => _accounts?.IsActivated(CodexProviderId) == true;

    public bool UsesClaudeAccounts => _accounts?.IsActivated(ClaudeProviderId) == true;
    public IReadOnlyList<AccountQuota> AccountQuotas { get; private set; } = [];

    /// <summary>The used-or-left and reset-time settings account rows follow.</summary>
    public AppearanceSettings Appearance { get; set; } = AppearanceSettings.Default;

    /// <summary>
    /// The live quota state for one provider. Codex and Claude keep the reading this session
    /// last published, with local token counts per open window; any other provider reads the
    /// shared refresh host's current reading directly.
    /// </summary>
    public ProviderQuotaState GetQuota(string providerId)
    {
        lock (_quotaSync)
        {
            if (_quotas.TryGetValue(providerId, out ProviderQuotaState? tracked))
            {
                return tracked;
            }
        }

        AppSessionState state = _host.Current;
        state.Outcomes.TryGetValue(providerId, out ProviderOutcome? outcome);
        return ProviderQuotaState.Empty with
        {
            Snapshot = state.Snapshots.FirstOrDefault(snapshot => snapshot.ProviderId.Value == providerId),
            Outcome = outcome,
        };
    }

    private void UpdateQuota(string providerId, Func<ProviderQuotaState, ProviderQuotaState> update)
    {
        lock (_quotaSync)
        {
            _quotas[providerId] = update(_quotas[providerId]);
        }
    }

    public LocalUsageCard? RawLocalUsage { get; private set; }

    public IReadOnlyList<DailyUsageRollup> LocalUsageRollups { get; private set; } = [];

    public bool HasLocalUsage { get; private set; }

    /// <summary>How far the running local scan has come, or null while none runs.</summary>
    public LocalUsageRefreshProgress? LocalScanProgress { get; private set; }

    /// <summary>Raised on the bound context when <see cref="LocalScanProgress"/> changes.</summary>
    public event EventHandler? LocalScanProgressChanged;


    public SampleDataState DataState { get; private set; } = SampleDataState.Idle;

    public DateTimeOffset? PublishedObservedAtUtc { get; private set; }

    public DateTimeOffset? RetryAtUtc { get; private set; }

    public bool HasPublished { get; private set; }

    public AppSessionHost Host => _host;

    public void RefreshAccountQuotas() => UpdateAccountQuotas(_host.Current);

    private void UpdateAccountQuotas(AppSessionState state)
    {
        if (_accounts is null || _getString is null) { AccountQuotas = []; return; }
        if (UsesCodexAccounts)
        {
            UpdateQuota(CodexProviderId, _ => ProviderQuotaState.Empty);
        }

        var accounts = _accounts.QuotaAccounts;
        var profileCounts = accounts.GroupBy(account => account.InstanceKey.ProviderId)
            .ToDictionary(group => group.Key, group => group.Count());
        AccountQuota[] next = accounts.Select(account =>
        {
            ProviderSnapshot? snapshot = state.Snapshots.FirstOrDefault(item => item.InstanceKey == account.InstanceKey);
            state.Outcomes.TryGetValue(account.InstanceKey.Value, out ProviderOutcome? outcome);
            return AccountQuota.Create(account, snapshot, outcome, Clock, _getString,
                profileCounts[account.InstanceKey.ProviderId] > 1, Appearance);
        }).ToArray();
        if (next.Length != AccountQuotas.Count
            || next.Where((account, index) => !account.HasSameContent(AccountQuotas[index])).Any())
            AccountQuotas = next;
        HasPublished |= AccountQuotas.Count > 0;
    }

    public void Bind(
        Func<string, string> getString,
        Func<AppSessionUpdateEventArgs, Task> onProviderUpdate,
        Action<LiveDashboardSession> onChanged,
        SynchronizationContext? synchronizationContext)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _getString = getString ?? throw new ArgumentNullException(nameof(getString));
        _onProviderUpdate = onProviderUpdate
            ?? throw new ArgumentNullException(nameof(onProviderUpdate));
        _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
        _synchronizationContext = synchronizationContext;
        Interlocked.Increment(ref _refreshVersion);
        _publishingEnabled = true;
    }

    public async Task RunAsync(
        bool forceRefresh,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_getString is null || _onProviderUpdate is null || _onChanged is null)
        {
            throw new InvalidOperationException("Bind the live dashboard session before refresh.");
        }

        _synchronizationContext ??= SynchronizationContext.Current;
        int version = Interlocked.Increment(ref _refreshVersion);
        Volatile.Write(ref _forcedLocalRefreshVersion, forceRefresh ? version : -1);
        _publishingEnabled = true;

        try
        {
            PublishProviderDetection(version);
            LocalUsageDashboardResult? cached = await _localUsage
                .ReadCachedDashboardAsync(_getString, cancellationToken)
                .ConfigureAwait(true);
            if (cached is not null
                && version == Volatile.Read(ref _refreshVersion)
                && _publishingEnabled)
            {
                RawLocalUsage = cached.Card;
                LocalUsageRollups = cached.Rollups;
                HasLocalUsage = true;
                HasPublished = true;
                _onChanged(this);
            }

            if (await RefreshClaudeQuotaAsync().ConfigureAwait(true)
                && version == Volatile.Read(ref _refreshVersion)
                && _publishingEnabled)
            {
                _onChanged(this);
            }

            if (!_host.IsStarted)
            {
                // The first local scan needs nothing from the live providers, so it runs beside
                // the host start; the start's final update waits for it. Later refreshes keep
                // their order: the providers first, then the local scan.
                Task startupScan = RunLocalRefreshAsync(version, _getString);
                lock (_updateSync)
                {
                    _startupLocalRefresh = startupScan;
                    _startupLocalRefreshVersion = version;
                }

                await _host.StartAsync(forceRefresh, cancellationToken).ConfigureAwait(true);
            }
            else
            {
                await _host.RefreshAsync(
                        AppSessionRefreshReason.Manual,
                        forceRefresh,
                        providerId: null,
                        cancellationToken)
                    .ConfigureAwait(true);
            }

            await WaitForPendingUpdatesAsync().WaitAsync(cancellationToken).ConfigureAwait(true);
            await ReconcileHostStateAsync(version).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException
            or InvalidDataException
            or Microsoft.Data.Sqlite.SqliteException
            or UnauthorizedAccessException
            or TimeoutException)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                UpdateQuota(CodexProviderId, quota => quota with { Outcome = null });
                DataState = SampleDataState.Error;
                _onChanged(this);
            }
        }
    }

    public void Cancel()
    {
        _publishingEnabled = false;
        Interlocked.Increment(ref _refreshVersion);
        lock (_updateSync)
        {
            _localRefreshCancellation?.Cancel();
        }

        _ = _localUsage.EndRefreshCycleAsync().AsTask();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _publishingEnabled = false;
        Interlocked.Increment(ref _refreshVersion);
        _host.Updated -= OnSessionUpdated;
        lock (_updateSync)
        {
            _localRefreshCancellation?.Cancel();
            _localRefreshCancellation?.Dispose();
            _localRefreshCancellation = null;
        }

        _ = _localUsage.EndRefreshCycleAsync().AsTask();
        _getString = null;
        _onProviderUpdate = null;
        _onChanged = null;
        _synchronizationContext = null;
        GC.SuppressFinalize(this);
    }

    private void OnSessionUpdated(object? sender, AppSessionUpdateEventArgs update)
    {
        if (_disposed)
        {
            return;
        }

        int version = Volatile.Read(ref _refreshVersion);
        lock (_updateSync)
        {
            _pendingUpdates = _pendingUpdates
                .ContinueWith(
                    _ => DispatchUpdateAsync(update, version),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default)
                .Unwrap();
        }
    }

    /// <summary>Waits for the already-enqueued host publications to finish applying.</summary>
    public Task WaitForPendingUpdatesAsync()
    {
        lock (_updateSync)
        {
            return _pendingUpdates;
        }
    }

    private Task DispatchUpdateAsync(AppSessionUpdateEventArgs update, int version)
    {
        SynchronizationContext? context = _synchronizationContext;
        if (context is null || ReferenceEquals(SynchronizationContext.Current, context))
        {
            return ApplySessionUpdateAsync(update, version);
        }

        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        context.Post(
            async _ =>
            {
                try
                {
                    await ApplySessionUpdateAsync(update, version);
                    completion.TrySetResult();
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            },
            state: null);
        return completion.Task;
    }

    private async Task ApplySessionUpdateAsync(AppSessionUpdateEventArgs update, int version)
    {
        if (_getString is null || _onProviderUpdate is null || _onChanged is null)
        {
            return;
        }

        if (version != Volatile.Read(ref _refreshVersion) || !_publishingEnabled)
        {
            return;
        }

        await _onProviderUpdate(update).ConfigureAwait(true);
        if (version != Volatile.Read(ref _refreshVersion) || !_publishingEnabled)
        {
            return;
        }

        switch (update.RefreshEvent)
        {
            case CacheFirstEvent.CachePublished cache:
                ProviderSnapshot? codex = cache.Snapshots.FirstOrDefault(candidate =>
                    candidate.InstanceKey.AccountKey is null && !UsesCodexAccounts
                    && string.Equals(candidate.ProviderId.Value, CodexProviderId, StringComparison.Ordinal));
                if (codex is not null)
                {
                    await ObserveResetHistoryAsync(codex).ConfigureAwait(true);
                    IReadOnlyDictionary<string, long> cachedTokens =
                        await SumWindowTokensAsync(codex, CodexAgentId).ConfigureAwait(true);
                    UpdateQuota(CodexProviderId, quota => quota with
                    {
                        Snapshot = codex,
                        WindowUsedTokens = cachedTokens,
                    });
                    PublishedObservedAtUtc = codex.SourceObservedAtUtc;
                    HasPublished = true;
                    DataState = SnapshotFreshness.IsStale(codex, Clock)
                        ? SampleDataState.StaleCacheRefreshing
                        : SampleDataState.CacheRefreshing;
                }

                UpdateAccountQuotas(update.State);
                await RefreshClaudeQuotaAsync().ConfigureAwait(true);
                PublishChanged(version);
                break;

            case CacheFirstEvent.ProviderCompleted provider when provider.ProviderId.Value == "claude":
                await RefreshClaudeQuotaAsync().ConfigureAwait(true);
                PublishChanged(version);
                break;

            case CacheFirstEvent.ProviderCompleted provider when provider.ProviderId.Value == "grok"
                || CliQuotaDashboardProjector.ProviderIds.Contains(provider.ProviderId.Value, StringComparer.Ordinal):
                PublishChanged(version);
                break;

            case CacheFirstEvent.ProviderCompleted provider when provider.InstanceKey.AccountKey is not null:
                UpdateAccountQuotas(update.State);
                PublishChanged(version);
                break;

            case CacheFirstEvent.ProviderCompleted provider:
                ProviderSnapshot? completed = ApplyCodexCompleted(provider);
                if (completed is not null)
                {
                    await ObserveResetHistoryAsync(completed).ConfigureAwait(true);
                    IReadOnlyDictionary<string, long> completedTokens =
                        await SumWindowTokensAsync(completed, CodexAgentId).ConfigureAwait(true);
                    UpdateQuota(CodexProviderId, quota => quota with { WindowUsedTokens = completedTokens });
                }
                PublishChanged(version);
                break;

            case null when update.IsFinal:
                try
                {
                    await (TakeStartupLocalRefresh(version) ?? RunLocalRefreshAsync(version, _getString))
                        .ConfigureAwait(true);
                }
                finally
                {
                    // The local scan holds the cycle's last provider read.
                    await _localUsage.EndRefreshCycleAsync().ConfigureAwait(true);
                }

                // The local scan just added the latest Claude events, so each window's
                // observed token count can move even when the reading itself did not.
                if (await RefreshClaudeQuotaAsync(recountTokens: true).ConfigureAwait(true))
                {
                    PublishChanged(version);
                }

                if (version == Volatile.Read(ref _refreshVersion)
                    && HasLocalUsage
                    && !HasPublished
                    && GetQuota(CodexProviderId).Snapshot is null)
                {
                    HasPublished = true;
                    PublishChanged(version);
                }

                break;
        }
    }

    /// <summary>
    /// A fresh install has no cache and no store, so the first honest provider state comes
    /// from a presence probe. Publishing it here keeps the surfaces from showing an absent
    /// tool as detected while the first scan runs.
    /// </summary>
    private void PublishProviderDetection(int version)
    {
        if (RawLocalUsage is not null
            || _getString is null
            || _onChanged is null
            || !_publishingEnabled
            || version != Volatile.Read(ref _refreshVersion))
        {
            return;
        }

        try
        {
            RawLocalUsage = _localUsage.DetectProviders(_getString);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return;
        }

        _onChanged(this);
    }

    private void PublishChanged(int version)
    {
        if (_publishingEnabled && version == Volatile.Read(ref _refreshVersion))
        {
            _onChanged?.Invoke(this);
        }
    }

    private async Task ReconcileHostStateAsync(int version)
    {
        if (!_publishingEnabled || version != Volatile.Read(ref _refreshVersion))
        {
            return;
        }

        AppSessionState state = _host.Current;
        UpdateAccountQuotas(state);
        state.Outcomes.TryGetValue(CodexProviderId, out ProviderOutcome? outcome);
        ProviderSnapshot? snapshot = state.Snapshots.FirstOrDefault(candidate =>
            candidate.InstanceKey.AccountKey is null && !UsesCodexAccounts
            && string.Equals(candidate.ProviderId.Value, CodexProviderId, StringComparison.Ordinal));
        ProviderQuotaState published = GetQuota(CodexProviderId);
        bool snapshotChanged = snapshot is not null
            && (published.Snapshot is null
                || snapshot.SourceObservedAtUtc != published.Snapshot.SourceObservedAtUtc
                || snapshot.FetchedAtUtc != published.Snapshot.FetchedAtUtc);
        bool outcomeChanged = outcome is not null && !ReferenceEquals(outcome, published.Outcome);
        if (!snapshotChanged && !outcomeChanged)
        {
            if (_accounts?.QuotaAccounts.Count > 0 || _accounts?.WasActivated == true)
            {
                PublishChanged(version);
            }

            return;
        }

        if (outcome is not null)
        {
            UpdateQuota(CodexProviderId, quota => quota with { Outcome = outcome });
            RetryAtUtc = outcome switch
            {
                ProviderOutcome.Throttled throttled => throttled.RetryAtUtc,
                ProviderOutcome.TransientFailure failure => failure.RetryAtUtc,
                ProviderOutcome.ContractFailure failure => failure.RetryAtUtc,
                _ => null,
            };
        }

        if (snapshot is not null)
        {
            await ObserveResetHistoryAsync(snapshot).ConfigureAwait(true);
            UpdateQuota(CodexProviderId, quota => quota with { Snapshot = snapshot });
            PublishedObservedAtUtc = snapshot.SourceObservedAtUtc;
            HasPublished = true;
            DataState = outcome switch
            {
                ProviderOutcome.Throttled => SampleDataState.Throttled,
                ProviderOutcome.TransientFailure or ProviderOutcome.ContractFailure =>
                    SampleDataState.Error,
                ProviderOutcome.PartialSuccess => SampleDataState.Partial,
                _ when SnapshotFreshness.IsStale(snapshot, Clock) => SampleDataState.Stale,
                _ => SampleDataState.Fresh,
            };
        }

        PublishChanged(version);
    }

    private async Task RunLocalRefreshAsync(int version, Func<string, string> getString)
    {
        CancellationTokenSource cancellation = BeginLocalRefresh();
        try
        {
            await RefreshLocalUsageAsync(
                version,
                getString,
                _ => PublishChanged(version),
                cancellation.Token).ConfigureAwait(true);
        }
        finally
        {
            EndLocalRefresh(cancellation);
            ShowLocalScan(null);
        }
    }

    private void ShowLocalScan(LocalUsageRefreshProgress? progress)
    {
        SynchronizationContext? context = _synchronizationContext;
        if (context is null || ReferenceEquals(SynchronizationContext.Current, context))
        {
            Apply();
        }
        else
        {
            context.Post(_ => Apply(), null);
        }

        void Apply()
        {
            if (_disposed) return;
            LocalScanProgress = progress;
            LocalScanProgressChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class LocalScanReporter(LiveDashboardSession session) : IProgress<LocalUsageRefreshProgress>
    {
        public void Report(LocalUsageRefreshProgress value) => session.ShowLocalScan(value);
    }

    /// <summary>
    /// The scan the host start runs beside, for the refresh that started it; any later
    /// final update scans on its own.
    /// </summary>
    private Task? TakeStartupLocalRefresh(int version)
    {
        lock (_updateSync)
        {
            Task? startup = _startupLocalRefreshVersion == version ? _startupLocalRefresh : null;
            _startupLocalRefresh = null;
            return startup;
        }
    }

    private CancellationTokenSource BeginLocalRefresh()
    {
        lock (_updateSync)
        {
            _localRefreshCancellation?.Cancel();
            _localRefreshCancellation?.Dispose();
            _localRefreshCancellation = new CancellationTokenSource();
            return _localRefreshCancellation;
        }
    }

    private void EndLocalRefresh(CancellationTokenSource cancellation)
    {
        lock (_updateSync)
        {
            if (ReferenceEquals(_localRefreshCancellation, cancellation))
            {
                _localRefreshCancellation = null;
            }
        }

        cancellation.Dispose();
    }

    private async Task RefreshLocalUsageAsync(
        int version,
        Func<string, string> getString,
        Action<LiveDashboardSession> onChanged,
        CancellationToken cancellationToken)
    {
        try
        {
            LocalUsageDashboardResult dashboard = await _localUsage
                .RefreshDashboardAsync(getString, new LocalScanReporter(this),
                    forceRefresh: Interlocked.CompareExchange(ref _forcedLocalRefreshVersion, -1, version) == version, cancellationToken)
                .ConfigureAwait(true);
            if (version == Volatile.Read(ref _refreshVersion)
                && !cancellationToken.IsCancellationRequested)
            {
                RawLocalUsage = dashboard.Card;
                LocalUsageRollups = dashboard.Rollups;
                HasLocalUsage = true;
                onChanged(this);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (version == Volatile.Read(ref _refreshVersion))
            {
                RawLocalUsage = RawLocalUsage is { } retained
                    ? retained with
                    {
                        NoticeText = getString("LocalUsageUnavailable"),
                        IsNoticeImportant = true,
                    }
                    : LocalUsageCardProjector.CreateUnavailable(
                        DateOnly.FromDateTime(Clock.GetLocalNow().DateTime),
                        getString,
                        _localUsage.SourceKind);
                HasLocalUsage = true;
                onChanged(this);
            }
        }
    }

    private ProviderSnapshot? ApplyCodexCompleted(CacheFirstEvent.ProviderCompleted provider)
    {
        UpdateQuota(CodexProviderId, quota => quota with { Outcome = provider.Outcome });
        ProviderSnapshot? snapshot = provider.Outcome switch
        {
            ProviderOutcome.Success success => success.Snapshot,
            ProviderOutcome.PartialSuccess partial => partial.Snapshot,
            ProviderOutcome.Throttled throttled => throttled.LastGood,
            ProviderOutcome.TransientFailure failure => failure.LastGood,
            ProviderOutcome.ContractFailure failure => failure.LastGood,
            _ => null,
        };

        RetryAtUtc = provider.Outcome switch
        {
            ProviderOutcome.Throttled throttled => throttled.RetryAtUtc,
            ProviderOutcome.TransientFailure failure => failure.RetryAtUtc,
            ProviderOutcome.ContractFailure failure => failure.RetryAtUtc,
            _ => null,
        };

        if (snapshot is null)
        {
            DataState = SampleDataState.Error;
            return null;
        }

        UpdateQuota(CodexProviderId, quota => quota with { Snapshot = snapshot });
        PublishedObservedAtUtc = snapshot.SourceObservedAtUtc;
        HasPublished = true;
        DataState = provider.Outcome switch
        {
            ProviderOutcome.Throttled => SampleDataState.Throttled,
            ProviderOutcome.TransientFailure or ProviderOutcome.ContractFailure =>
                SampleDataState.Error,
            ProviderOutcome.PartialSuccess => SampleDataState.Partial,
            _ when provider.CacheStatus is not CacheUpdateStatus.Updated =>
                SampleDataState.NotSaved,
            _ when SnapshotFreshness.IsStale(snapshot, Clock) => SampleDataState.Stale,
            _ => SampleDataState.Fresh,
        };
        return snapshot;
    }

    private async Task ObserveResetHistoryAsync(ProviderSnapshot snapshot)
    {
        if (_quotaResetHistory is null || snapshot.InstanceKey.AccountKey is not null
            || (snapshot.ProviderId.Value == CodexProviderId && UsesCodexAccounts))
        {
            return;
        }

        try
        {
            await _quotaResetHistory.ObserveAsync(snapshot).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException
            or InvalidDataException
            or Microsoft.Data.Sqlite.SqliteException
            or UnauthorizedAccessException
            or TimeoutException
            or InvalidOperationException
            or System.Security.SecurityException)
        {
            // Reset history is supplementary; a storage failure must not hide live limits.
        }
    }

    /// <summary>
    /// Loads the Claude Code reading and returns true when the published snapshot changed.
    /// A new reading is added to the reset history exactly like a Codex quota response.
    /// </summary>
    public async Task RefreshLocalQuotaAsync()
    {
        if (_disposed || !_publishingEnabled) return;
        int version = Volatile.Read(ref _refreshVersion);
        if (await RefreshClaudeQuotaAsync().ConfigureAwait(true)) PublishChanged(version);
    }

    /// <summary>
    /// A local scan without the live providers, for a provider hook that handed its refresh to
    /// the app. The scan holds the cycle's only provider read, so the cycle ends with it.
    /// </summary>
    public async Task RefreshLocalUsageAsync()
    {
        if (_disposed || !_publishingEnabled || _getString is null) return;
        int version = Volatile.Read(ref _refreshVersion);
        try
        {
            await RunLocalRefreshAsync(version, _getString).ConfigureAwait(true);
        }
        finally
        {
            await _localUsage.EndRefreshCycleAsync().ConfigureAwait(true);
        }

        if (await RefreshClaudeQuotaAsync(recountTokens: true).ConfigureAwait(true)) PublishChanged(version);
    }

    private async Task<bool> RefreshClaudeQuotaAsync(bool recountTokens = false)
    {
        await _claudeQuotaGate.WaitAsync().ConfigureAwait(true);
        try
        {
            return !_disposed && await ReadClaudeQuotaAsync(recountTokens).ConfigureAwait(true);
        }
        finally
        {
            _claudeQuotaGate.Release();
        }
    }

    private async Task<bool> ReadClaudeQuotaAsync(bool recountTokens)
    {
        AppSessionState state = _host.Current;
        state.Outcomes.TryGetValue(ClaudeProviderId, out ProviderOutcome? outcome);
        // Selected claude-swap accounts replace the single active-account reading.
        ProviderSnapshot? snapshot = UsesClaudeAccounts ? null : outcome switch
        {
            ProviderOutcome.Success success => success.Snapshot,
            ProviderOutcome.PartialSuccess partial => partial.Snapshot,
            ProviderOutcome.TransientFailure failure => failure.LastGood,
            ProviderOutcome.ContractFailure failure => failure.LastGood,
            ProviderOutcome.Throttled throttled => throttled.LastGood,
            ProviderOutcome.NotConfigured or ProviderOutcome.UnsupportedAccount => null,
            _ => state.Snapshots.FirstOrDefault(item => item.ProviderId.Value == ClaudeProviderId && item.InstanceKey.AccountKey is null),
        };
        ProviderQuotaState published = GetQuota(ClaudeProviderId);
        ProviderSnapshot? previous = published.Snapshot;
        bool outcomeChanged = !ReferenceEquals(outcome, published.Outcome);
        UpdateQuota(ClaudeProviderId, quota => quota with { Outcome = outcome });
        bool isStale = snapshot is not null
            && SnapshotFreshness.IsStale(snapshot, Clock, ClaudeDashboardProjector.StaleAfter);
        bool freshnessChanged = isStale != _claudeQuotaIsStale;
        _claudeQuotaIsStale = isStale;
        bool changed = snapshot is null
            ? previous is not null
            : previous is null
                || previous.SourceObservedAtUtc != snapshot.SourceObservedAtUtc
                || !previous.Metrics.OfType<ProgressMetricSnapshot>()
                    .Select(metric => (metric.Id, metric.Used, metric.Limit, metric.ResetsAtUtc))
                    .SequenceEqual(snapshot.Metrics.OfType<ProgressMetricSnapshot>()
                        .Select(metric => (metric.Id, metric.Used, metric.Limit, metric.ResetsAtUtc)));
        if (!changed && !recountTokens)
        {
            return outcomeChanged || freshnessChanged;
        }

        if (snapshot is not null && changed)
        {
            await ObserveResetHistoryAsync(snapshot).ConfigureAwait(true);
        }

        IReadOnlyDictionary<string, long> windowTokens = snapshot is null
            ? ProviderQuotaState.Empty.WindowUsedTokens
            : await SumWindowTokensAsync(snapshot, ClaudeAgentId).ConfigureAwait(true);
        UpdateQuota(ClaudeProviderId, quota => quota with
        {
            Snapshot = snapshot,
            WindowUsedTokens = windowTokens,
        });
        return true;
    }

    private async Task<IReadOnlyDictionary<string, long>> SumWindowTokensAsync(
        ProviderSnapshot quota,
        AgentId agentId)
    {
        Dictionary<string, decimal> durations = quota.Metrics
            .OfType<ScalarMetricSnapshot>()
            .Where(metric => metric.Id.Value.EndsWith(".window-minutes", StringComparison.Ordinal))
            .ToDictionary(
                metric => metric.Id.Value[..^".window-minutes".Length],
                metric => metric.Value,
                StringComparer.Ordinal);

        DateTimeOffset nowUtc = Clock.GetUtcNow();
        var windows = new List<(string MetricId, DateTimeOffset StartUtc)>();
        foreach (ProgressMetricSnapshot metric in quota.Metrics.OfType<ProgressMetricSnapshot>())
        {
            // The generic local history cannot attribute tokens to a provider's scoped pool.
            if (metric.Id.Value.StartsWith(ClaudeUsageSnapshotMapper.ScopedWeeklyMetricPrefix, StringComparison.Ordinal))
                continue;
            if (metric.ResetsAtUtc is not DateTimeOffset resetsAtUtc
                || !durations.TryGetValue(metric.Id.Value, out decimal durationMinutes)
                || durationMinutes <= 0m)
            {
                continue;
            }

            DateTimeOffset windowStartUtc = resetsAtUtc
                - TimeSpan.FromMinutes((double)durationMinutes);
            if (windowStartUtc >= nowUtc)
            {
                continue;
            }

            windows.Add((metric.Id.Value, windowStartUtc));
        }

        var sums = new Dictionary<string, long>();
        if (windows.Count == 0)
        {
            return sums;
        }

        try
        {
            long[] totals = await _localUsage
                .SumTokensSinceAsync(agentId, windows.Select(window => window.StartUtc).ToArray())
                .ConfigureAwait(true);
            for (int index = 0; index < windows.Count; index++)
                sums[windows[index].MetricId] = totals[index];
        }
        // A locked or damaged store must not escape the refresh timer's async void handler.
        catch (Exception exception) when (exception is IOException
            or InvalidDataException
            or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException
            or UnauthorizedAccessException
            or TimeoutException)
        {
            // Spent tokens are supplementary; a store read failure leaves the windows
            // without a used count instead of hiding live limits.
        }

        return sums;
    }
}
