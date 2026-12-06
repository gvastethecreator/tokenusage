using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TokenUsage.Core.Usage;

namespace TokenUsage.Providers.LocalScan;

/// <summary>
/// A process-local, receipt-backed view of a complete source snapshot. A missing destination
/// receipt replays the snapshot; an unsuccessful/partial read never advances this cache.
/// </summary>
internal sealed class StampedSnapshotCache
{
    private string? _stamp;
    private string? _cursor;
    private UsageSourceReadResult? _snapshot;

    public UsageSourceReadResult? Reuse(string? stamp, string cursorId, string zone, bool forceRefresh)
    {
        if (forceRefresh || stamp is null || stamp != _stamp || _snapshot is null || _cursor is null)
            return null;
        return Project(_snapshot, [], UsageObservationMode.Unchanged, cursorId, _cursor, _cursor, zone);
    }

    public UsageSourceReadResult Publish(string? stamp, UsageSourceReadResult next, string cursorId,
        string zone, bool forceRefresh)
    {
        if (stamp is null || next.Status != UsageSourceReadStatus.Complete)
        {
            _stamp = null;
            _snapshot = null;
            _cursor = null;
            return next;
        }

        UsageSourceReadResult? previous = _snapshot;
        string? previousCursor = _cursor;
        string cursor = Guid.NewGuid().ToString("N");
        _stamp = stamp;
        _snapshot = next;
        _cursor = cursor;
        if (forceRefresh || previous is null || previousCursor is null
            || !previous.SupersededEventKeys.SequenceEqual(next.SupersededEventKeys))
            return Project(next, next.Events, UsageObservationMode.Snapshot, cursorId, null, cursor, zone);

        var prior = previous.Events.ToDictionary(item => item.EventKey);
        UsageEvent[] delta = next.Events.Where(item => !prior.TryGetValue(item.EventKey, out UsageEvent? old)
            || old != item).ToArray();
        return Project(next, delta, delta.Length == 0 ? UsageObservationMode.Unchanged : UsageObservationMode.Delta,
            cursorId, previousCursor, cursor, zone);
    }

    private static UsageSourceReadResult Project(UsageSourceReadResult snapshot, IReadOnlyList<UsageEvent> events,
        UsageObservationMode mode, string cursorId, string? previous, string cursor, string zone) =>
        new(events, snapshot.Status, snapshot.Issue)
        {
            ObservationMode = mode,
            Progress = new UsageSourceProgress(cursorId, previous, cursor, () => snapshot.Events),
            GroupingTimeZoneId = zone,
            SupersededEventKeys = snapshot.SupersededEventKeys,
        };
}

/// <summary>Metadata-only stamps. No source payloads or paths are persisted.</summary>
internal sealed class ScanStamp : IDisposable
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly byte[] _buffer = ArrayPool<byte>.Shared.Rent(32 * 1024);
    private int _used;

    public void Add(string value)
    {
        int length = Encoding.UTF8.GetByteCount(value);
        if (_used + sizeof(int) + length > _buffer.Length) Flush();
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_used), length);
        _used += sizeof(int);
        if (length <= _buffer.Length - _used)
        {
            _used += Encoding.UTF8.GetBytes(value, _buffer.AsSpan(_used));
        }
        else
        {
            Flush();
            byte[] large = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                int written = Encoding.UTF8.GetBytes(value, large);
                _hash.AppendData(large.AsSpan(0, written));
            }
            finally { ArrayPool<byte>.Shared.Return(large, clearArray: true); }
        }
    }

    private void Flush()
    {
        _hash.AppendData(_buffer.AsSpan(0, _used));
        _used = 0;
    }

    public void Add(FileInfo file, bool allowMissing = false, bool emptyIsMissing = false)
    {
        Add(file.FullName);
        if (!file.Exists)
        {
            if (!allowMissing) throw new FileNotFoundException();
            Add("missing");
            return;
        }

        if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A reparse point cannot establish a source stamp.");
        if (emptyIsMissing && file.Length == 0)
        {
            Add("missing");
            return;
        }
        Add(string.Create(CultureInfo.InvariantCulture,
            $"{file.Length}:{file.LastWriteTimeUtc.Ticks}:{file.CreationTimeUtc.Ticks}"));
    }

    public void AddDatabase(string path)
    {
        Add(new FileInfo(path));
        Add(new FileInfo(path + "-wal"), allowMissing: true, emptyIsMissing: true);
    }

    public string Finish()
    {
        Flush();
        return Convert.ToHexString(_hash.GetHashAndReset());
    }

    public void Dispose()
    {
        _hash.Dispose();
        ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
    }

    public static string? TryCapture(Action<ScanStamp> capture)
    {
        try
        {
            using var stamp = new ScanStamp();
            capture(stamp);
            return stamp.Finish();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Security.SecurityException) { return null; }
    }
}
