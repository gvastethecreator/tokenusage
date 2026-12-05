using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using TokenUsage.Platform.Windows.Processes;
using TokenUsage.Providers.Codex;

namespace TokenUsage.Runtime.Windows.Codex;

/// <summary>
/// Starts <c>codex app-server</c> sessions, one process at a time across every factory.
/// With a cycle lifetime, one refresh cycle shares one session: the quota read and the
/// usage read lease it in turn, and it closes when the cycle ends, when a lease fails, when
/// its lifetime passes, or when another factory needs the process slot.
/// </summary>
public sealed class CodexAppServerQuotaClientFactory : ICodexQuotaClientFactory
{
    private static readonly Channel<bool> ProcessSlot = CreateGate();
    // An idle shared session keeps the slot. A factory that has to wait for the slot closes
    // that session first, so the one-process rule can never wait on an idle process.
    private static int s_slotWaiters;
    private static CodexAppServerQuotaClientFactory? s_idleHolder;

    private readonly CodexClientOptions _clientOptions;
    private readonly TimeProvider _clock;
    private readonly string? _codexHome;
    private readonly TimeSpan? _cycleSessionLifetime;
    private readonly Channel<bool> _sessionGate = CreateGate();
    // Owned by whoever holds _sessionGate.
    private SharedSession? _session;

