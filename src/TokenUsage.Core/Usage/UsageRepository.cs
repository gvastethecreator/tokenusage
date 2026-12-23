using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TokenUsage.Core.Providers;

namespace TokenUsage.Core.Usage;

public sealed record UsageIngestResult(int InsertedCount, int DuplicateCount);

public sealed class UsageSchemaTooNewException(int actualVersion, int supportedVersion)
    : InvalidOperationException(
        $"Usage database schema {actualVersion} is newer than supported schema {supportedVersion}.")
{
    public int ActualVersion { get; } = actualVersion;

    public int SupportedVersion { get; } = supportedVersion;
}

public sealed class UsageSchemaTooOldException(int actualVersion, int supportedVersion)
    : InvalidOperationException(
        $"Usage database schema {actualVersion} is older than supported schema {supportedVersion}. "
        + "Stores from before v0.0.1-preview.6 cannot be upgraded; the original was preserved.")
{
    public int ActualVersion { get; } = actualVersion;

    public int SupportedVersion { get; } = supportedVersion;
}

public sealed partial class UsageRepository
{
    public const int CurrentSchemaVersion = 14;
    public const string RetentionCursorId = "usage-retention/v1";
    private const int SqliteVariableChunkSize = 400;
    private const decimal MicrosPerUsd = 1_000_000m;
    private readonly string _connectionString;
    private readonly bool _isReadOnly;

