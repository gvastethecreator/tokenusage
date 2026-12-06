using System.Globalization;
using System.Text;
using TokenUsage.Runtime.Windows.Accounts;

namespace TokenUsage.Runtime.Windows.Claude;

/// <summary>Cache only the projected inventory, not the CLI JSON or credentials. A known roster
/// and usage cache stamp gates reuse; unknown layouts keep using the CLI. A bounded age refreshes
/// an idle switcher even when it has no independent polling process.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "The async semaphore is process-local, lives with the source, and no wait handle is requested.")]
internal sealed class ClaudeSwapInventoryCache(TimeProvider clock)
{
    private static readonly TimeSpan MaximumAge = TimeSpan.FromMinutes(10);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _stamp;
    private string? _key;
    private DateTimeOffset _loadedAt;
    private IReadOnlyList<SwapAccount>? _accounts;

    public async Task<IReadOnlyList<SwapAccount>> ReadAsync(Func<string?> captureStamp, string key,
        bool forceRefresh, Func<CancellationToken, Task<IReadOnlyList<SwapAccount>>> read, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string? stamp = captureStamp();
            DateTimeOffset now = clock.GetUtcNow();
            if (!forceRefresh && stamp is not null && stamp == _stamp && key == _key && _accounts is not null
                && now >= _loadedAt && now - _loadedAt < MaximumAge)
                return _accounts;
            IReadOnlyList<SwapAccount> next = await read(token).ConfigureAwait(false);
            // A concurrent change, including a CLI write, is observed again on the next call.
            _stamp = stamp is not null && stamp == captureStamp() ? stamp : null;
            _key = key;
            _loadedAt = clock.GetUtcNow();
            _accounts = _stamp is null ? null : next;
            return next;
        }
        finally { _gate.Release(); }
    }

    public static string? CaptureStamp(string home, string executable, string? configHome)
    {
        try
        {
            string root = Path.Combine(home, ".claude-swap-backup");
            string roster = Path.Combine(root, "sequence.json");
            string usage = Path.Combine(root, "cache", "usage.json");
            if (!File.Exists(roster) || !File.Exists(usage)) return null;
            var stamp = new StringBuilder();
            foreach (string path in new[]
            {
                executable, roster, usage, Path.Combine(root, "settings.json"),
                Path.Combine(root, "settings.local.json"), Path.Combine(root, "mappings.json"),
                Path.Combine(root, "autoswitch_state.json"), Path.Combine(home, ".claude.json"),
                Path.Combine(configHome ?? Path.Combine(home, ".claude"), ".claude.json"),
                Path.Combine(configHome ?? Path.Combine(home, ".claude"), ".config.json"),
            })
            {
                stamp.Append(path.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(path).Append((char)10);
                var file = new FileInfo(path);
                if (!file.Exists) { stamp.Append("missing\n"); continue; }
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                stamp.Append(string.Create(CultureInfo.InvariantCulture,
                    $"{file.Length}:{file.LastWriteTimeUtc.Ticks}:{file.CreationTimeUtc.Ticks}\n"));
            }
            return stamp.ToString();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or System.Security.SecurityException) { return null; }
    }
}