    public CodexAppServerQuotaClientFactory(
        TimeProvider clock,
        CodexClientOptions? clientOptions = null,
        string? codexHome = null,
        TimeSpan? cycleSessionLifetime = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _clientOptions = clientOptions ?? new CodexClientOptions(
            "tokenusage",
            "0.1.0",
            "TokenUsage");
        _codexHome = codexHome;
        if (cycleSessionLifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cycleSessionLifetime));
        }

        _cycleSessionLifetime = cycleSessionLifetime;
    }

    // A one-item channel is the asynchronous gate this file uses for both the process slot
    // and the session lease.
    private static Channel<bool> CreateGate()
    {
        var slot = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false,
        });
        slot.Writer.TryWrite(true);
        return slot;
    }

    public ValueTask<CodexClientAvailability> DetectAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CodexClientAvailability availability = CodexExecutableResolver.Resolve() switch
        {
            CodexExecutableResolution.Resolved => CodexClientAvailability.Available,
            CodexExecutableResolution.Missing => CodexClientAvailability.MissingCli,
            CodexExecutableResolution.InvalidOverride => CodexClientAvailability.Unavailable,
            _ => throw new InvalidOperationException("Unknown Codex executable resolution."),
        };

        return ValueTask.FromResult(availability);
    }

    public async Task<ICodexQuotaClient> CreateAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_cycleSessionLifetime is not TimeSpan lifetime)
        {
            return await StartSessionAsync(cancellationToken).ConfigureAwait(false);
        }

        await _sessionGate.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Interlocked.CompareExchange(ref s_idleHolder, null, this);
            if (_session is { } current && !current.CanServe(_clock))
            {
                await CloseSessionAsync().ConfigureAwait(false);
            }

            _session ??= new SharedSession(
                await StartSessionAsync(cancellationToken).ConfigureAwait(false),
                _clock.GetUtcNow() + lifetime);
            return new SessionLease(this, _session);
        }
        catch
        {
            ReleaseSessionGate();
            throw;
        }
    }

    /// <summary>
    /// Ends the current refresh cycle: the shared session closes once its active lease, if
    /// any, is returned. The next cycle starts a new process.
    /// </summary>
    public async ValueTask EndCycleAsync()
    {
        if (_cycleSessionLifetime is null)
        {
            return;
        }

        await _sessionGate.Reader.ReadAsync().ConfigureAwait(false);
        try
        {
            await CloseSessionAsync().ConfigureAwait(false);
        }
        finally
        {
            ReleaseSessionGate();
        }
    }

    private async Task<ProcessOwnedCodexQuotaClient> StartSessionAsync(
        CancellationToken cancellationToken)
    {
        await AcquireProcessSlotAsync(cancellationToken).ConfigureAwait(false);
        bool processSlotTransferred = false;
        try
        {
            if (CodexExecutableResolver.Resolve()
                is not CodexExecutableResolution.Resolved executable)
            {
                throw new CodexClientUnavailableException();
            }

            CodexAppServerProcess process;
            try
            {
                process = await Task.Run(
                    () => CodexAppServerProcess.Start(executable, new CodexAppServerProcessOptions(codexHome: _codexHome)),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (CodexAppServerProcessException)
            {
                throw new CodexClientUnavailableException();
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var client = new CodexAppServerClient(
                    process.ClientInput,
                    process.ClientOutput,
                    _clientOptions,
                    _clock,
                    leaveOpen: true);
                var owner = new ProcessOwnedCodexQuotaClient(
                    client,
                    process,
                    ReleaseProcessSlot);
                processSlotTransferred = true;
                return owner;
            }
            catch
            {
                await DisposeProcessAfterFailedCreationAsync(process).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            if (!processSlotTransferred)
            {
                ReleaseProcessSlot();
            }
        }
    }

    private static async Task AcquireProcessSlotAsync(CancellationToken cancellationToken)
    {
        if (ProcessSlot.Reader.TryRead(out _))
        {
            return;
        }

        Interlocked.Increment(ref s_slotWaiters);
        try
        {
            if (Interlocked.Exchange(ref s_idleHolder, null) is { } holder)
            {
                _ = holder.CloseIdleSessionAsync();
            }

            await ProcessSlot.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref s_slotWaiters);
        }
    }

    private static void ReleaseProcessSlot()
    {
        if (!ProcessSlot.Writer.TryWrite(true))
        {
            throw new InvalidOperationException("The Codex process slot could not be released.");
        }
    }

    /// <summary>Returns a lease while holding <see cref="_sessionGate"/>, and releases it.</summary>
    private async ValueTask ReturnLeaseAsync(SharedSession session)
    {
        try
        {
            if (!ReferenceEquals(session, _session))
            {
                return;
            }

            if (!session.CanServe(_clock) || Volatile.Read(ref s_slotWaiters) > 0)
            {
                await CloseSessionAsync().ConfigureAwait(false);
                return;
            }

            Interlocked.Exchange(ref s_idleHolder, this);
            // A factory that started waiting after the check above may have missed the holder.
            if (Volatile.Read(ref s_slotWaiters) > 0
                && ReferenceEquals(Interlocked.CompareExchange(ref s_idleHolder, null, this), this))
            {
                await CloseSessionAsync().ConfigureAwait(false);
                return;
            }

            session.ArmExpiry(_clock, () => _ = CloseIdleSessionAsync(session));
        }
        finally
        {
            ReleaseSessionGate();
        }
    }

    private async Task CloseIdleSessionAsync(SharedSession? expired = null)
    {
        // Callers never await this, so it may queue behind an active lease or a lease return
        // that has not released the gate yet; the session it then finds is idle.
        await _sessionGate.Reader.ReadAsync().ConfigureAwait(false);
        try
        {
            // A waiter's close is moot once that waiter has the slot; an expiry is only for its own session.
            if (expired is null ? Volatile.Read(ref s_slotWaiters) > 0 : ReferenceEquals(expired, _session))
            {
                await CloseSessionAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            ReleaseSessionGate();
        }
    }

    private void ReleaseSessionGate()
    {
        if (!_sessionGate.Writer.TryWrite(true))
        {
            throw new InvalidOperationException("The Codex session gate could not be released.");
        }
    }

    /// <summary>Closes the shared session; the caller holds <see cref="_sessionGate"/>.</summary>
    private async ValueTask CloseSessionAsync()
    {
        Interlocked.CompareExchange(ref s_idleHolder, null, this);
        SharedSession? session = _session;
        _session = null;
        if (session is null)
        {
            return;
        }

        session.DisarmExpiry();
        try
        {
            await session.Client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Closing is cleanup after the reads finished; it never fails a refresh. The process
            // owner already ran every shutdown fallback and released the slot.
        }
    }

    private static async Task DisposeProcessAfterFailedCreationAsync(
        CodexAppServerProcess process)
    {
        try
        {
            await process.DisposeAsync().ConfigureAwait(false);
        }
        catch (CodexAppServerProcessException)
        {
            // Cleanup ran through every supervised shutdown fallback.
        }
    }

    private sealed class SharedSession(ProcessOwnedCodexQuotaClient client, DateTimeOffset expiresAtUtc)
    {
        private ITimer? _expiry;

        public ProcessOwnedCodexQuotaClient Client { get; } = client;

        /// <summary>Set when any call on a lease failed; such a session is never reused.</summary>
        public bool Failed { get; set; }

        public bool CanServe(TimeProvider clock) =>
            !Failed && clock.GetUtcNow() < expiresAtUtc && Client.IsRunning;

        public void ArmExpiry(TimeProvider clock, Action expire)
        {
            _expiry ??= clock.CreateTimer(
                _ => expire(),
                state: null,
                Max(expiresAtUtc - clock.GetUtcNow(), TimeSpan.Zero),
                Timeout.InfiniteTimeSpan);
        }

        public void DisarmExpiry() => _expiry?.Dispose();

        private static TimeSpan Max(TimeSpan left, TimeSpan right) => left > right ? left : right;
    }

    /// <summary>One caller's turn on the shared session. Any failed call retires the session.</summary>
    private sealed class SessionLease(CodexAppServerQuotaClientFactory owner, SharedSession session) : ICodexQuotaClient
    {
        private int _returned;

        public Task HandshakeAsync(CancellationToken cancellationToken) =>
            RunAsync(() => session.Client.HandshakeAsync(cancellationToken));

        public Task<CodexAccountStatus> ReadAccountStatusAsync(CancellationToken cancellationToken) =>
            RunAsync(() => session.Client.ReadAccountStatusAsync(cancellationToken));

        public Task<CodexRateLimitsSnapshot> ReadRateLimitsAsync(CancellationToken cancellationToken) =>
            RunAsync(() => session.Client.ReadRateLimitsAsync(cancellationToken));

        public Task<CodexTokenUsageSnapshot> ReadTokenUsageAsync(CancellationToken cancellationToken) =>
            RunAsync(() => session.Client.ReadTokenUsageAsync(cancellationToken));

        public ValueTask DisposeAsync() =>
            Interlocked.Exchange(ref _returned, 1) == 0
                ? owner.ReturnLeaseAsync(session)
                : ValueTask.CompletedTask;

        private async Task RunAsync(Func<Task> call)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _returned) != 0, this);
            try
            {
                await call().ConfigureAwait(false);
            }
            catch
            {
                session.Failed = true;
                throw;
            }
        }

        private async Task<T> RunAsync<T>(Func<Task<T>> call)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _returned) != 0, this);
            try
            {
                return await call().ConfigureAwait(false);
            }
            catch
            {
                session.Failed = true;
                throw;
            }
        }
    }

    private sealed class ProcessOwnedCodexQuotaClient(
        CodexAppServerClient client,
        CodexAppServerProcess process,
        Action releaseProcessSlot) : ICodexQuotaClient
    {
        private int _disposeStarted;

        public bool IsRunning => Volatile.Read(ref _disposeStarted) == 0 && process.IsRunning;

        public Task HandshakeAsync(CancellationToken cancellationToken) =>
            client.HandshakeAsync(cancellationToken);

        public Task<CodexAccountStatus> ReadAccountStatusAsync(
            CancellationToken cancellationToken) =>
            client.ReadAccountStatusAsync(cancellationToken);

        public Task<CodexRateLimitsSnapshot> ReadRateLimitsAsync(
            CancellationToken cancellationToken) =>
            client.ReadRateLimitsAsync(cancellationToken);

        public Task<CodexTokenUsageSnapshot> ReadTokenUsageAsync(
            CancellationToken cancellationToken) =>
            client.ReadTokenUsageAsync(cancellationToken);

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
            {
                return;
            }

            try
            {
                ExceptionDispatchInfo? unexpectedFailure = null;
                try
                {
                    await client.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is IOException or ObjectDisposedException)
                {
                    // Cleanup ran; keep an already-read quota result usable.
                }
                catch (Exception exception)
                {
                    unexpectedFailure = ExceptionDispatchInfo.Capture(exception);
                }

                try
                {
                    await process.DisposeAsync().ConfigureAwait(false);
                }
                catch (CodexAppServerProcessException)
                {
                    // The process owner exhausted its shutdown path before throwing.
                }

                unexpectedFailure?.Throw();
            }
            finally
            {
                releaseProcessSlot();
            }
        }
    }
}
