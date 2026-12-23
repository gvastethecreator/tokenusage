using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.LocalScan;
using TokenUsage.Providers.Pricing;

namespace TokenUsage.Providers.Devin;

/// <summary>
/// Reads Devin CLI/Desktop model-request metrics from sessions.db. SQLite's JSON
/// projection selects only identifiers, timestamps, model names, and numeric counters;
/// message text, tool calls, workspace paths, and session metadata never enter the reader.
/// Devin copies the same request across conversation branches, so request identity is
/// deduplicated before events are emitted.
/// </summary>
public sealed class DevinUsageEventSource :
    IWindowedSnapshotUsageEventSource,
    IRootDetectingUsageEventSource
{
    public const string ParserVersion = "devin-message-metrics/1";
    // The file also holds conversation text and a search index, so an active user passes several GB.
    private const long DefaultMaximumDatabaseBytes = 64L * 1024 * 1024 * 1024;
    private const int DefaultMaximumRows = 500_000;
    private const long MaximumPlausibleTokens = 1L << 36;

    private readonly string _databasePath;
    private readonly string _groupingTimeZoneId;
    private readonly int _maximumRows;
    private readonly long _maximumDatabaseBytes;
    private readonly DevinUsageCheckpointStore _checkpoints;

    public DevinUsageEventSource(
        string groupingTimeZoneId,
        string? roamingAppDataDirectory = null,
        string? databasePathOverride = null,
        int maximumRows = DefaultMaximumRows,
        long maximumDatabaseBytes = DefaultMaximumDatabaseBytes,
        string? checkpointPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupingTimeZoneId);
        _ = TimeZoneInfo.FindSystemTimeZoneById(groupingTimeZoneId);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumRows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumDatabaseBytes, 1);
        string roaming = roamingAppDataDirectory
            ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(roaming))
        {
            roaming = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData",
                "Roaming");
        }

        _databasePath = databasePathOverride is null
            ? Path.GetFullPath(Path.Combine(roaming, "devin", "cli", "sessions.db"))
            : Path.GetFullPath(databasePathOverride);
        _groupingTimeZoneId = groupingTimeZoneId;
        _maximumRows = maximumRows;
        _maximumDatabaseBytes = maximumDatabaseBytes;
        _checkpoints = new DevinUsageCheckpointStore(checkpointPath);
    }

    public AgentId AgentId { get; } = new("devin");

    public SourceKind SourceKind => SourceKind.LocalDatabase;

    public string EventParserVersion => ParserVersion;

    public int ReconciliationWindowDays => UsagePeriodPolicy.ReconciliationDays;

    public bool IsRootAvailable => File.Exists(_databasePath);

    public Task<UsageSourceReadResult> ReadAsync(CancellationToken cancellationToken = default) =>
        ReadForRefreshAsync(forceRefresh: false, cancellationToken);

    public async Task<UsageSourceReadResult> ReadForRefreshAsync(
        bool forceRefresh,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var prepared = await _checkpoints.PrepareAsync(
                state => ReadCore(state, forceRefresh, cancellationToken), cancellationToken).ConfigureAwait(false);
            return prepared.Result with { Checkpoint = prepared.Checkpoint, GroupingTimeZoneId = _groupingTimeZoneId };
        }
        catch (Exception exception) when (exception is SqliteException
                                           or IOException
                                           or UnauthorizedAccessException)
        {
            // The interrupted read is dropped with its checkpoint state, so the next one repeats it.
            return new UsageSourceReadResult(
                [],
                UsageSourceReadStatus.NoData,
                UsageSourceIssueKind.AccessBlocked);
        }
    }

    private UsageSourceReadResult ReadCore(DevinCheckpointState state, bool forceRefresh, CancellationToken cancellationToken)
    {
        if (!IsRootAvailable)
        {
            return new UsageSourceReadResult(
                [],
                UsageSourceReadStatus.NoData,
                UsageSourceIssueKind.RootUnavailable);
        }

        var info = new FileInfo(_databasePath);
        long databaseBytes = info.Length;
        var wal = new FileInfo(_databasePath + "-wal");
        if (wal.Exists)
        {
            databaseBytes = checked(databaseBytes + wal.Length);
        }

        if (info.Length <= 0
            || databaseBytes > _maximumDatabaseBytes
            || (info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return new UsageSourceReadResult(
                [],
                UsageSourceReadStatus.NoData,
                UsageSourceIssueKind.AccessBlocked);
        }

        return ReadDatabase(state, info.CreationTimeUtc.Ticks, forceRefresh, cancellationToken);
    }

    private UsageSourceReadResult ReadDatabase(DevinCheckpointState state, long databaseCreatedTicks,
        bool forceRefresh, CancellationToken cancellationToken)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            DefaultTimeout = 1,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        LocalUsageSqlite.ExecuteControl(connection, "PRAGMA busy_timeout=250", cancellationToken);
        LocalUsageSqlite.ExecuteControl(connection, "PRAGMA query_only=ON", cancellationToken);
        HashSet<string> columns = LocalUsageSqlite.GetColumns(connection, "message_nodes", cancellationToken);
        HashSet<string> stateColumns = LocalUsageSqlite.GetColumns(connection, "app_state", cancellationToken);
        if (!columns.Contains("row_id")
            || !columns.Contains("session_id")
            || !columns.Contains("chat_message")
            || !columns.Contains("created_at")
            || !stateColumns.Contains("key")
            || !stateColumns.Contains("value")
            || !HasSupportedSchemaCompatibility(connection, cancellationToken))
        {
            return new UsageSourceReadResult(
                [],
                UsageSourceReadStatus.NoData,
                UsageSourceIssueKind.UnsupportedSchema);
        }

        // Row IDs only grow, so a read starts after the last one and repeats the rows that were
        // unfinished or unreadable before.
        if (forceRefresh || databaseCreatedTicks != state.DatabaseCreatedTicks
            || ReadLastRowId(connection, cancellationToken) < state.LastRowId)
        {
            state.Restart();
            state.DatabaseCreatedTicks = databaseCreatedTicks;
        }

        long[] retryRows = [.. state.UnfinishedRows, .. state.UnreadableRows];
        if (retryRows.Length > 0)
        {
            ReadRows(connection, state, "row_id IN (SELECT value FROM json_each($bound))",
                JsonSerializer.Serialize(retryRows), cancellationToken);
        }

        bool isTruncated = ReadRows(connection, state, "row_id > $bound", state.LastRowId, cancellationToken);
        bool isPartial = isTruncated || state.UnreadableRows.Count > 0;
        if (state.Requests.Count == 0)
        {
            return new UsageSourceReadResult(
                [],
                isPartial ? UsageSourceReadStatus.Partial : UsageSourceReadStatus.NoData,
                isPartial ? UsageSourceIssueKind.PartialScan : UsageSourceIssueKind.Empty);
        }

        if (state.Progress is null || state.Changed.Count > 0)
        {
            state.Progress = Guid.NewGuid().ToString("N");
        }

        UsageEvent[] changed = CreateEvents(state.Changed.Select(key => KeyValuePair.Create(key, state.Requests[key])));
        return new UsageSourceReadResult(
            changed,
            isPartial ? UsageSourceReadStatus.Partial : UsageSourceReadStatus.Complete,
            isPartial ? UsageSourceIssueKind.PartialScan : null)
        {
            ObservationMode = forceRefresh ? UsageObservationMode.Snapshot
                : changed.Length > 0 ? UsageObservationMode.Delta : UsageObservationMode.Unchanged,
            Progress = new UsageSourceProgress(
                $"devin/{ParserVersion}/{_groupingTimeZoneId}",
                state.PreviousProgress,
                state.Progress,
                () => CreateEvents(state.Requests)),
        };
    }

    private static long ReadLastRowId(SqliteConnection connection, CancellationToken cancellationToken)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT coalesce(max(row_id), 0) FROM message_nodes";
        using CancellationTokenRegistration registration = cancellationToken.Register(command.Cancel);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Reads the selected rows into the checkpoint state. Returns true when the row budget ended the read early.</summary>
    private bool ReadRows(SqliteConnection connection, DevinCheckpointState state, string filter, object bound,
        CancellationToken cancellationToken)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $$"""
            WITH bounded AS (
              SELECT CASE WHEN NOT coalesce(json_valid(chat_message), 0) THEN '{}'
                          WHEN json_extract(chat_message, '$.role') = 'assistant' THEN chat_message
                     END AS chat_message,
                     created_at,
                     row_id
              FROM message_nodes
              WHERE {{filter}}
              ORDER BY row_id
              LIMIT $limit
            )
            SELECT
              json_type(chat_message, '$.metadata.metrics'),
              json_extract(chat_message, '$.message_id'),
              json_extract(chat_message, '$.metadata.request_id'),
              json_extract(chat_message, '$.metadata.created_at'),
              created_at,
              CASE WHEN json_type(chat_message, '$.metadata.generation_model') = 'text'
                   THEN json_extract(chat_message, '$.metadata.generation_model') END,
              json_extract(chat_message, '$.metadata.finish_reason'),
              json_extract(chat_message, '$.metadata.started_generation_at'),
              nullif(chat_message -> '$.metadata.metrics.input_tokens', 'null'),
              nullif(chat_message -> '$.metadata.metrics.output_tokens', 'null'),
              nullif(chat_message -> '$.metadata.metrics.cache_read_tokens', 'null'),
              nullif(chat_message -> '$.metadata.metrics.cache_creation_tokens', 'null'),
              nullif(chat_message -> '$.metadata.metrics.context_input_tokens', 'null'),
              chat_message IS NULL AS skip_non_assistant,
              row_id
            FROM bounded
            """;
        command.Parameters.AddWithValue("$bound", bound);
        command.Parameters.AddWithValue("$limit", checked(_maximumRows + 1L));
        using CancellationTokenRegistration registration = cancellationToken.Register(command.Cancel);
        using SqliteDataReader reader = command.ExecuteReader();
        int rowsRead = 0;
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++rowsRead > _maximumRows)
            {
                return true;
            }

            long rowId = reader.GetInt64(14);
            bool wasUnfinished = state.UnfinishedRows.Remove(rowId);
            state.UnreadableRows.Remove(rowId);
            state.LastRowId = Math.Max(state.LastRowId, rowId);

            // Non-assistant nodes consume the scan budget. Invalid JSON has no metrics and fails validation.
            if (reader.GetBoolean(13))
            {
                continue;
            }

            if (!TryReadRequest(reader, out string? identity, out DevinRequest? request))
            {
                state.UnreadableRows.Add(rowId);
                continue;
            }

            if (reader.IsDBNull(6))
            {
                state.UnfinishedRows.Add(rowId);
            }

            if (identity is null || request is null)
            {
                continue;
            }

            string key = Hash($"devin\0message-metrics-v1\0{identity}");
            if (!state.Requests.TryGetValue(key, out DevinRequest? existing)
                || (wasUnfinished && existing != request))
            {
                state.Requests[key] = request;
                state.Changed.Add(key);
            }
            else if (!SameUsage(existing, request))
            {
                // Branch copies are the same billable request. A numeric conflict has no
                // authoritative resolution in the file, so keep the first copy and mark the scan.
                state.UnreadableRows.Add(rowId);
            }
        }

        return false;
    }

    private static bool HasSupportedSchemaCompatibility(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT value
            FROM app_state
            WHERE key = 'schema_compat_version'
            LIMIT 1
            """;
        using CancellationTokenRegistration registration = cancellationToken.Register(command.Cancel);
        object? value = command.ExecuteScalar();
        return value switch
        {
            string text when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long version) =>
                version == 0,
            long version => version == 0,
            int version => version == 0,
            _ => false,
        };
    }

    private static bool TryReadRequest(SqliteDataReader reader, out string? identity, out DevinRequest? request)
    {
        identity = null;
        request = null;
        if (!string.Equals(reader.GetValue(0) as string, "object", StringComparison.Ordinal))
        {
            return false;
        }

        string? messageId = ReadIdentifier(reader, 1, 200);
        string? requestId = ReadIdentifier(reader, 2, 200);
        string? model = ReadIdentifier(reader, 5, 200);
        string? finishReason = ReadIdentifier(reader, 6, 100);
        if (model is null || (messageId is null && requestId is null))
        {
            return false;
        }

        object inputRaw = reader.GetValue(8);
        object outputRaw = reader.GetValue(9);
        bool inputIsNull = IsNull(inputRaw);
        bool outputIsNull = IsNull(outputRaw);
        if (inputIsNull || outputIsNull)
        {
            // A generation in progress can already have a metrics object without its final
            // input/output counters. It is not a malformed completed request.
            return finishReason is null;
        }

        if (!TryOptionalToken(reader, 8, out long input)
            || !TryOptionalToken(reader, 9, out long output)
            || !TryOptionalToken(reader, 10, out long cacheRead)
            || !TryOptionalToken(reader, 11, out long cacheWrite))
        {
            return false;
        }

        if (IsNull(reader.GetValue(12))
            || !TryOptionalToken(reader, 12, out long contextInput)
            || contextInput != checked(input + cacheRead + cacheWrite))
        {
            return false;
        }

        if (!TryTimestamp(reader.GetValue(3), out DateTimeOffset occurredAtUtc)
            && !TryUnixSeconds(reader.GetValue(4), out occurredAtUtc))
        {
            return false;
        }

        var tokens = new TokenBreakdown(input, output, reasoning: 0, cacheRead, cacheWrite);
        if (tokens.Total == 0)
        {
            return true;
        }

        DateTimeOffset? startedAtUtc = TryTimestamp(reader.GetValue(7), out DateTimeOffset started)
            && started <= occurredAtUtc
            ? started
            : null;
        identity = requestId ?? messageId!;
        request = new DevinRequest(model, occurredAtUtc, startedAtUtc, tokens,
            HasCacheRead: !reader.IsDBNull(10), HasCacheWrite: !reader.IsDBNull(11));
        return true;
    }

    private UsageEvent[] CreateEvents(IEnumerable<KeyValuePair<string, DevinRequest>> requests) => requests
        .Select(pair => CreateEvent(pair.Key, pair.Value))
        .OrderBy(item => item.OccurredAtUtc)
        .ThenBy(item => item.EventKey.Value, StringComparer.Ordinal)
        .ToArray();

    private UsageEvent CreateEvent(string key, DevinRequest request)
    {
        DevinModelIdentity modelIdentity = NormalizeModel(request.Model);
        var detail = new UsageDetailMetadata(
            recordKind: UsageRecordKind.RequestFinal,
            input: UsageComponentAvailability.Measured,
            output: UsageComponentAvailability.Measured,
            reasoning: UsageComponentAvailability.Unavailable,
            cacheRead: request.HasCacheRead ? UsageComponentAvailability.Measured : UsageComponentAvailability.Unavailable,
            cacheWrite: request.HasCacheWrite ? UsageComponentAvailability.Measured : UsageComponentAvailability.Unavailable);
        return new UsageEvent(
            new UsageEventKey(key),
            AgentId,
            ResolveModelProvider(modelIdentity.Observed),
            new ModelId(modelIdentity.Canonical),
            request.OccurredAtUtc,
            _groupingTimeZoneId,
            request.Tokens,
            CostObservation.Unavailable(),
            ParserVersion,
            CoverageKind.Unpriced,
            timePrecision: request.StartedAtUtc is null ? UsageTimePrecision.Timestamp : UsageTimePrecision.Interval,
            intervalStartedAtUtc: request.StartedAtUtc,
            observedModelId: modelIdentity.Observed == modelIdentity.Canonical
                ? null
                : new ModelId(modelIdentity.Observed),
            reasoningEffort: modelIdentity.ReasoningEffort,
            serviceTier: modelIdentity.ServiceTier,
            detailMetadata: detail);
    }

    private static bool SameUsage(DevinRequest first, DevinRequest second) =>
        first.Tokens == second.Tokens && NormalizeModel(first.Model) == NormalizeModel(second.Model);

    private static string? ReadIdentifier(SqliteDataReader reader, int ordinal, int maximumLength)
    {
        if (reader.IsDBNull(ordinal) || reader.GetValue(ordinal) is not string text)
        {
            return null;
        }

        text = text.Trim();
        return text.Length > 0 && text.Length <= maximumLength ? text : null;
    }

    private static bool TryOptionalToken(SqliteDataReader reader, int ordinal, out long value)
    {
        value = 0;
        if (reader.IsDBNull(ordinal))
        {
            return true;
        }

        // SQLite -> preserves JSON types: true and "1" must not become one token.
        return long.TryParse(reader.GetString(ordinal), NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value <= MaximumPlausibleTokens;
    }

    private static bool IsNull(object value) => value is null or DBNull;

    private static bool TryTimestamp(object raw, out DateTimeOffset timestamp)
    {
        timestamp = default;
        return raw is string text
            && (text.EndsWith('Z')
                || text.Length >= 6 && text[^6] is '+' or '-' && text[^3] == ':')
            && DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out timestamp)
            && timestamp.Offset == TimeSpan.Zero
            && timestamp.Year is >= 2000 and <= 2100;
    }

    private static bool TryUnixSeconds(object raw, out DateTimeOffset timestamp)
    {
        timestamp = default;
        long seconds = raw switch
        {
            long number => number,
            int number => number,
            _ => -1,
        };
        if (seconds < 0)
        {
            return false;
        }

        try
        {
            timestamp = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return timestamp.Year is >= 2000 and <= 2100;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static DevinModelIdentity NormalizeModel(string raw)
    {
        string observed = ModelIdentity.Sanitize(raw);
        string normalized = observed;
        string? serviceTier = null;
        string? reasoningEffort = null;
        if (!normalized.StartsWith("fusion-", StringComparison.Ordinal))
        {
            if (TryStripSuffix(ref normalized, "-lightning") || TryStripSuffix(ref normalized, "-fast"))
            {
                serviceTier = "fast";
            }
            else if (TryStripSuffix(ref normalized, "-priority"))
            {
                serviceTier = "priority";
            }

            foreach ((string suffix, string effort) in new[]
            {
                ("-xhigh", "xhigh"),
                ("-minimal", "minimal"),
                ("-medium", "medium"),
                ("-high", "high"),
                ("-low", "low"),
                ("-max", "max"),
                ("-none", "none"),
            })
            {
                if (TryStripSuffix(ref normalized, suffix))
                {
                    reasoningEffort = effort;
                    break;
                }
            }
        }

        string canonical = observed.StartsWith("fusion-", StringComparison.Ordinal)
            ? observed
            : ModelIdentity.ForStorage(normalized);
        return new DevinModelIdentity(observed, canonical, reasoningEffort, serviceTier);
    }

    private static bool TryStripSuffix(ref string value, string suffix)
    {
        if (!value.EndsWith(suffix, StringComparison.Ordinal)
            || value.Length == suffix.Length)
        {
            return false;
        }

        value = value[..^suffix.Length];
        return true;
    }

    private static ModelProviderId? ResolveModelProvider(string model)
    {
        string normalized = model.Trim().ToLowerInvariant();
        return normalized switch
        {
            _ when normalized.StartsWith("swe-", StringComparison.Ordinal)
                || normalized is "adaptive" or "compactor" => new ModelProviderId("cognition"),
            _ when normalized.StartsWith("claude-", StringComparison.Ordinal) => new ModelProviderId("anthropic"),
            _ when normalized.StartsWith("gpt-", StringComparison.Ordinal) => new ModelProviderId("openai"),
            _ when normalized.StartsWith("gemini-", StringComparison.Ordinal) => new ModelProviderId("google"),
            _ when normalized.StartsWith("grok-", StringComparison.Ordinal) => new ModelProviderId("xai"),
            _ when normalized.StartsWith("kimi-", StringComparison.Ordinal) => new ModelProviderId("moonshot"),
            _ when normalized.StartsWith("deepseek-", StringComparison.Ordinal) => new ModelProviderId("deepseek"),
            _ when normalized.StartsWith("glm-", StringComparison.Ordinal) => new ModelProviderId("zai"),
            _ when normalized.StartsWith("muse-", StringComparison.Ordinal) => new ModelProviderId("meta"),
            _ when normalized.StartsWith("nemotron-", StringComparison.Ordinal) => new ModelProviderId("nvidia"),
            _ => null,
        };
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private sealed record DevinModelIdentity(
        string Observed,
        string Canonical,
        string? ReasoningEffort,
        string? ServiceTier);
}
