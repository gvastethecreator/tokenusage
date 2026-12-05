using TokenUsage.Core.Storage;
using TokenUsage.Core.Usage;

namespace TokenUsage.Providers.LocalScan;

internal interface IAdmittedCheckpointState
{
    void BeginRead();
}

/// <summary>
/// Checkpoint state that a read prepares and a later persistence admits. Each persistence writes a
/// fresh admission fence, so a read prepared before another persistence is rejected instead of
/// overwriting newer progress. A store without a path keeps its state in memory under a revision.
/// </summary>
internal abstract class AdmittedCheckpointStore<TState>
    where TState : class, IAdmittedCheckpointState
{
    private readonly VersionedDocumentFile? _document;
    private readonly string _displayName;
    private readonly Lock _memoryLock = new();
    private TState? _memory;
    private TState? _cached;
    private string? _cachedAdmission;
    private long _memoryRevision;

    protected AdmittedCheckpointStore(VersionedDocumentFile? document, string displayName)
    {
        _document = document;
        _displayName = displayName;
    }

    protected bool DocumentExists => _document?.Exists == true;

    /// <summary>The database file that holds this store's committed records.</summary>
    protected string? DatabasePath => _document is null ? null : _document.DocumentPath + ".sqlite";

    public Task<(TResult Result, IUsageReadCheckpoint Checkpoint)> PrepareAsync<TResult>(
        Func<TState, TResult> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (_document is not null)
            return _document.RunLockedAsync(() =>
            {
                using var database = new UsageCheckpointDatabase(_document.DocumentPath + ".sqlite");
                string? admission = database.Read("meta", "admission");
                var state = _cached is not null && _cachedAdmission == admission ? _cached : null;
                _cached = null; // A prepared read exclusively owns its mutable state until admission.
                state ??= Load(database);
                Attach(state, database);
                try
                {
                    state.BeginRead();
                    TResult result = read(state);
                    return (result, (IUsageReadCheckpoint)new Pending(this, state, admission, 0));
                }
                finally { Detach(state); }
            }, cancellationToken);
        return Task.Run(() =>
        {
            lock (_memoryLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TState state = CopyForMemoryRead(_memory);
                state.BeginRead();
                TResult result = read(state);
                return (result, (IUsageReadCheckpoint)new Pending(this, state, null, _memoryRevision));
            }
        }, cancellationToken);
    }

    protected abstract TState Load(UsageCheckpointDatabase database);

    protected abstract void Write(UsageCheckpointDatabase database, TState state);

    /// <summary>Binds state that reads rows on demand to the open checkpoint database.</summary>
    protected virtual void Attach(TState state, UsageCheckpointDatabase database) { }

    protected virtual void Detach(TState state) { }

    /// <summary>The state a read prepares from the last committed in-memory state, or a new one.</summary>
    protected virtual TState CopyForMemoryRead(TState? committed) =>
        throw new NotSupportedException($"{_displayName} checkpoint requires a path.");

    private sealed class Pending(AdmittedCheckpointStore<TState> owner,
        TState state, string? admission, long revision) : IUsageReadCheckpoint
    {
        private bool _committed;
        public async Task PersistAsync(Func<Task<bool>> persist, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(persist);
            if (owner._document is not null)
            {
                await owner._document.RunLockedAsync(() =>
                {
                    if (_committed) return true;
                    using var database = new UsageCheckpointDatabase(owner._document.DocumentPath + ".sqlite");
                    if (database.Read("meta", "admission") != admission)
                        throw new IOException($"{owner._displayName} checkpoint changed after this read; retry collection.");
                    cancellationToken.ThrowIfCancellationRequested();
                    // Fence other prepared reads even if persistence fails or withholds rows.
                    // The fence holds no offsets or usage: source progress remains unchanged.
                    string fence = Guid.NewGuid().ToString("N");
                    database.Commit(() => database.Write("meta", "admission", fence));
                    // A replay inside persist may read stored rows through this connection.
                    owner.Attach(state, database);
                    try
                    {
                        // RunLockedAsync owns a thread-affine mutex on a worker thread. Keep that
                        // thread until persistence finishes; the callback must not acquire this lock.
                        if (persist().GetAwaiter().GetResult())
                        {
                            owner.Write(database, state);
                            owner._cached = state;
                            owner._cachedAdmission = fence;
                        }
                    }
                    finally { owner.Detach(state); }
                    _committed = true;
                    return true;
                }, cancellationToken).ConfigureAwait(false);
                return;
            }
            await Task.Run(() =>
            {
                lock (owner._memoryLock)
                {
                    if (_committed) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    if (revision != owner._memoryRevision)
                        throw new IOException($"{owner._displayName} checkpoint changed after this read; retry collection.");
                    owner._memoryRevision++;
                    if (persist().GetAwaiter().GetResult()) owner._memory = state;
                    _committed = true;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