    private UsageRepository(string databasePath, SqliteOpenMode openMode)
    {
        DatabasePath = databasePath;
        _isReadOnly = openMode == SqliteOpenMode.ReadOnly;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = openMode,
            Cache = _isReadOnly ? SqliteCacheMode.Private : SqliteCacheMode.Shared,
            Pooling = false,
            DefaultTimeout = 5,
        }.ToString();
    }

    public string DatabasePath { get; }

    public static async Task<UsageRepository> OpenAsync(
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        string fullPath = Path.GetFullPath(databasePath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (directory is null)
        {
            throw new ArgumentException("The database path needs a parent directory.", nameof(databasePath));
        }

        Directory.CreateDirectory(directory);
        var repository = new UsageRepository(fullPath, SqliteOpenMode.ReadWriteCreate);
        await repository.EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        return repository;
    }

    public static async Task<UsageRepository> OpenReadOnlyAsync(
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        string fullPath = Path.GetFullPath(databasePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The usage database does not exist.", fullPath);
        }

        var repository = new UsageRepository(fullPath, SqliteOpenMode.ReadOnly);
        await repository.EnsureReadOnlySchemaAsync(cancellationToken).ConfigureAwait(false);
        return repository;
    }

    public async Task<UsageIngestResult> IngestAsync(
        IEnumerable<UsageEvent> events,
        CancellationToken cancellationToken = default)
    {
        EnsureWritable();
        ArgumentNullException.ThrowIfNull(events);
        UsageEvent[] batch = events.ToArray();
        if (batch.Any(usageEvent => usageEvent is null))
        {
            throw new ArgumentException("Usage event batches cannot contain null entries.", nameof(events));
        }

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using SqliteTransaction transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);

        UsageEvent[] inserted = await WriteEventsAsync(
                connection,
                transaction,
                batch,
                EventWriteKind.Insert,
                cancellationToken)
            .ConfigureAwait(false);
        foreach (DailyUsageRollup delta in UsageRollupAggregator.Aggregate(inserted))
        {
            await ApplyRollupDeltaAsync(connection, transaction, delta, cancellationToken)
                .ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new UsageIngestResult(inserted.Length, batch.Length - inserted.Length);
    }

    public Task<UsageIngestResult> UpsertAgentEventsAsync(
        AgentId agentId,
        IEnumerable<UsageEvent> events,
        CancellationToken cancellationToken = default) =>
        UpsertAgentEventsAsync(agentId, events, [], cancellationToken);

    public async Task<UsageIngestResult> UpsertAgentEventsAsync(
        AgentId agentId,
        IEnumerable<UsageEvent> events,
        IReadOnlyList<UsageEventKey> supersededEventKeys,
        CancellationToken cancellationToken = default)
    {
        UsageEvent[] batch = ValidateAgentBatch(agentId, events, "Upsert");
        if (batch.Length == 0)
        {
            return new UsageIngestResult(0, 0);
        }

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using SqliteTransaction transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
        UsageIngestResult result = await UpsertAgentEventsOnAsync(connection, transaction, agentId, batch,
            supersededEventKeys ?? [], cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Upserts a source's whole batch unless it equals the batch this agent last stored. Only
    /// this write and retention change these rows; retention tombstones the rows it removes, so
    /// replaying an equal batch after it writes nothing either. The fingerprint commits with the rows.
    /// </summary>
    internal async Task UpsertAgentSnapshotAsync(
        AgentId agentId,
        IEnumerable<UsageEvent> events,
        IReadOnlyList<UsageEventKey> supersededEventKeys,
        UsageSourceProgress? progress, CancellationToken cancellationToken)
    {
        UsageEvent[] batch = ValidateAgentBatch(agentId, events, "Upsert");
        if (batch.Length == 0 && progress is null) return;
        string cursorId = "snapshot/" + agentId.Value;
        string? fingerprint = batch.Length == 0 ? null : SnapshotFingerprint(batch, supersededEventKeys);
        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (fingerprint is not null
            && await ReadCursorOnAsync(connection, transaction, cursorId, cancellationToken).ConfigureAwait(false) != fingerprint)
        {
            await UpsertAgentEventsOnAsync(connection, transaction, agentId, batch, supersededEventKeys,
                cancellationToken).ConfigureAwait(false);
            await WriteCursorOnAsync(connection, transaction, cursorId, fingerprint, cancellationToken).ConfigureAwait(false);
        }
        if (progress is not null)
            await WriteSourceProgressOnAsync(connection, transaction, progress, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string SnapshotFingerprint(UsageEvent[] batch, IReadOnlyList<UsageEventKey> supersededEventKeys)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var text = new StringBuilder("snapshot-batch/v1\n");
        text.Append(CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture)).Append('\n');
        foreach (UsageEventKey key in supersededEventKeys)
            Append("$retire", key.Value);
        foreach (UsageEvent row in batch)
        {
            VisitUsageEventValues(row, UsageRollupAggregator.CivilDate(row), Append);
            text.Append('\n');
            if (text.Length > 64 * 1024) Flush();
        }
        Flush();
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();

        void Append(string name, object value)
        {
            string encoded = value switch
            {
                DBNull => "null",
                bool flag => flag ? "true" : "false",
                string s => "s" + s.Length.ToString(CultureInfo.InvariantCulture) + ":" + s,
                IFormattable formattable => value.GetType().Name + ":" + formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => throw new InvalidOperationException("An event column has no stable text form."),
            };
            text.Append(name).Append('=').Append(encoded).Append('\0');
        }

        void Flush()
        {
            hash.AppendData(Encoding.UTF8.GetBytes(text.ToString()));
            text.Clear();
        }
    }

    /// <summary>
    /// Upserts one agent's events and rebuilds the rollups of the dates the write changed. A
    /// rebuild cannot restore retained history, so a changed date whose rollups count more events
    /// than existed before this write fails the transaction before commit.
    /// </summary>
    private static async Task<UsageIngestResult> UpsertAgentEventsOnAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        AgentId agentId,
        UsageEvent[] batch,
        IReadOnlyList<UsageEventKey> supersededEventKeys,
        CancellationToken cancellationToken)
    {
        if (supersededEventKeys.Any(key => batch.Any(row => row.EventKey == key)))
            throw new ArgumentException("An admitted event cannot supersede itself.", nameof(supersededEventKeys));
        Dictionary<string, RollupGroup> currentGroups = await LoadExistingEventGroupsAsync(
                connection, transaction, agentId, batch, cancellationToken)
            .ConfigureAwait(false);
        // Rows each changed rollup group held before this write, minus the rows it holds after it.
        var removedRows = new Dictionary<RollupGroup, int>();
        var supersededKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (UsageEventKey key in supersededEventKeys)
        {
            if (supersededKeys.Contains(key.Value)) continue;
            await using SqliteCommand retire = connection.CreateCommand();
            retire.Transaction = transaction;
            retire.CommandText = """
                SELECT civil_date, grouping_time_zone_id, COALESCE(model_provider_id, ''), model_id
                FROM usage_event WHERE event_key = $key AND agent_id = $agent AND source_instance_id IS NULL;
                """;
            retire.Parameters.AddWithValue("$key", key.Value);
            retire.Parameters.AddWithValue("$agent", agentId.Value);
            await using SqliteDataReader reader = await retire.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                supersededKeys.Add(key.Value);
                AddRows(removedRows, ReadRollupGroup(reader), 1);
            }
        }
        foreach (string key in supersededKeys)
        {
            await using SqliteCommand retire = connection.CreateCommand();
            retire.Transaction = transaction;
            retire.CommandText = """
                INSERT OR IGNORE INTO usage_event_tombstone(event_key, retired_at_utc)
                VALUES ($key, $now);
                DELETE FROM usage_event WHERE event_key = $key AND agent_id = $agent AND source_instance_id IS NULL;
                """;
            retire.Parameters.AddWithValue("$key", key);
            retire.Parameters.AddWithValue("$agent", agentId.Value);
            retire.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await retire.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        UsageEvent[] written = await WriteEventsAsync(
                connection,
                transaction,
                batch,
                EventWriteKind.Upsert,
                cancellationToken)
            .ConfigureAwait(false);
        foreach (UsageEvent row in written)
        {
            var group = new RollupGroup(FormatDate(UsageRollupAggregator.CivilDate(row)), row.GroupingTimeZoneId,
                row.ModelProviderId?.Value ?? string.Empty, row.ModelId.Value);
            if (currentGroups.TryGetValue(row.EventKey.Value, out RollupGroup before))
                AddRows(removedRows, before, 1);
            AddRows(removedRows, group, -1);
            currentGroups[row.EventKey.Value] = group;
        }

        if (removedRows.Count > 0)
        {
            string[] dates = removedRows.Keys.Select(group => group.Date).Distinct(StringComparer.Ordinal).ToArray();
            await VerifyChangedRollupsCanRebuildAsync(connection, transaction, agentId, dates, removedRows,
                cancellationToken).ConfigureAwait(false);
            await RebuildAgentRollupsForDatesAsync(
                    connection,
                    transaction,
                    agentId,
                    dates.Select(date => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)).ToArray(),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        return new UsageIngestResult(written.Length, batch.Length - written.Length);
    }

    private readonly record struct RollupGroup(string Date, string TimeZone, string Provider, string Model);

    private static RollupGroup ReadRollupGroup(SqliteDataReader reader) =>
        new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));

    private static void AddRows(Dictionary<RollupGroup, int> rows, RollupGroup group, int count) =>
        rows[group] = rows.GetValueOrDefault(group) + count;

    private static async Task<Dictionary<string, RollupGroup>> LoadExistingEventGroupsAsync(
        SqliteConnection connection, SqliteTransaction transaction, AgentId agentId,
        UsageEvent[] batch, CancellationToken cancellationToken)
    {
        var groups = new Dictionary<string, RollupGroup>(StringComparer.Ordinal);
        await ForEachKeyChunkAsync(
            batch.Select(row => row.EventKey.Value).Distinct(StringComparer.Ordinal).ToArray(),
            async command =>
            {
                command.Parameters.AddWithValue("$agent", agentId.Value);
                await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    groups[reader.GetString(4)] = ReadRollupGroup(reader);
            },
            connection,
            transaction,
            """
            SELECT civil_date, grouping_time_zone_id, COALESCE(model_provider_id, ''), model_id, event_key
            FROM usage_event WHERE +agent_id = $agent AND event_key IN ({0});
            """,
            cancellationToken).ConfigureAwait(false);
        return groups;
    }

    /// <summary>
    /// Fails when a rollup on a changed date counts more events than its group held before the
    /// write: that difference is retained history a rebuild would lose.
    /// </summary>
    private static async Task VerifyChangedRollupsCanRebuildAsync(SqliteConnection connection,
        SqliteTransaction transaction, AgentId agentId, string[] dates,
        Dictionary<RollupGroup, int> removedRows, CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        string[] names = dates.Select((_, index) => "$date" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
        command.CommandText = $"""
            SELECT r.civil_date, r.grouping_time_zone_id, r.model_provider_id, r.model_id, r.event_count,
                (SELECT COUNT(*) FROM usage_event e
                 WHERE e.agent_id = r.agent_id AND e.civil_date = r.civil_date
                   AND e.grouping_time_zone_id = r.grouping_time_zone_id
                   AND COALESCE(e.model_provider_id, '') = r.model_provider_id
                   AND +e.model_id = r.model_id)
            FROM daily_usage_rollup r
            WHERE r.agent_id = $agent AND r.civil_date IN ({string.Join(", ", names)});
            """;
        command.Parameters.AddWithValue("$agent", agentId.Value);
        for (int index = 0; index < dates.Length; index++)
            command.Parameters.AddWithValue(names[index], dates[index]);
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            long rowsBefore = reader.GetInt64(5) + removedRows.GetValueOrDefault(ReadRollupGroup(reader));
            if (reader.GetInt64(4) > rowsBefore)
                throw new InvalidDataException("Retained aggregate history cannot be replaced without its underlying records.");
        }
    }

    public async Task<IReadOnlyList<DailyUsageRollup>> QueryDailyRollupsAsync(
        DateOnly fromInclusive,
        DateOnly toInclusive,
        CancellationToken cancellationToken = default)
        => await QueryDailyRollupsCoreAsync(
            fromInclusive,
            toInclusive,
            agentId: null,
            cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<DailyUsageRollup>> QueryDailyRollupsByAgentAsync(
        DateOnly fromInclusive,
        DateOnly toInclusive,
        AgentId agentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(agentId);
        return await QueryDailyRollupsCoreAsync(
            fromInclusive,
            toInclusive,
            agentId,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<UsageEvent>> QueryUsageEventsAsync(
        DateTimeOffset fromInclusiveUtc,
        DateTimeOffset toExclusiveUtc,
        AgentId? agentId = null,
        bool includeOverlappingIntervals = false,
        CancellationToken cancellationToken = default)
    {
        UtcTimestamp.Require(fromInclusiveUtc, nameof(fromInclusiveUtc));
        UtcTimestamp.Require(toExclusiveUtc, nameof(toExclusiveUtc));
        if (toExclusiveUtc <= fromInclusiveUtc)
        {
            throw new ArgumentOutOfRangeException(
                nameof(toExclusiveUtc),
                "The exclusive end of an event range must follow its start.");
        }

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        return await QueryUsageEventsOnAsync(
            connection,
            transaction: null,
            fromInclusiveUtc,
            toExclusiveUtc,
            agentId,
            includeOverlappingIntervals,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> SumTokensAsync(
        DateTimeOffset fromInclusiveUtc,
        DateTimeOffset toExclusiveUtc,
        AgentId agentId,
        CancellationToken cancellationToken = default) =>
        (await SumTokensAsync([fromInclusiveUtc], toExclusiveUtc, agentId, cancellationToken)
            .ConfigureAwait(false))[0];

    /// <summary>
    /// Token totals one agent recorded from each start until <paramref name="toExclusiveUtc"/>,
    /// read in one pass over the widest range.
    /// </summary>
    public async Task<long[]> SumTokensAsync(
        IReadOnlyList<DateTimeOffset> fromInclusiveUtc,
        DateTimeOffset toExclusiveUtc,
        AgentId agentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(agentId);
        ArgumentNullException.ThrowIfNull(fromInclusiveUtc);
        UtcTimestamp.Require(toExclusiveUtc, nameof(toExclusiveUtc));
        foreach (DateTimeOffset from in fromInclusiveUtc)
        {
            UtcTimestamp.Require(from, nameof(fromInclusiveUtc));
            if (toExclusiveUtc <= from)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(toExclusiveUtc),
                    "The exclusive end of an event range must follow its start.");
            }
        }

        if (fromInclusiveUtc.Count == 0)
        {
            return [];
        }

        string[] columns = ["input_tokens", "output_tokens", "reasoning_tokens", "cache_read_tokens", "cache_write_tokens"];
        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        var sums = new List<string>();
        for (int window = 0; window < fromInclusiveUtc.Count; window++)
        {
            string from = "$from" + window.ToString(CultureInfo.InvariantCulture);
            // Sum columns separately so SQLite cannot promote a per-event integer overflow
            // to a floating-point value. The final addition is also checked.
            sums.AddRange(columns.Select(column => $"""
                COALESCE(SUM(CASE WHEN occurred_at_utc >= {from}
                    AND (time_precision = 1 OR (time_precision = 2 AND interval_started_at_utc >= {from}))
                    THEN {column} END), 0)
                """));
            command.Parameters.AddWithValue(
                from, fromInclusiveUtc[window].ToString("O", CultureInfo.InvariantCulture));
        }

        command.CommandText = $"""
            SELECT {string.Join(",\n", sums)}
            FROM usage_event
            WHERE agent_id = $agentId
              AND occurred_at_utc >= $earliest AND occurred_at_utc < $to
              AND record_kind NOT IN (3, 4);
            """;
        command.Parameters.AddWithValue("$agentId", agentId.Value);
        command.Parameters.AddWithValue(
            "$earliest", fromInclusiveUtc.Min().ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$to", toExclusiveUtc.ToString("O", CultureInfo.InvariantCulture));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var totals = new long[fromInclusiveUtc.Count];
        for (int window = 0; window < totals.Length; window++)
            for (int column = 0; column < columns.Length; column++)
                totals[window] = checked(totals[window] + reader.GetInt64(window * columns.Length + column));
        return totals;
    }

    public async Task<bool> HasUsageForAgentAsync(
        AgentId agentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(agentId);
        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT EXISTS(SELECT 1 FROM daily_usage_rollup WHERE agent_id = $agentId LIMIT 1);";
        command.Parameters.AddWithValue("$agentId", agentId.Value);
        object? result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result, CultureInfo.InvariantCulture) == 1;
    }

    private async Task<IReadOnlyList<DailyUsageRollup>> QueryDailyRollupsCoreAsync(
        DateOnly fromInclusive,
        DateOnly toInclusive,
        AgentId? agentId,
        CancellationToken cancellationToken)
    {
        if (toInclusive < fromInclusive)
        {
            throw new ArgumentOutOfRangeException(
                nameof(toInclusive),
                "The end date cannot precede the start date.");
        }

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        return await QueryDailyRollupsOnAsync(
            connection, transaction: null, fromInclusive, toInclusive, agentId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> ApplyRetentionAsync(
        DateTimeOffset nowUtc,
        int retentionDays = 400,
        int batchSize = 500,
        CancellationToken cancellationToken = default)
    {
        EnsureWritable();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retentionDays, 0);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(batchSize, 10_000);
        UtcTimestamp.Require(nowUtc, nameof(nowUtc));

        string cutoff = nowUtc.AddDays(-retentionDays)
            .ToString("O", CultureInfo.InvariantCulture);
        string retiredAt = nowUtc.ToString("O", CultureInfo.InvariantCulture);
        int totalDeleted = 0;
        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using SqliteTransaction transaction =
                (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
                    .ConfigureAwait(false);
            await using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                """
                INSERT OR IGNORE INTO usage_event_tombstone(event_key, retired_at_utc)
                SELECT event_key, $retiredAt
                FROM usage_event
                WHERE occurred_at_utc < $cutoff
                ORDER BY occurred_at_utc, event_key
                LIMIT $batchSize;
                """;
            command.Parameters.AddWithValue("$cutoff", cutoff);
            command.Parameters.AddWithValue("$retiredAt", retiredAt);
            command.Parameters.AddWithValue("$batchSize", batchSize);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            command.CommandText =
                """
                DELETE FROM usage_event
                WHERE event_key IN (
                    SELECT event_key
                    FROM usage_event
                    WHERE occurred_at_utc < $cutoff
                    ORDER BY occurred_at_utc, event_key
                    LIMIT $batchSize
                );
                """;
            int deleted = await command.ExecuteNonQueryAsync(cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            totalDeleted = checked(totalDeleted + deleted);
            if (deleted < batchSize)
            {
                return totalDeleted;
            }
        }
    }

    public async Task<int> ApplyRetentionIfDueAsync(
        DateTimeOffset nowUtc,
        TimeSpan minInterval,
        int retentionDays = 400,
        int batchSize = 500,
        CancellationToken cancellationToken = default)
    {
        EnsureWritable();
        ArgumentOutOfRangeException.ThrowIfLessThan(minInterval, TimeSpan.Zero);
        UtcTimestamp.Require(nowUtc, nameof(nowUtc));

        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        DateTimeOffset? lastApplied = await ReadRetentionCursorAsync(
                connection,
                cancellationToken)
            .ConfigureAwait(false);
        if (lastApplied is not null && nowUtc - lastApplied.Value < minInterval)
        {
            return -1;
        }

        int deleted = await ApplyRetentionAsync(
                nowUtc,
                retentionDays,
                batchSize,
                cancellationToken)
            .ConfigureAwait(false);
        await WriteRetentionCursorAsync(connection, nowUtc, cancellationToken)
            .ConfigureAwait(false);
        return deleted;
    }

    public async Task DeleteAllUsageDataAsync(
        CancellationToken cancellationToken = default)
    {
        EnsureWritable();
        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using SqliteTransaction transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
        await ExecuteAsync(
            connection,
            transaction,
            """
            DELETE FROM usage_event;
            DELETE FROM usage_event_tombstone;
            DELETE FROM daily_usage_rollup;
            DELETE FROM source_cursor;
            DELETE FROM pricing_catalog;
            DELETE FROM account_usage_daily;
            DELETE FROM usage_collection_state;
            """,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureMigratedAsync(CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using SqliteTransaction transaction =
            (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);

        await ExecuteAsync(
            connection,
            transaction,
            """
            CREATE TABLE IF NOT EXISTS schema_migration (
                version INTEGER NOT NULL PRIMARY KEY,
                applied_at_utc TEXT NOT NULL
            );
            """,
            cancellationToken).ConfigureAwait(false);

        int currentVersion = await ReadSchemaVersionAsync(
            connection,
            transaction,
            cancellationToken).ConfigureAwait(false);
        if (currentVersion > CurrentSchemaVersion)
        {
            throw new UsageSchemaTooNewException(currentVersion, CurrentSchemaVersion);
        }

        // v0.0.1-preview.6 is the oldest release that can upgrade, and it already wrote this
        // schema. An older store is left unchanged.
        if (currentVersion > 0 && currentVersion < CurrentSchemaVersion)
        {
            throw new UsageSchemaTooOldException(currentVersion, CurrentSchemaVersion);
        }

        if (currentVersion == 0)
        {
            await CreateSchemaAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureReadOnlySchemaAsync(CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migration;";
        object? result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        int currentVersion = Convert.ToInt32(result, CultureInfo.InvariantCulture);
        if (currentVersion > CurrentSchemaVersion)
        {
            throw new UsageSchemaTooNewException(currentVersion, CurrentSchemaVersion);
        }

        if (currentVersion < CurrentSchemaVersion)
        {
            throw new UsageSchemaTooOldException(currentVersion, CurrentSchemaVersion);
        }
    }

    private void EnsureWritable()
    {
        if (_isReadOnly)
        {
            throw new InvalidOperationException("The usage repository is read-only.");
        }
    }

    private UsageEvent[] ValidateAgentBatch(
        AgentId agentId,
        IEnumerable<UsageEvent> events,
        string operation)
    {
        EnsureWritable();
        return ValidateAgentBatchContent(agentId, events, operation);
    }

    private static UsageEvent[] ValidateAgentBatchContent(
        AgentId agentId, IEnumerable<UsageEvent> events, string operation)
    {
        ArgumentNullException.ThrowIfNull(agentId);
        ArgumentNullException.ThrowIfNull(events);
        UsageEvent[] batch = events.ToArray();
        if (batch.Any(usageEvent => usageEvent is null || usageEvent.AgentId != agentId))
        {
            throw new ArgumentException(
                $"{operation} batches must contain only the selected agent.",
                nameof(events));
        }

        return batch;
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            connection.CreateFunction("tokenusage_writer_schema", () => CurrentSchemaVersion);
            await ExecuteAsync(connection, null, "PRAGMA busy_timeout = 5000;", cancellationToken)
                .ConfigureAwait(false);
            if (_isReadOnly)
            {
                await ExecuteAsync(connection, null, "PRAGMA query_only = ON;", cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await ExecuteAsync(connection, null, "PRAGMA foreign_keys = ON;", cancellationToken)
                    .ConfigureAwait(false);
                await ExecuteAsync(connection, null, "PRAGMA journal_mode = WAL;", cancellationToken)
                    .ConfigureAwait(false);
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Creates the schema v0.0.1-preview.6 shipped. Columns keep the order that the earlier
    /// migrations gave them, so new and upgraded stores match.
    /// </summary>
    private static async Task CreateSchemaAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            connection,
            transaction,
            $"""
            CREATE TABLE usage_event (
                event_key TEXT NOT NULL PRIMARY KEY,
                agent_id TEXT NOT NULL,
                model_provider_id TEXT NULL,
                model_id TEXT NOT NULL,
                occurred_at_utc TEXT NOT NULL,
                grouping_time_zone_id TEXT NOT NULL,
                civil_date TEXT NOT NULL,
                input_tokens INTEGER NOT NULL CHECK(input_tokens >= 0),
                output_tokens INTEGER NOT NULL CHECK(output_tokens >= 0),
                reasoning_tokens INTEGER NOT NULL CHECK(reasoning_tokens >= 0),
                cache_read_tokens INTEGER NOT NULL CHECK(cache_read_tokens >= 0),
                cache_write_tokens INTEGER NOT NULL CHECK(cache_write_tokens >= 0),
                cost_kind INTEGER NOT NULL,
                reported_cost_micros INTEGER NULL CHECK(reported_cost_micros >= 0),
                estimated_cost_micros INTEGER NULL CHECK(estimated_cost_micros >= 0),
                catalog_version TEXT NULL,
                exact_price_match TEXT NULL,
                parser_version TEXT NOT NULL,
                coverage_kind INTEGER NOT NULL,
                time_precision INTEGER NOT NULL DEFAULT 0 CHECK(time_precision BETWEEN 0 AND 3),
                interval_started_at_utc TEXT NULL,
                observed_model_id TEXT NULL,
                reasoning_effort TEXT NULL,
                service_tier TEXT NULL,
                source_instance_id TEXT
                    CHECK(source_instance_id IS NULL OR (length(source_instance_id) = 64 AND source_instance_id NOT GLOB '*[^0-9a-f]*')),
                record_kind INTEGER NOT NULL DEFAULT 0
                    CHECK(typeof(record_kind) = 'integer' AND record_kind BETWEEN 0 AND 4),
                representation_revision INTEGER
                    CHECK(representation_revision IS NULL OR (typeof(representation_revision) = 'integer' AND representation_revision > 0)),
                input_availability INTEGER NOT NULL DEFAULT 0
                    CHECK(typeof(input_availability) = 'integer' AND input_availability BETWEEN 0 AND 2),
                output_availability INTEGER NOT NULL DEFAULT 0
                    CHECK(typeof(output_availability) = 'integer' AND output_availability BETWEEN 0 AND 2),
                reasoning_availability INTEGER NOT NULL DEFAULT 0
                    CHECK(typeof(reasoning_availability) = 'integer' AND reasoning_availability BETWEEN 0 AND 2),
                cache_read_availability INTEGER NOT NULL DEFAULT 0
                    CHECK(typeof(cache_read_availability) = 'integer' AND cache_read_availability BETWEEN 0 AND 2),
                cache_write_availability INTEGER NOT NULL DEFAULT 0
                    CHECK(typeof(cache_write_availability) = 'integer' AND cache_write_availability BETWEEN 0 AND 2),
                CHECK (
                    (cost_kind = 0 AND reported_cost_micros IS NOT NULL AND estimated_cost_micros IS NULL)
                    OR (cost_kind = 1 AND reported_cost_micros IS NULL AND estimated_cost_micros IS NOT NULL)
                    OR (cost_kind = 2 AND reported_cost_micros IS NULL AND estimated_cost_micros IS NULL)
                )
            );
            CREATE INDEX ix_usage_event_civil_date
                ON usage_event(civil_date);
            CREATE INDEX ix_usage_event_agent_civil_date
                ON usage_event(agent_id, civil_date);
            CREATE INDEX ix_usage_event_occurred_at_utc
                ON usage_event(occurred_at_utc);
            CREATE INDEX ix_usage_event_model_time ON usage_event(agent_id, model_id, occurred_at_utc);
            CREATE INDEX ix_usage_event_source_civil_date
                ON usage_event(agent_id, source_instance_id, civil_date);

            CREATE TABLE usage_event_tombstone (
                event_key TEXT NOT NULL PRIMARY KEY,
                retired_at_utc TEXT NOT NULL
            );

            CREATE TABLE daily_usage_rollup (
                civil_date TEXT NOT NULL,
                grouping_time_zone_id TEXT NOT NULL,
                agent_id TEXT NOT NULL,
                model_provider_id TEXT NOT NULL,
                model_id TEXT NOT NULL,
                input_tokens INTEGER NOT NULL CHECK(input_tokens >= 0),
                output_tokens INTEGER NOT NULL CHECK(output_tokens >= 0),
                reasoning_tokens INTEGER NOT NULL CHECK(reasoning_tokens >= 0),
                cache_read_tokens INTEGER NOT NULL CHECK(cache_read_tokens >= 0),
                cache_write_tokens INTEGER NOT NULL CHECK(cache_write_tokens >= 0),
                reported_cost_micros INTEGER NULL CHECK(reported_cost_micros >= 0),
                estimated_cost_micros INTEGER NULL CHECK(estimated_cost_micros >= 0),
                unpriced_tokens INTEGER NOT NULL CHECK(unpriced_tokens >= 0),
                unavailable_cost_event_count INTEGER NOT NULL CHECK(unavailable_cost_event_count >= 0),
                event_count INTEGER NOT NULL CHECK(event_count > 0),
                coverage_kind INTEGER NOT NULL,
                PRIMARY KEY(civil_date, grouping_time_zone_id, agent_id, model_provider_id, model_id)
            );
            CREATE INDEX ix_daily_usage_rollup_agent_civil_date
                ON daily_usage_rollup(agent_id, civil_date);

            CREATE TABLE source_cursor (
                source_id TEXT NOT NULL PRIMARY KEY,
                cursor_value TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL
            );

            CREATE TABLE pricing_catalog (
                catalog_key TEXT NOT NULL PRIMARY KEY,
                catalog_version TEXT NOT NULL,
                model_provider_id TEXT NOT NULL,
                model_id TEXT NOT NULL,
                exact_price_match TEXT NOT NULL
            );

            CREATE TABLE account_usage_daily (
                agent_id TEXT NOT NULL, provider_date TEXT NOT NULL,
                tokens INTEGER NOT NULL CHECK(tokens >= 0), observed_at_utc TEXT NOT NULL,
                PRIMARY KEY(agent_id, provider_date));
            CREATE TABLE usage_collection_state (
                agent_id TEXT PRIMARY KEY, attempted_at_utc TEXT NOT NULL, status INTEGER NOT NULL, issue INTEGER NOT NULL,
                last_successful_at_utc TEXT NULL);

            CREATE TABLE usage_data_revision (
                singleton INTEGER NOT NULL PRIMARY KEY CHECK(singleton = 1),
                database_id TEXT NOT NULL CHECK(length(database_id) = 32),
                sequence INTEGER NOT NULL CHECK(typeof(sequence) = 'integer' AND sequence >= 0));
            INSERT INTO usage_data_revision VALUES (1, lower(hex(randomblob(16))), 0);
            INSERT INTO schema_migration(version, applied_at_utc)
                VALUES ({CurrentSchemaVersion}, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
            """,
            cancellationToken).ConfigureAwait(false);
        await CreateWriterGuardsAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> ReadSchemaVersionAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migration;";
        object? result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private static Task RebuildAgentRollupsInRangeAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        AgentId agentId,
        DateOnly fromInclusive,
        DateOnly toInclusive,
        CancellationToken cancellationToken) =>
        RebuildAgentRollupsCoreAsync(
            connection,
            transaction,
            agentId,
            "civil_date BETWEEN $from AND $to",
            [
                ("$from", FormatDate(fromInclusive)),
                ("$to", FormatDate(toInclusive)),
            ],
            cancellationToken);

    private static Task RebuildAgentRollupsForDatesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        AgentId agentId,
        DateOnly[] dates,
        CancellationToken cancellationToken)
    {
        if (dates.Length == 0)
        {
            return Task.CompletedTask;
        }

        string[] placeholders = dates
            .Select((_, index) => "$date" + index.ToString(CultureInfo.InvariantCulture))
            .ToArray();
        (string Name, string Value)[] parameters = dates
            .Select((date, index) => (placeholders[index], FormatDate(date)))
            .ToArray();
        return RebuildAgentRollupsCoreAsync(
            connection,
            transaction,
            agentId,
            "civil_date IN (" + string.Join(", ", placeholders) + ")",
            parameters,
            cancellationToken);
    }

    private static async Task<DateOnly[]> LoadExistingEventDatesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        AgentId agentId,
        UsageEvent[] batch,
        CancellationToken cancellationToken)
    {
        var dates = new HashSet<DateOnly>();
        string[] eventKeys = batch
            .Select(usageEvent => usageEvent.EventKey.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        foreach (string[] chunk in eventKeys.Chunk(500))
        {
            await using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            string[] placeholders = chunk
                .Select((_, index) => "$key" + index.ToString(CultureInfo.InvariantCulture))
                .ToArray();
            command.CommandText =
                $"SELECT DISTINCT civil_date FROM usage_event "
                // The unary plus keeps SQLite on the event key; its agent index reads the whole history per chunk.
                + $"WHERE +agent_id = $agentId AND event_key IN ({string.Join(", ", placeholders)});";
            command.Parameters.AddWithValue("$agentId", agentId.Value);
            for (int index = 0; index < chunk.Length; index++)
            {
                command.Parameters.AddWithValue(placeholders[index], chunk[index]);
            }

            await using SqliteDataReader reader =
                await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                dates.Add(DateOnly.ParseExact(
                    reader.GetString(0),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture));
            }
        }

        return dates.ToArray();
    }

    private static async Task RebuildAgentRollupsCoreAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        AgentId agentId,
        string datePredicate,
        (string Name, string Value)[] extraParameters,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"""
            DELETE FROM daily_usage_rollup
            WHERE agent_id = $agentId AND {datePredicate};
            INSERT INTO daily_usage_rollup (
                civil_date, grouping_time_zone_id, agent_id, model_provider_id, model_id,
                input_tokens, output_tokens, reasoning_tokens, cache_read_tokens,
                cache_write_tokens, reported_cost_micros, estimated_cost_micros,
                unpriced_tokens, unavailable_cost_event_count, event_count, coverage_kind)
            SELECT
                civil_date,
                grouping_time_zone_id,
                agent_id,
                COALESCE(model_provider_id, ''),
                model_id,
                SUM(input_tokens),
                SUM(output_tokens),
                SUM(reasoning_tokens),
                SUM(cache_read_tokens),
                SUM(cache_write_tokens),
                CASE WHEN SUM(CASE WHEN cost_kind = 0 THEN 1 ELSE 0 END) > 0
                     THEN SUM(CASE WHEN cost_kind = 0 THEN reported_cost_micros ELSE 0 END)
                     ELSE NULL END,
                CASE WHEN SUM(CASE WHEN cost_kind = 1 THEN 1 ELSE 0 END) > 0
                     THEN SUM(CASE WHEN cost_kind = 1 THEN estimated_cost_micros ELSE 0 END)
                     ELSE NULL END,
                SUM(CASE WHEN cost_kind = 2
                         THEN input_tokens + output_tokens + reasoning_tokens
                              + cache_read_tokens + cache_write_tokens
                         ELSE 0 END),
                SUM(CASE WHEN cost_kind = 2 THEN 1 ELSE 0 END),
                COUNT(*),
                MAX(coverage_kind)
            FROM usage_event
            WHERE agent_id = $agentId AND {datePredicate}
            GROUP BY civil_date, grouping_time_zone_id, agent_id,
                     COALESCE(model_provider_id, ''), model_id;
            """;
        command.Parameters.AddWithValue("$agentId", agentId.Value);
        foreach ((string name, string value) in extraParameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private enum EventWriteKind
    {
        Insert,
        Upsert,
    }

    private const string InsertEventSql =
        """
        INSERT INTO usage_event (
            event_key, agent_id, model_provider_id, model_id, occurred_at_utc,
            grouping_time_zone_id, civil_date, input_tokens, output_tokens,
            reasoning_tokens, cache_read_tokens, cache_write_tokens, cost_kind,
            reported_cost_micros, estimated_cost_micros, catalog_version,
            exact_price_match, parser_version, coverage_kind, time_precision, interval_started_at_utc, observed_model_id, reasoning_effort, service_tier, source_instance_id, record_kind, representation_revision, input_availability, output_availability, reasoning_availability, cache_read_availability, cache_write_availability)
        VALUES (
            $eventKey, $agentId, $modelProviderId, $modelId, $occurredAt,
            $timeZone, $civilDate, $input, $output, $reasoning, $cacheRead,
            $cacheWrite, $costKind, $reported, $estimated, $catalogVersion,
            $priceMatch, $parserVersion, $coverage, $precision, $intervalStart, $observedModel, $effort, $tier, $sourceInstance, $recordKind, $representationRevision, $inputAvailability, $outputAvailability, $reasoningAvailability, $cacheReadAvailability, $cacheWriteAvailability)
        ON CONFLICT(event_key) DO NOTHING;
        """;

    private const string UpsertEventSql =
        """
        INSERT INTO usage_event (
            event_key, agent_id, model_provider_id, model_id, occurred_at_utc,
            grouping_time_zone_id, civil_date, input_tokens, output_tokens,
            reasoning_tokens, cache_read_tokens, cache_write_tokens, cost_kind,
            reported_cost_micros, estimated_cost_micros, catalog_version,
            exact_price_match, parser_version, coverage_kind, time_precision, interval_started_at_utc, observed_model_id, reasoning_effort, service_tier, source_instance_id, record_kind, representation_revision, input_availability, output_availability, reasoning_availability, cache_read_availability, cache_write_availability)
        VALUES (
            $eventKey, $agentId, $modelProviderId, $modelId, $occurredAt,
            $timeZone, $civilDate, $input, $output, $reasoning, $cacheRead,
            $cacheWrite, $costKind, $reported, $estimated, $catalogVersion,
            $priceMatch, $parserVersion, $coverage, $precision, $intervalStart, $observedModel, $effort, $tier, $sourceInstance, $recordKind, $representationRevision, $inputAvailability, $outputAvailability, $reasoningAvailability, $cacheReadAvailability, $cacheWriteAvailability)
        ON CONFLICT(event_key) DO UPDATE SET
            agent_id = excluded.agent_id,
            model_provider_id = excluded.model_provider_id,
            model_id = excluded.model_id,
            occurred_at_utc = excluded.occurred_at_utc,
            grouping_time_zone_id = excluded.grouping_time_zone_id,
            civil_date = excluded.civil_date,
            input_tokens = excluded.input_tokens,
            output_tokens = excluded.output_tokens,
            reasoning_tokens = excluded.reasoning_tokens,
            cache_read_tokens = excluded.cache_read_tokens,
            cache_write_tokens = excluded.cache_write_tokens,
            cost_kind = excluded.cost_kind,
            reported_cost_micros = excluded.reported_cost_micros,
            estimated_cost_micros = excluded.estimated_cost_micros,
            catalog_version = excluded.catalog_version,
            exact_price_match = excluded.exact_price_match,
            parser_version = excluded.parser_version,
            coverage_kind = excluded.coverage_kind,
            time_precision = excluded.time_precision,
            interval_started_at_utc = excluded.interval_started_at_utc,
            observed_model_id = excluded.observed_model_id,
            reasoning_effort = excluded.reasoning_effort,
            service_tier = excluded.service_tier,
            source_instance_id = excluded.source_instance_id,
            record_kind = excluded.record_kind,
            representation_revision = excluded.representation_revision,
            input_availability = excluded.input_availability,
            output_availability = excluded.output_availability,
            reasoning_availability = excluded.reasoning_availability,
            cache_read_availability = excluded.cache_read_availability,
            cache_write_availability = excluded.cache_write_availability
        WHERE (agent_id, model_provider_id, model_id, occurred_at_utc, grouping_time_zone_id,
            civil_date, input_tokens, output_tokens, reasoning_tokens, cache_read_tokens,
            cache_write_tokens, cost_kind, reported_cost_micros, estimated_cost_micros,
            catalog_version, exact_price_match, parser_version, coverage_kind, time_precision,
            interval_started_at_utc, observed_model_id, reasoning_effort, service_tier,
            source_instance_id, record_kind, representation_revision, input_availability,
            output_availability, reasoning_availability, cache_read_availability, cache_write_availability)
        IS NOT (excluded.agent_id, excluded.model_provider_id, excluded.model_id,
            excluded.occurred_at_utc, excluded.grouping_time_zone_id, excluded.civil_date,
            excluded.input_tokens, excluded.output_tokens, excluded.reasoning_tokens,
            excluded.cache_read_tokens, excluded.cache_write_tokens, excluded.cost_kind,
            excluded.reported_cost_micros, excluded.estimated_cost_micros, excluded.catalog_version,
            excluded.exact_price_match, excluded.parser_version, excluded.coverage_kind,
            excluded.time_precision, excluded.interval_started_at_utc, excluded.observed_model_id,
            excluded.reasoning_effort, excluded.service_tier, excluded.source_instance_id,
            excluded.record_kind, excluded.representation_revision, excluded.input_availability,
            excluded.output_availability, excluded.reasoning_availability,
            excluded.cache_read_availability, excluded.cache_write_availability);
        """;

    private static async Task<UsageEvent[]> WriteEventsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        UsageEvent[] batch,
        EventWriteKind kind,
        CancellationToken cancellationToken)
    {
        if (batch.Length == 0)
        {
            return [];
        }

        await VerifyEventOwnershipAsync(connection, transaction, batch, cancellationToken).ConfigureAwait(false);

        HashSet<string> tombstoned = await LoadTombstonedKeysAsync(connection, transaction, batch, cancellationToken)
            .ConfigureAwait(false);

        if (kind == EventWriteKind.Insert)
            foreach (var day in batch.Where(row => row.DetailMetadata.SourceInstance is not null
                         && !tombstoned.Contains(row.EventKey.Value))
                         .Select(row => (row.AgentId, Date: UsageRollupAggregator.CivilDate(row))).Distinct())
                await VerifyRetainedRollupsCanRebuildAsync(connection, transaction, day.AgentId,
                    day.Date, day.Date, cancellationToken).ConfigureAwait(false);

        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = kind == EventWriteKind.Insert ? InsertEventSql : UpsertEventSql;

        var written = new List<UsageEvent>(batch.Length);
        foreach (UsageEvent usageEvent in batch)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tombstoned.Contains(usageEvent.EventKey.Value))
            {
                continue;
            }

            DailyUsageRollup rollup = AssertSingleRollup(usageEvent);
            BindUsageEventParameters(command, usageEvent, rollup.Date);
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1)
            {
                written.Add(usageEvent);
            }
        }

        return written.ToArray();
    }

    private static async Task<HashSet<string>> LoadTombstonedKeysAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        UsageEvent[] batch,
        CancellationToken cancellationToken)
    {
        var tombstoned = new HashSet<string>(StringComparer.Ordinal);
        string[] keys = batch
            .Select(usageEvent => usageEvent.EventKey.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        await ForEachKeyChunkAsync(
            keys,
            async command =>
            {
                await using SqliteDataReader reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    tombstoned.Add(reader.GetString(0));
                }
            },
            connection,
            transaction,
            "SELECT event_key FROM usage_event_tombstone WHERE event_key IN ({0});",
            cancellationToken).ConfigureAwait(false);
        return tombstoned;
    }

    private static async Task ForEachKeyChunkAsync(
        string[] keys,
        Func<SqliteCommand, Task> executeChunk,
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sqlFormat,
        CancellationToken cancellationToken)
    {
        for (int offset = 0; offset < keys.Length; offset += SqliteVariableChunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(SqliteVariableChunkSize, keys.Length - offset);
            await using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            var names = new string[count];
            for (int index = 0; index < count; index++)
            {
                names[index] = "$k" + index.ToString(CultureInfo.InvariantCulture);
                command.Parameters.AddWithValue(names[index], keys[offset + index]);
            }

            command.CommandText = string.Format(
                CultureInfo.InvariantCulture,
                sqlFormat,
                string.Join(",", names));
            await executeChunk(command).ConfigureAwait(false);
        }
    }

    private static void BindUsageEventParameters(
        SqliteCommand command,
        UsageEvent usageEvent,
        DateOnly civilDate)
    {
        if (command.Parameters.Count == 0)
            VisitUsageEventValues(usageEvent, civilDate, (name, value) => command.Parameters.AddWithValue(name, value));
        else
            VisitUsageEventValues(usageEvent, civilDate, (name, value) => command.Parameters[name].Value = value);
    }

    /// <summary>Every column value an event row stores, under its parameter name.</summary>
    private static void VisitUsageEventValues(
        UsageEvent usageEvent,
        DateOnly civilDate,
        Action<string, object> visit)
    {
        visit("$eventKey", usageEvent.EventKey.Value);
        visit("$agentId", usageEvent.AgentId.Value);
        visit("$modelProviderId", (object?)usageEvent.ModelProviderId?.Value ?? DBNull.Value);
        visit("$modelId", usageEvent.ModelId.Value);
        visit("$occurredAt", usageEvent.OccurredAtUtc.ToString("O", CultureInfo.InvariantCulture));
        visit("$timeZone", usageEvent.GroupingTimeZoneId);
        visit("$civilDate", FormatDate(civilDate));
        visit("$input", usageEvent.Tokens.Input);
        visit("$output", usageEvent.Tokens.Output);
        visit("$reasoning", usageEvent.Tokens.Reasoning);
        visit("$cacheRead", usageEvent.Tokens.CacheRead);
        visit("$cacheWrite", usageEvent.Tokens.CacheWrite);
        visit("$costKind", (int)usageEvent.Cost.Kind);
        visit("$reported", ToDatabaseValue(usageEvent.Cost.ReportedCostUsd));
        visit("$estimated", ToDatabaseValue(usageEvent.Cost.EstimatedCostUsd));
        visit("$catalogVersion", (object?)usageEvent.Cost.CatalogVersion ?? DBNull.Value);
        visit("$priceMatch", (object?)usageEvent.Cost.ExactPriceMatch ?? DBNull.Value);
        visit("$parserVersion", usageEvent.ParserVersion);
        visit("$coverage", (int)usageEvent.Coverage);
        visit("$observedModel", (object?)usageEvent.ObservedModelId?.Value ?? DBNull.Value);
        visit("$effort", (object?)usageEvent.ReasoningEffort ?? DBNull.Value);
        visit("$tier", (object?)usageEvent.ServiceTier ?? DBNull.Value);
        visit("$sourceInstance", (object?)usageEvent.DetailMetadata.SourceInstance?.Value ?? DBNull.Value);
        visit("$recordKind", (int)usageEvent.DetailMetadata.RecordKind);
        visit("$representationRevision", (object?)usageEvent.DetailMetadata.RepresentationRevision ?? DBNull.Value);
        visit("$inputAvailability", (int)usageEvent.DetailMetadata.Input);
        visit("$outputAvailability", (int)usageEvent.DetailMetadata.Output);
        visit("$reasoningAvailability", (int)usageEvent.DetailMetadata.Reasoning);
        visit("$cacheReadAvailability", (int)usageEvent.DetailMetadata.CacheRead);
        visit("$cacheWriteAvailability", (int)usageEvent.DetailMetadata.CacheWrite);
        visit("$precision", (int)usageEvent.TimePrecision);
        visit("$intervalStart", (object?)usageEvent.IntervalStartedAtUtc?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
    }

    private static async Task<DateTimeOffset?> ReadRetentionCursorAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT cursor_value FROM source_cursor WHERE source_id = $sourceId LIMIT 1;";
        command.Parameters.AddWithValue("$sourceId", RetentionCursorId);
        object? value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string text
            && DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTimeOffset parsed)
            ? parsed
            : null;
    }

    private static async Task WriteRetentionCursorAsync(
        SqliteConnection connection,
        DateTimeOffset appliedAtUtc,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO source_cursor(source_id, cursor_value, updated_at_utc)
            VALUES ($sourceId, $cursorValue, $updatedAt)
            ON CONFLICT(source_id) DO UPDATE SET
                cursor_value = excluded.cursor_value,
                updated_at_utc = excluded.updated_at_utc;
            """;
        command.Parameters.AddWithValue("$sourceId", RetentionCursorId);
        command.Parameters.AddWithValue(
            "$cursorValue",
            appliedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$updatedAt",
            appliedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyRollupDeltaAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        DailyUsageRollup delta,
        CancellationToken cancellationToken)
    {
        DailyUsageRollup? current = await ReadRollupAsync(
            connection,
            transaction,
            delta,
            cancellationToken).ConfigureAwait(false);
        DailyUsageRollup next = current is null ? delta : Add(current, delta);

        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO daily_usage_rollup (
                civil_date, grouping_time_zone_id, agent_id, model_provider_id, model_id,
                input_tokens, output_tokens, reasoning_tokens, cache_read_tokens,
                cache_write_tokens, reported_cost_micros, estimated_cost_micros,
                unpriced_tokens, unavailable_cost_event_count, event_count, coverage_kind)
            VALUES (
                $date, $timeZone, $agentId, $modelProviderId, $modelId, $input,
                $output, $reasoning, $cacheRead, $cacheWrite, $reported, $estimated,
                $unpricedTokens, $unavailable, $eventCount, $coverage)
            ON CONFLICT(civil_date, grouping_time_zone_id, agent_id, model_provider_id, model_id)
            DO UPDATE SET
                input_tokens = excluded.input_tokens,
                output_tokens = excluded.output_tokens,
                reasoning_tokens = excluded.reasoning_tokens,
                cache_read_tokens = excluded.cache_read_tokens,
                cache_write_tokens = excluded.cache_write_tokens,
                reported_cost_micros = excluded.reported_cost_micros,
                estimated_cost_micros = excluded.estimated_cost_micros,
                unpriced_tokens = excluded.unpriced_tokens,
                unavailable_cost_event_count = excluded.unavailable_cost_event_count,
                event_count = excluded.event_count,
                coverage_kind = excluded.coverage_kind;
            """;
        AddRollupParameters(command, next);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<DailyUsageRollup?> ReadRollupAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        DailyUsageRollup key,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            SELECT civil_date, grouping_time_zone_id, agent_id, model_provider_id, model_id,
                   input_tokens, output_tokens, reasoning_tokens, cache_read_tokens,
                   cache_write_tokens, reported_cost_micros, estimated_cost_micros,
                   unpriced_tokens, unavailable_cost_event_count, event_count, coverage_kind
            FROM daily_usage_rollup
            WHERE civil_date = $date AND grouping_time_zone_id = $timeZone
              AND agent_id = $agentId AND model_provider_id = $modelProviderId
              AND model_id = $modelId;
            """;
        AddKeyParameters(command, key);
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRollup(reader)
            : null;
    }

    private static DailyUsageRollup Add(DailyUsageRollup left, DailyUsageRollup right)
    {
        checked
        {
            return new DailyUsageRollup(
                left.Date,
                left.GroupingTimeZoneId,
                left.AgentId,
                left.ModelProviderId,
                left.ModelId,
                new TokenBreakdown(
                    left.Tokens.Input + right.Tokens.Input,
                    left.Tokens.Output + right.Tokens.Output,
                    left.Tokens.Reasoning + right.Tokens.Reasoning,
                    left.Tokens.CacheRead + right.Tokens.CacheRead,
                    left.Tokens.CacheWrite + right.Tokens.CacheWrite),
                AddNullable(left.ReportedCostUsd, right.ReportedCostUsd),
                AddNullable(left.EstimatedCostUsd, right.EstimatedCostUsd),
                left.UnpricedTokens + right.UnpricedTokens,
                left.UnavailableCostEventCount + right.UnavailableCostEventCount,
                left.EventCount + right.EventCount,
                CoverageAggregation.Worst(left.Coverage, right.Coverage));
        }
    }

    private static decimal? AddNullable(decimal? left, decimal? right) =>
        left is null ? right : right is null ? left : checked(left.Value + right.Value);


    private static DailyUsageRollup AssertSingleRollup(UsageEvent usageEvent) =>
        AssertSingle(UsageRollupAggregator.Aggregate([usageEvent]));

    private static T AssertSingle<T>(IReadOnlyList<T> values) => values.Count == 1
        ? values[0]
        : throw new InvalidOperationException("A single event must produce one daily rollup.");

    private static void AddRollupParameters(SqliteCommand command, DailyUsageRollup rollup)
    {
        AddKeyParameters(command, rollup);
        command.Parameters.AddWithValue("$input", rollup.Tokens.Input);
        command.Parameters.AddWithValue("$output", rollup.Tokens.Output);
        command.Parameters.AddWithValue("$reasoning", rollup.Tokens.Reasoning);
        command.Parameters.AddWithValue("$cacheRead", rollup.Tokens.CacheRead);
        command.Parameters.AddWithValue("$cacheWrite", rollup.Tokens.CacheWrite);
        command.Parameters.AddWithValue("$reported", ToDatabaseValue(rollup.ReportedCostUsd));
        command.Parameters.AddWithValue("$estimated", ToDatabaseValue(rollup.EstimatedCostUsd));
        command.Parameters.AddWithValue("$unpricedTokens", rollup.UnpricedTokens);
        command.Parameters.AddWithValue("$unavailable", rollup.UnavailableCostEventCount);
        command.Parameters.AddWithValue("$eventCount", rollup.EventCount);
        command.Parameters.AddWithValue("$coverage", (int)rollup.Coverage);
    }

    private static void AddKeyParameters(SqliteCommand command, DailyUsageRollup rollup)
    {
        command.Parameters.AddWithValue("$date", FormatDate(rollup.Date));
        command.Parameters.AddWithValue("$timeZone", rollup.GroupingTimeZoneId);
        command.Parameters.AddWithValue("$agentId", rollup.AgentId.Value);
        command.Parameters.AddWithValue(
            "$modelProviderId",
            rollup.ModelProviderId?.Value ?? string.Empty);
        command.Parameters.AddWithValue("$modelId", rollup.ModelId.Value);
    }

    private static async Task<IReadOnlyList<DailyUsageRollup>> QueryDailyRollupsOnAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        DateOnly fromInclusive,
        DateOnly toInclusive,
        AgentId? agentId,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = agentId is null
            ? """
              SELECT civil_date, grouping_time_zone_id, agent_id, model_provider_id, model_id,
                     input_tokens, output_tokens, reasoning_tokens, cache_read_tokens,
                     cache_write_tokens, reported_cost_micros, estimated_cost_micros,
                     unpriced_tokens, unavailable_cost_event_count, event_count, coverage_kind
              FROM daily_usage_rollup
              WHERE civil_date >= $from AND civil_date <= $to
              ORDER BY civil_date, agent_id, model_id;
              """
            : """
              SELECT civil_date, grouping_time_zone_id, agent_id, model_provider_id, model_id,
                     input_tokens, output_tokens, reasoning_tokens, cache_read_tokens,
                     cache_write_tokens, reported_cost_micros, estimated_cost_micros,
                     unpriced_tokens, unavailable_cost_event_count, event_count, coverage_kind
              FROM daily_usage_rollup
              WHERE agent_id = $agentId AND civil_date >= $from AND civil_date <= $to
              ORDER BY civil_date, agent_id, model_id;
              """;
        command.Parameters.AddWithValue("$from", FormatDate(fromInclusive));
        command.Parameters.AddWithValue("$to", FormatDate(toInclusive));
        if (agentId is not null)
        {
            command.Parameters.AddWithValue("$agentId", agentId.Value);
        }

        var rollups = new List<DailyUsageRollup>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rollups.Add(ReadRollup(reader));
        }

        return rollups;
    }

    private static async Task<IReadOnlyList<UsageEvent>> QueryUsageEventsOnAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        DateTimeOffset fromInclusiveUtc,
        DateTimeOffset toExclusiveUtc,
        AgentId? agentId,
        bool includeOverlappingIntervals,
        CancellationToken cancellationToken = default)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = agentId is null
            ? """
              SELECT event_key, agent_id, model_provider_id, model_id, occurred_at_utc,
                     grouping_time_zone_id, input_tokens, output_tokens, reasoning_tokens,
                     cache_read_tokens, cache_write_tokens, cost_kind, reported_cost_micros,
                     estimated_cost_micros, catalog_version, exact_price_match, parser_version,
                     coverage_kind, time_precision, interval_started_at_utc, observed_model_id, reasoning_effort, service_tier, source_instance_id, record_kind, representation_revision, input_availability, output_availability, reasoning_availability, cache_read_availability, cache_write_availability
              FROM usage_event
              WHERE occurred_at_utc >= $from AND occurred_at_utc < $to
              ORDER BY occurred_at_utc, agent_id, model_id, event_key;
              """
            : """
              SELECT event_key, agent_id, model_provider_id, model_id, occurred_at_utc,
                     grouping_time_zone_id, input_tokens, output_tokens, reasoning_tokens,
                     cache_read_tokens, cache_write_tokens, cost_kind, reported_cost_micros,
                     estimated_cost_micros, catalog_version, exact_price_match, parser_version,
                     coverage_kind, time_precision, interval_started_at_utc, observed_model_id, reasoning_effort, service_tier, source_instance_id, record_kind, representation_revision, input_availability, output_availability, reasoning_availability, cache_read_availability, cache_write_availability
              FROM usage_event
              WHERE agent_id = $agentId
                AND occurred_at_utc >= $from AND occurred_at_utc < $to
              ORDER BY occurred_at_utc, agent_id, model_id, event_key;
              """;
        if (includeOverlappingIntervals)
            command.CommandText = command.CommandText.Replace(
                "occurred_at_utc >= $from AND occurred_at_utc < $to",
                "((occurred_at_utc >= $from AND occurred_at_utc < $to) OR (time_precision = 2 AND interval_started_at_utc < $to AND occurred_at_utc >= $from))",
                StringComparison.Ordinal);
        command.Parameters.AddWithValue(
            "$from",
            fromInclusiveUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$to",
            toExclusiveUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        if (agentId is not null)
        {
            command.Parameters.AddWithValue("$agentId", agentId.Value);
        }

        var events = new List<UsageEvent>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            events.Add(ReadUsageEvent(reader));
        }

        return events;
    }

    private static async Task<IReadOnlyList<UsageCollectionState>> ReadCollectionStateOnAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT agent_id, attempted_at_utc, status, issue, last_successful_at_utc FROM usage_collection_state ORDER BY agent_id;";
        var result = new List<UsageCollectionState>();
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new(
                reader.GetString(0),
                DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                (UsageSourceReadStatus)reader.GetInt32(2),
                (UsageSourceIssueKind)reader.GetInt32(3),
                reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture)));
        }

        return result;
    }

    private static DailyUsageRollup ReadRollup(SqliteDataReader reader) =>
        new(
            DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
            reader.GetString(1),
            new AgentId(reader.GetString(2)),
            string.IsNullOrEmpty(reader.GetString(3))
                ? null
                : new ModelProviderId(reader.GetString(3)),
            new ModelId(reader.GetString(4)),
            new TokenBreakdown(
                reader.GetInt64(5),
                reader.GetInt64(6),
                reader.GetInt64(7),
                reader.GetInt64(8),
                reader.GetInt64(9)),
            reader.IsDBNull(10) ? null : FromMicros(reader.GetInt64(10)),
            reader.IsDBNull(11) ? null : FromMicros(reader.GetInt64(11)),
            reader.GetInt64(12),
            reader.GetInt32(13),
            reader.GetInt32(14),
            (CoverageKind)reader.GetInt32(15));

    private static UsageEvent ReadUsageEvent(SqliteDataReader reader)
    {
        CostKind costKind = (CostKind)reader.GetInt32(11);
        CostObservation cost = costKind switch
        {
            CostKind.ProviderReported when !reader.IsDBNull(12) =>
                CostObservation.ProviderReported(FromMicros(reader.GetInt64(12))),
            CostKind.CatalogEstimated when !reader.IsDBNull(13)
                && !reader.IsDBNull(14)
                && !reader.IsDBNull(15) => CostObservation.CatalogEstimated(
                    FromMicros(reader.GetInt64(13)),
                    reader.GetString(14),
                    reader.GetString(15)),
            CostKind.Unavailable => CostObservation.Unavailable(),
            _ => throw new InvalidDataException("A usage event contains an invalid cost record."),
        };

        return new UsageEvent(
            new UsageEventKey(reader.GetString(0)),
            new AgentId(reader.GetString(1)),
            reader.IsDBNull(2) ? null : new ModelProviderId(reader.GetString(2)),
            new ModelId(reader.GetString(3)),
            DateTimeOffset.ParseExact(
                reader.GetString(4),
                "O",
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind),
            reader.GetString(5),
            new TokenBreakdown(
                reader.GetInt64(6),
                reader.GetInt64(7),
                reader.GetInt64(8),
                reader.GetInt64(9),
                reader.GetInt64(10)),
            cost,
            reader.GetString(16),
            (CoverageKind)reader.GetInt32(17),
            (UsageTimePrecision)reader.GetInt32(18),
            reader.IsDBNull(19) ? null : DateTimeOffset.Parse(reader.GetString(19), CultureInfo.InvariantCulture),
            reader.IsDBNull(20) ? null : new ModelId(reader.GetString(20)),
            reader.IsDBNull(21) ? null : reader.GetString(21), reader.IsDBNull(22) ? null : reader.GetString(22),
            new UsageDetailMetadata(reader.IsDBNull(23) ? null : new UsageSourceInstanceId(reader.GetString(23)),
                (UsageRecordKind)reader.GetInt32(24), reader.IsDBNull(25) ? null : reader.GetInt64(25),
                (UsageComponentAvailability)reader.GetInt32(26), (UsageComponentAvailability)reader.GetInt32(27),
                (UsageComponentAvailability)reader.GetInt32(28), (UsageComponentAvailability)reader.GetInt32(29),
                (UsageComponentAvailability)reader.GetInt32(30)));
    }

    private static object ToDatabaseValue(decimal? amountUsd) =>
        amountUsd is null ? DBNull.Value : ToMicros(amountUsd.Value);

    private static long ToMicros(decimal amountUsd) =>
        decimal.ToInt64(checked(amountUsd * MicrosPerUsd));

    private static decimal FromMicros(long micros) => micros / MicrosPerUsd;

    private static string FormatDate(DateOnly value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
