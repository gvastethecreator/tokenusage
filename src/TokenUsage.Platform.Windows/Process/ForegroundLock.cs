using TokenUsage.Platform.Windows.Native;

namespace TokenUsage.Platform.Windows.Processes;

/// <summary>
/// Keeps other apps from taking the foreground while a provider tool runs. A tool started by
/// TokenUsage inherits its right to bring a window forward, and <c>agy</c> passes it to the
/// running Antigravity editor, which then hid the panel. The lock only takes effect while
/// TokenUsage is in front, and Windows lifts it as soon as the user clicks elsewhere or presses Alt.
/// </summary>
public static class ForegroundLock
{
    private static readonly Lock Gate = new();
    private static int _holders;

    public static IDisposable Enter()
    {
        lock (Gate)
        {
            if (_holders++ == 0) _ = NativeMethods.LockSetForegroundWindow(NativeMethods.LockSetForegroundLock);
        }

        return new Lease();
    }

    private sealed class Lease : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (Gate)
            {
                if (--_holders == 0) _ = NativeMethods.LockSetForegroundWindow(NativeMethods.LockSetForegroundUnlock);
            }
        }
    }
}
