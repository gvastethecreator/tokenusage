using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;

namespace TokenUsage.Core.Usage;

/// <summary>
/// Serializes local collection across the app and CLI. Hooks leave one pending request rather
/// than waiting in another process; an active collector drains it before finishing. A running
/// app also listens for that request, so a hook can hand the work over instead of refreshing.
/// </summary>
public static class LocalUsageRefreshGate
{
    private static readonly TimeSpan AcknowledgePollInterval = TimeSpan.FromMilliseconds(20);

    public static async Task<T> RunAsync<T>(string databasePath,
        Func<CancellationToken, Task<T>> refresh, CancellationToken cancellationToken = default) =>
        (await Start(databasePath, refresh, waitForTurn: true, cancellationToken).ConfigureAwait(false)).Result!;

    public static async Task<bool> TryRunAsync<T>(string databasePath,
        Func<CancellationToken, Task<T>> refresh, CancellationToken cancellationToken = default) =>
        (await Start(databasePath, refresh, waitForTurn: false, cancellationToken).ConfigureAwait(false)).Ran;

    /// <summary>
    /// Hands a refresh request to a running app. Returns true when the app took the pending
    /// request within <paramref name="acknowledgeTimeout"/>; false means no app listens or it
    /// did not answer, and the caller refreshes on its own.
    /// </summary>
    public static async Task<bool> TryHandOffAsync(string databasePath, TimeSpan acknowledgeTimeout,
        CancellationToken cancellationToken = default)
    {
        (string name, string pendingPath) = Identify(databasePath);
        if (!OperatingSystem.IsWindows()) return false;
        EventWaitHandle? listener;
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name + ".Request", out listener)) return false;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return false;
        }

        using (listener)
        {
            MarkPending(pendingPath);
            listener.Set();
        }

        // The listener takes the marker as its acknowledgement; so does a collector that is
        // already running, because its next pass covers the request.
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (File.Exists(pendingPath))
        {
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= acknowledgeTimeout) return false;
            await Task.Delay(AcknowledgePollInterval, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// Listens for hook requests while the returned handle lives. Each signal that finds a
    /// pending request takes it and calls <paramref name="onRequest"/> on a pool thread.
    /// </summary>
    public static IDisposable ListenForRequests(string databasePath, Action onRequest)
    {
        ArgumentNullException.ThrowIfNull(onRequest);
        (string name, string pendingPath) = Identify(databasePath);
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Hook hand-off needs named Windows events.");
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Request");
        RegisteredWaitHandle registration = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            try
            {
                if (ConsumePending(pendingPath)) onRequest();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The marker stays for the next collector pass or the hook's own fallback.
            }
        }, state: null, Timeout.Infinite, executeOnlyOnce: false);
        return new Listener(signal, registration);
    }

    private static (string Name, string PendingPath) Identify(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        string fullPath = Path.GetFullPath(databasePath);
        string identity = OperatingSystem.IsWindows() ? fullPath.ToUpperInvariant() : fullPath;
        string name = "TokenUsage.LocalUsageRefresh."
            + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24];
        return (name, fullPath + ".refresh-pending");
    }

    private sealed class Listener(EventWaitHandle signal, RegisteredWaitHandle registration) : IDisposable
    {
        public void Dispose()
        {
            registration.Unregister(null);
            signal.Dispose();
        }
    }

    private static Task<(bool Ran, T? Result)> Start<T>(string databasePath,
        Func<CancellationToken, Task<T>> refresh, bool waitForTurn, CancellationToken cancellationToken)
    {
        (string name, string pendingPath) = Identify(databasePath);
        ArgumentNullException.ThrowIfNull(refresh);
        // A mutex is released by the OS if its process dies. Its thread affinity requires
        // keeping acquisition and release on this worker, including across asynchronous I/O.
        return Task.Factory.StartNew(() => Run(name, pendingPath, refresh,
            waitForTurn, cancellationToken), cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private static (bool Ran, T? Result) Run<T>(string name, string pendingPath,
        Func<CancellationToken, Task<T>> refresh, bool waitForTurn, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var running = new Mutex(false, name);
        if (!waitForTurn)
        {
            // Publish before trying ownership. If the previous owner has already finished its
            // final check, we acquire the released mutex and service our own request.
            MarkPending(pendingPath);
        }

        bool ran = false;
        T? result = default;
        OperationCanceledException? canceled = null;
        while (true)
        {
            bool acquired;
            try
            {
                acquired = waitForTurn && !ran && canceled is null
                    ? WaitHandle.WaitAny([running, cancellationToken.WaitHandle]) == 0
                    : running.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            if (!acquired)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return (ran, result);
            }

            try
            {
                do
                {
                    bool pendingPass = ConsumePending(pendingPath);
                    CancellationToken passToken = cancellationToken;
                    if (cancellationToken.IsCancellationRequested)
                    {
                        canceled ??= new OperationCanceledException(cancellationToken);
                        if (!pendingPass) break;
                        // A hook already exited after handing us this request. Its collection
                        // must survive cancellation of the panel's own refresh.
                        passToken = CancellationToken.None;
                    }
                    try
                    {
                        result = refresh(passToken).GetAwaiter().GetResult();
                        ran = true;
                    }
                    catch (OperationCanceledException exception) when (passToken.IsCancellationRequested)
                    {
                        canceled = exception;
                        if (pendingPass) MarkPending(pendingPath);
                    }
                    catch
                    {
                        if (pendingPass) MarkPending(pendingPath);
                        throw;
                    }
                }
                while (File.Exists(pendingPath));
            }
            finally
            {
                running.ReleaseMutex();
            }

            // Close the race between the final pending check and releasing ownership. If a
            // new owner got there first, that owner will service the marker instead.
            if (!File.Exists(pendingPath))
            {
                if (canceled is not null) ExceptionDispatchInfo.Capture(canceled).Throw();
                return (ran, result);
            }
        }
    }

    private static bool ConsumePending(string pendingPath)
    {
        try
        {
            // Opening an existing marker and deleting that handle is atomic with respect to
            // absence. A hook that creates the marker after a failed open keeps its request.
            using var pending = new FileStream(pendingPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void MarkPending(string pendingPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(pendingPath)!);
        using var pending = new FileStream(pendingPath, FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);
    }
}
