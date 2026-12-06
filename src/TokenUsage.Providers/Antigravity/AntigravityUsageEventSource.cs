using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.LocalScan;
using TokenUsage.Providers.Pricing;

namespace TokenUsage.Providers.Antigravity;

public sealed class AntigravityUsageEventSource :
    IWindowedSnapshotUsageEventSource,
    IRootDetectingUsageEventSource
{
    public const string ParserVersion = "antigravity-gen-metadata/3";
    private const int LookbackDays = 35;
    // Generation metadata embeds the conversation context, so long conversations reach 15 MB.
    private const int DefaultMaximumBlobBytes = 64 * 1024 * 1024;
    private readonly IReadOnlyList<string> _roots;
    private readonly string _groupingTimeZoneId;
    private readonly LocalScanBudget _budget;
    private readonly int _maximumRows;
    private readonly int _maximumBlobBytes;
    private readonly Lock _readsLock = new();
    private readonly Lock _refreshLock = new();
    private readonly StampedSnapshotCache _snapshotCache = new();
    private Dictionary<string, DatabaseRead> _reads = new(StringComparer.OrdinalIgnoreCase);

    public AntigravityUsageEventSource(
        string groupingTimeZoneId,
        string? homeDirectory = null,
        string? dataDirectoryOverride = null,
        int maximumFiles = 10_000,
        long maximumFileBytes = 256 * 1024 * 1024,
        int maximumRows = 1_000_000,
        int maximumBlobBytes = DefaultMaximumBlobBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupingTimeZoneId);
        _ = TimeZoneInfo.FindSystemTimeZoneById(groupingTimeZoneId);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumRows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumBlobBytes, 1);

        string home = homeDirectory
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _roots = ResolveRoots(dataDirectoryOverride, home);
        _groupingTimeZoneId = groupingTimeZoneId;
        _budget = new LocalScanBudget(maximumFiles, maximumFileBytes);
        _maximumRows = maximumRows;
        _maximumBlobBytes = maximumBlobBytes;
    }

    public SourceKind SourceKind => SourceKind.LocalDatabase;

    public AgentId AgentId { get; } = new("antigravity");

    public string EventParserVersion => ParserVersion;

    public int ReconciliationWindowDays => LookbackDays;

    public bool IsRootAvailable => _roots.Any(Directory.Exists);

    public async Task<UsageSourceReadResult> ReadAsync(
        CancellationToken cancellationToken = default) =>
        await Task.Run(() => ReadCore(forceRefresh: false, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

    public Task<UsageSourceReadResult> ReadForRefreshAsync(bool forceRefresh, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            lock (_refreshLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? stamp = CaptureStamp(cancellationToken);
                string id = $"antigravity/{ParserVersion}/{_groupingTimeZoneId}";
                return _snapshotCache.Reuse(stamp, id, _groupingTimeZoneId, forceRefresh)
                    ?? _snapshotCache.Publish(stamp, ReadCore(forceRefresh, cancellationToken), id,
                        _groupingTimeZoneId, forceRefresh);
            }
        }, cancellationToken);

    private string? CaptureStamp(CancellationToken token)
    {
        var state = new LocalScanState(_budget);
        string? stamp = ScanStamp.TryCapture(value =>
        {
            foreach (var item in EnumerateDatabases(state, token))
            {
                if (!state.TryConsumeFile()) break;
                value.AddDatabase(item.Path);
            }
        });
        return state.IsPartial ? null : stamp;
    }

    private UsageSourceReadResult ReadCore(bool forceRefresh, CancellationToken cancellationToken)
    {
        if (!IsRootAvailable)
        {
            return new UsageSourceReadResult(
                [],
                UsageSourceReadStatus.NoData,
                UsageSourceIssueKind.RootUnavailable);
        }

        var state = new LocalScanState(_budget);
        var events = new Dictionary<string, UsageEvent>(StringComparer.Ordinal);
        int rowsRead = 0;
        bool accessBlocked = false;
        Dictionary<string, DatabaseRead> previousReads;
        lock (_readsLock) previousReads = _reads;
        var reads = new Dictionary<string, DatabaseRead>(StringComparer.OrdinalIgnoreCase);
        // The IDE migrated its conversations into the `antigravity` root and left the copies
        // behind. A conversation file is read from the first root that holds it; the events a
        // later copy produced before are retired.
        var conversations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var superseded = new List<UsageEventKey>();

        foreach ((string rootName, string path) in EnumerateDatabases(state, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!state.TryConsumeFile())
            {
                break;
            }

            try
            {
                var info = new FileInfo(path);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0
                    || state.IsFileTooLarge(info.Length))
                {
                    continue;
                }

                // A conversation database whose file and write-ahead log have not changed
                // decodes to the same rows, so the previous decode is reused.
                DatabaseStamp stamp = DatabaseStamp.Of(info);
                if (!forceRefresh && previousReads.TryGetValue(path, out DatabaseRead? read) && read.Stamp == stamp
                    && !read.Partial && !read.UnsupportedSchema
                    && rowsRead + read.Rows <= _maximumRows)
                {
                    rowsRead += read.Rows;
                    reads[path] = read;
                }
                else
                {
                    var fileEvents = new Dictionary<string, UsageEvent>(StringComparer.Ordinal);
                    var fileState = new LocalScanState(_budget);
                    int rowsBefore = rowsRead;
                    ReadDatabase(rootName, path, fileEvents, fileState, ref rowsRead, cancellationToken);
                    read = new DatabaseRead(stamp, fileEvents.Values.ToArray(), rowsRead - rowsBefore,
                        fileState.IsPartial, fileState.UnsupportedSchema);
                    // A decode cut short by the shared row budget is not the file's full content.
                    if (rowsRead <= _maximumRows) reads[path] = read;
                }

                if (!conversations.Add(Path.GetFileName(path)))
                {
                    superseded.AddRange(read.Events.Select(usageEvent => usageEvent.EventKey));
                    continue;
                }

                if (read.Partial) state.MarkPartial();
                if (read.UnsupportedSchema) state.UnsupportedSchema = true;
                foreach (UsageEvent usageEvent in read.Events)
                    events.TryAdd(usageEvent.EventKey.Value, usageEvent);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is SqliteException or IOException or UnauthorizedAccessException)
            {
                state.MarkPartial();
                accessBlocked = true;
            }
        }

        lock (_readsLock) _reads = reads;

        UsageSourceReadStatus status = state.IsPartial
            ? UsageSourceReadStatus.Partial
            : events.Count == 0
                ? UsageSourceReadStatus.NoData
                : UsageSourceReadStatus.Complete;
        UsageSourceIssueKind issue = state.UnsupportedSchema
            ? UsageSourceIssueKind.UnsupportedSchema
            : accessBlocked
                ? UsageSourceIssueKind.AccessBlocked
                : status == UsageSourceReadStatus.NoData
                    ? UsageSourceIssueKind.Empty
                    : status == UsageSourceReadStatus.Partial
                        ? UsageSourceIssueKind.PartialScan
                        : UsageSourceIssueKind.None;

        return new UsageSourceReadResult(
            events.Values
                .OrderBy(usageEvent => usageEvent.OccurredAtUtc)
                .ThenBy(usageEvent => usageEvent.EventKey.Value, StringComparer.Ordinal)
                .ToArray(),
            status,
            issue)
        {
            SupersededEventKeys = superseded,
        };
    }

    private IEnumerable<(string RootName, string Path)> EnumerateDatabases(
        LocalScanState state,
        CancellationToken cancellationToken)
    {
        foreach (string root in _roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(root))
            {
                continue;
            }

            string conversations = Path.Combine(root, "conversations");
            if (!Directory.Exists(conversations))
            {
                continue;
            }

            string[] paths;
            try
            {
                paths = Directory.EnumerateFiles(
                        conversations,
                        "*.db",
                        SearchOption.TopDirectoryOnly)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                state.MarkPartial();
                continue;
            }

            string rootName = Path.GetFileName(root);
            foreach (string path in paths)
            {
                yield return (rootName, path);
            }
        }
    }

    private void ReadDatabase(
        string rootName,
        string path,
        Dictionary<string, UsageEvent> output,
        LocalScanState state,
        ref int rowsRead,
        CancellationToken cancellationToken)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        LocalUsageSqlite.ExecuteControl(connection, "PRAGMA busy_timeout=250", cancellationToken);
        LocalUsageSqlite.ExecuteControl(connection, "PRAGMA query_only=ON", cancellationToken);

        HashSet<string> metadataColumns = LocalUsageSqlite.GetColumns(
            connection,
            "gen_metadata",
            cancellationToken);
        HashSet<string> stepColumns = LocalUsageSqlite.GetColumns(connection, "steps", cancellationToken);
        if (!HasColumns(metadataColumns, "idx", "data")
            || !HasColumns(stepColumns, "idx", "step_payload"))
        {
            state.MarkPartial();
            state.UnsupportedSchema = true;
            return;
        }

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT
              g.idx,
              CASE WHEN length(g.data) <= $blob_limit THEN g.data END,
              CASE WHEN length(s.step_payload) <= $blob_limit THEN s.step_payload END,
              length(g.data),
              length(s.step_payload)
            FROM gen_metadata g
            LEFT JOIN steps s ON s.idx = g.idx
            ORDER BY g.idx
            LIMIT $limit
            """;
        command.Parameters.AddWithValue("$blob_limit", _maximumBlobBytes);
        command.Parameters.AddWithValue("$limit", checked(_maximumRows + 1L));
        using CancellationTokenRegistration registration = cancellationToken.Register(command.Cancel);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++rowsRead > _maximumRows)
            {
                state.MarkPartial();
                break;
            }

            if (reader.IsDBNull(0)
                || reader.IsDBNull(1)
                || reader.IsDBNull(2)
                || reader.IsDBNull(3)
                || reader.IsDBNull(4)
                || reader.GetInt64(3) > _maximumBlobBytes
                || reader.GetInt64(4) > _maximumBlobBytes)
            {
                state.MarkPartial();
                continue;
            }

            if (reader.GetValue(1) is not byte[] metadata
                || reader.GetValue(2) is not byte[] stepPayload)
            {
                state.MarkPartial();
                continue;
            }

            if (metadata.Length > _maximumBlobBytes || stepPayload.Length > _maximumBlobBytes)
            {
                state.MarkPartial();
                continue;
            }

            AntigravityUsageDecode decoded = AntigravityProtoDecoder.DecodeUsage(
                metadata,
                out AntigravityTokenBlock tokenBlock,
                out string? rawModel);
            if (decoded == AntigravityUsageDecode.NoUsage)
            {
                continue;
            }

            if (decoded != AntigravityUsageDecode.Usage
                || !AntigravityProtoDecoder.TryDecodeTimestamp(
                    stepPayload,
                    out DateTimeOffset timestamp))
            {
                state.MarkPartial();
                continue;
            }

            string model = NormalizeModel(rawModel);
            var tokens = new TokenBreakdown(
                tokenBlock.Input,
                tokenBlock.Output,
                reasoning: 0,
                tokenBlock.CacheRead,
                cacheWrite: 0);
            CostObservation cost = KnownModelPricingCatalog.Resolve(model, timestamp, tokens);
            string identity = $"{rootName}\0{Path.GetFileName(path)}\0{reader.GetInt64(0)}";
            var usageEvent = new UsageEvent(
                new UsageEventKey(Hash(identity)),
                AgentId,
                ResolveProvider(model),
                new ModelId(model),
                timestamp,
                _groupingTimeZoneId,
                tokens,
                cost,
                ParserVersion,
                cost.Kind == CostKind.Unavailable
                    ? CoverageKind.Unpriced
                    : CoverageKind.Partial);
            output.TryAdd(usageEvent.EventKey.Value, usageEvent);
        }
    }

    private sealed record DatabaseRead(
        DatabaseStamp Stamp, UsageEvent[] Events, int Rows, bool Partial, bool UnsupportedSchema);

    private readonly record struct DatabaseStamp(long Length, long LastWriteTicks, long WalLength, long WalLastWriteTicks)
    {
        public static DatabaseStamp Of(FileInfo database)
        {
            // A read-only open leaves an empty write-ahead log behind, and a later writer removes
            // it again. An empty log holds no pages, so it stamps like a missing one; otherwise
            // most refreshes decoded every conversation again.
            var wal = new FileInfo(database.FullName + "-wal");
            return wal.Exists && wal.Length > 0
                ? new(database.Length, database.LastWriteTimeUtc.Ticks, wal.Length, wal.LastWriteTimeUtc.Ticks)
                : new(database.Length, database.LastWriteTimeUtc.Ticks, -1, 0);
        }
    }

    private static IReadOnlyList<string> ResolveRoots(string? configured, string home)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return [Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured))];
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        string gemini = Path.Combine(home, ".gemini");
        return
        [
            Path.Combine(gemini, "antigravity"),
            Path.Combine(gemini, "antigravity-cli"),
            Path.Combine(gemini, "antigravity-ide"),
        ];
    }

    private static string NormalizeModel(string? rawModel)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
        {
            return "antigravity-unknown";
        }

        return ModelIdentity.ForStorage(rawModel);
    }

    private static ModelProviderId? ResolveProvider(string model)
    {
        if (model.Contains("claude", StringComparison.Ordinal))
        {
            return new ModelProviderId("anthropic");
        }

        if (model.Contains("gemini", StringComparison.Ordinal))
        {
            return new ModelProviderId("google");
        }

        return null;
    }

    private static bool HasColumns(HashSet<string> columns, params string[] expected) =>
        expected.All(columns.Contains);

    private static string Hash(string value) => Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(value)))
        .ToLowerInvariant();
}

internal readonly record struct AntigravityTokenBlock(long Input, long Output, long CacheRead);

internal enum AntigravityUsageDecode
{
    Unreadable,
    NoUsage,
    Usage,
}

internal static class AntigravityProtoDecoder
{
    private const int MaximumDepth = 32;
    private const int MaximumFields = 200_000;
    private const ulong MaximumPlausibleTokens = 2_000_000;
    private const long EarliestTimestampSeconds = 946_684_800;
    private const long LatestTimestampSeconds = 4_102_444_800;

    /// <summary>
    /// Reads one generation record: field 1 holds the generation, whose field 4 is the usage
    /// block and field 19 the served model. Earlier nested messages carry other ids under field
    /// 21, so the fields are read at these paths, not searched for.
    /// </summary>
    public static AntigravityUsageDecode DecodeUsage(
        byte[] data,
        out AntigravityTokenBlock block,
        out string? model)
    {
        block = default;
        model = null;
        int fieldsRemaining = MaximumFields;
        var record = new List<WireField>();
        if (!TryReadFields(data, ref fieldsRemaining, record)
            || record.FirstOrDefault(field => field.Number == 1 && field.WireType == 2) is not { } generationField)
        {
            return AntigravityUsageDecode.Unreadable;
        }

        ReadOnlySpan<byte> generation = data.AsSpan(generationField.Offset, generationField.Length);
        var generationFields = new List<WireField>();
        if (!TryReadFields(generation, ref fieldsRemaining, generationFields)
            || generationFields.FirstOrDefault(field => field.Number == 4 && field.WireType == 2) is not { } usageField)
        {
            return AntigravityUsageDecode.Unreadable;
        }

        if (generationFields.FirstOrDefault(field => field.Number == 19 && field.WireType == 2) is { } modelField
            && TryReadModel(generation.Slice(modelField.Offset, modelField.Length), out string? served))
        {
            model = served;
        }

        // A generation that was interrupted or failed keeps an empty or kind-only usage block.
        var usageFields = new List<WireField>();
        if (usageField.Length == 0)
        {
            return AntigravityUsageDecode.NoUsage;
        }

        if (!TryReadFields(generation.Slice(usageField.Offset, usageField.Length), ref fieldsRemaining, usageFields))
        {
            return AntigravityUsageDecode.Unreadable;
        }

        if (!usageFields.Any(field => field.Number is 2 or 3 or 5))
        {
            return AntigravityUsageDecode.NoUsage;
        }

        return TryCreateTokenBlock(usageFields, out block)
            ? AntigravityUsageDecode.Usage
            : AntigravityUsageDecode.Unreadable;
    }

    public static bool TryDecodeTimestamp(byte[] data, out DateTimeOffset timestamp)
    {
        int fieldsRemaining = MaximumFields;
        DateTimeOffset? earliest = null;
        bool parsed = WalkTimestamp(data, 0, ref fieldsRemaining, ref earliest);
        timestamp = earliest ?? default;
        return parsed && earliest is not null;
    }

    private static bool WalkTimestamp(
        ReadOnlySpan<byte> data,
        int depth,
        ref int fieldsRemaining,
        ref DateTimeOffset? earliest)
    {
        if (depth > MaximumDepth)
        {
            return false;
        }

        var fields = new List<WireField>();
        if (!TryReadFields(data, ref fieldsRemaining, fields))
        {
            return false;
        }

        if (TryCreateTimestamp(fields, out DateTimeOffset candidate)
            && (earliest is null || candidate < earliest.Value))
        {
            earliest = candidate;
        }

        foreach (WireField field in fields.Where(field => field.WireType == 2))
        {
            _ = WalkTimestamp(
                data.Slice(field.Offset, field.Length),
                depth + 1,
                ref fieldsRemaining,
                ref earliest);
        }

        return true;
    }

    private static bool TryReadFields(
        ReadOnlySpan<byte> data,
        ref int fieldsRemaining,
        List<WireField> output)
    {
        int offset = 0;
        while (offset < data.Length)
        {
            if (--fieldsRemaining < 0 || !TryReadVarint(data, ref offset, out ulong tag))
            {
                return false;
            }

            ulong rawNumber = tag >> 3;
            int wireType = (int)(tag & 7);
            if (rawNumber is 0 or > 100_000)
            {
                return false;
            }

            int number = (int)rawNumber;

            switch (wireType)
            {
                case 0:
                    if (!TryReadVarint(data, ref offset, out ulong value))
                    {
                        return false;
                    }

                    output.Add(new WireField(number, wireType, value, 0, 0));
                    break;
                case 1:
                    if (data.Length - offset < 8)
                    {
                        return false;
                    }

                    offset += 8;
                    output.Add(new WireField(number, wireType, 0, 0, 0));
                    break;
                case 2:
                    if (!TryReadVarint(data, ref offset, out ulong rawLength)
                        || rawLength > int.MaxValue
                        || rawLength > (ulong)(data.Length - offset))
                    {
                        return false;
                    }

                    int length = (int)rawLength;
                    output.Add(new WireField(number, wireType, 0, offset, length));
                    offset += length;
                    break;
                case 5:
                    if (data.Length - offset < 4)
                    {
                        return false;
                    }

                    offset += 4;
                    output.Add(new WireField(number, wireType, 0, 0, 0));
                    break;
                default:
                    return false;
            }
        }

        return output.Count > 0;
    }

    private static bool TryCreateTokenBlock(
        IReadOnlyList<WireField> fields,
        out AntigravityTokenBlock block)
    {
        // Proto3 leaves zero counts out, so an absent count is zero.
        block = default;
        _ = TryFindVarint(fields, 2, out ulong input);
        _ = TryFindVarint(fields, 3, out ulong output);
        _ = TryFindVarint(fields, 5, out ulong cacheRead);
        if (fields.Any(field => field.Number is 2 or 3 or 4 or 5
                                && (field.WireType != 0 || field.Varint > MaximumPlausibleTokens))
            || input + output > MaximumPlausibleTokens)
        {
            return false;
        }

        block = new AntigravityTokenBlock((long)input, (long)output, (long)cacheRead);
        return true;
    }

    private static bool TryCreateTimestamp(
        IReadOnlyList<WireField> fields,
        out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (fields.Count is < 1 or > 2
            || fields.Any(field => field.WireType != 0 || field.Number is not (1 or 2))
            || !TryFindVarint(fields, 1, out ulong rawSeconds)
            || rawSeconds > long.MaxValue)
        {
            return false;
        }

        long seconds = (long)rawSeconds;
        ulong nanos = 0;
        if ((TryFindVarint(fields, 2, out nanos) && nanos >= 1_000_000_000)
            || seconds <= EarliestTimestampSeconds
            || seconds >= LatestTimestampSeconds)
        {
            return false;
        }

        timestamp = DateTimeOffset.FromUnixTimeSeconds(seconds)
            .AddTicks((long)nanos / 100);
        return true;
    }

    private static bool TryReadModel(ReadOnlySpan<byte> data, out string? model)
    {
        model = null;
        if (data.Length is 0 or > 64)
        {
            return false;
        }

        try
        {
            string value = new UTF8Encoding(false, true).GetString(data);
            if (!value.Any(char.IsLetter) || value.Any(char.IsControl))
            {
                return false;
            }

            model = value;
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool TryFindVarint(
        IEnumerable<WireField> fields,
        int number,
        out ulong value)
    {
        WireField? field = fields.FirstOrDefault(
            candidate => candidate.Number == number && candidate.WireType == 0);
        value = field?.Varint ?? 0;
        return field is not null;
    }

    private static bool TryReadVarint(
        ReadOnlySpan<byte> data,
        ref int offset,
        out ulong value)
    {
        value = 0;
        for (int shift = 0; shift < 64 && offset < data.Length; shift += 7)
        {
            byte current = data[offset++];
            value |= (ulong)(current & 0x7f) << shift;
            if ((current & 0x80) == 0)
            {
                return true;
            }
        }

        return false;
    }

    private sealed record WireField(
        int Number,
        int WireType,
        ulong Varint,
        int Offset,
        int Length);
}
