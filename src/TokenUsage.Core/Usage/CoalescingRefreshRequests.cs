namespace TokenUsage.Core.Usage;

/// <summary>
/// Turns a burst of refresh requests into few refreshes. The first request waits out the
/// debounce and every request in that window joins it; a request during a refresh queues one
/// more. At most one refresh runs and at most one waits.
/// </summary>
public sealed class CoalescingRefreshRequests : IDisposable
{
    private readonly Func<CancellationToken, Task> _refresh;
    private readonly TimeSpan _debounce;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _sync = new();
    private bool _pending;
    private bool _active;
    private bool _disposed;

    public CoalescingRefreshRequests(
        Func<CancellationToken, Task> refresh,
        TimeSpan debounce,
        TimeProvider clock)
    {
        _refresh = refresh ?? throw new ArgumentNullException(nameof(refresh));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        ArgumentOutOfRangeException.ThrowIfLessThan(debounce, TimeSpan.Zero);
        _debounce = debounce;
    }

    /// <summary>Asks for a refresh. Safe from any thread; never blocks and never throws.</summary>
    public void Request()
    {
        CancellationToken token;
        lock (_sync)
        {
            if (_disposed || _pending)
            {
                return;
            }

            _pending = true;
            if (_active)
            {
                return;
            }

            _active = true;
            token = _lifetime.Token;
        }

        _ = RunAsync(token);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private async Task RunAsync(CancellationToken token)
    {
        bool more = true;
        try
        {
            while (more)
            {
                await Task.Delay(_debounce, _clock, token).ConfigureAwait(false);
                lock (_sync)
                {
                    _pending = false;
                }

                await _refresh(token).ConfigureAwait(false);
                lock (_sync)
                {
                    more = _pending && !_disposed;
                    _active = more;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (more)
            {
                // Canceled or failed: the next request starts a fresh run.
                lock (_sync)
                {
                    _active = false;
                    _pending = false;
                }
            }
        }
    }
}
