using System.Globalization;
using Microsoft.Data.Sqlite;

namespace TokenUsage.Core.Usage;

public sealed partial class UsageRepository
{
    /// <param name="rebuildingHistory">Called before a source with a stored receipt that no
    /// longer matches is read again in full; that rebuild is the slow, one-time part.</param>
    public async Task<UsageSourceReadResult> ResolveSourceReadAsync(UsageSourceReadResult read,
        Action? rebuildingHistory = null, CancellationToken token = default)
    {
        if (read.Progress is not { } progress || read.ObservationMode == UsageObservationMode.Snapshot) return read;
        if (await HasSourceProgressAsync(progress, token).ConfigureAwait(false))
            return await AddNewlyPricedEventsAsync(read, progress, rebuildingHistory, token).ConfigureAwait(false);
        if (progress.PreviousCursor is not null) rebuildingHistory?.Invoke();
        return WithEvents(read, progress.SnapshotEvents(), UsageObservationMode.Snapshot, progress);
    }

    /// <summary>A new catalog can price records that were stored before their model had a rate.
    /// Replays those days and models once per catalog; the write path keeps every recorded price.</summary>
    private async Task<UsageSourceReadResult> AddNewlyPricedEventsAsync(UsageSourceReadResult read,
        UsageSourceProgress progress, Action? rebuildingHistory, CancellationToken token)
    {
        if (progress.PriceReplay is not { } replay) return read;
        var unpriced = new HashSet<(DateOnly, string)>();
        await using (SqliteConnection connection = await OpenConnectionAsync(token).ConfigureAwait(false))
        {
            await using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
            if (await ReadCursorOnAsync(connection, transaction, PriceReceiptId(progress), token).ConfigureAwait(false)
                == replay.CatalogVersion) return read;
            await using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT DISTINCT civil_date, model_id FROM daily_usage_rollup
                WHERE agent_id = $agent AND unavailable_cost_event_count > 0;
                """;
            command.Parameters.AddWithValue("$agent", replay.AgentId.Value);
            await using SqliteDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            while (await reader.ReadAsync(token).ConfigureAwait(false))
                unpriced.Add((DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    reader.GetString(1)));
        }

        UsageSourceProgress applied = progress with { AppliedPriceCatalog = replay.CatalogVersion };
        if (unpriced.Count == 0) return WithEvents(read, read.Events, read.ObservationMode, applied);
        rebuildingHistory?.Invoke();
        var current = read.Events.Select(row => row.EventKey).ToHashSet();
        UsageEvent[] priced = replay.EventsFor(unpriced)
            .Where(row => row.Cost.Kind != CostKind.Unavailable && !current.Contains(row.EventKey)).ToArray();
        return WithEvents(read, [.. read.Events, .. priced],
            priced.Length > 0 ? UsageObservationMode.Delta : read.ObservationMode, applied);
    }

    private static UsageSourceReadResult WithEvents(UsageSourceReadResult read, IReadOnlyList<UsageEvent> events,
        UsageObservationMode mode, UsageSourceProgress progress) => new(events, read.Status, read.Issue)
        {
            ObservationMode = mode, Progress = progress, Checkpoint = read.Checkpoint,
            GroupingTimeZoneId = read.GroupingTimeZoneId, SourceInstance = read.SourceInstance,
            AccountAggregates = read.AccountAggregates, SupersededEventKeys = read.SupersededEventKeys,
        };

    private static string PriceReceiptId(UsageSourceProgress progress) => "prices/" + progress.CursorId;

    public async Task<bool> HasSourceProgressAsync(UsageSourceProgress progress, CancellationToken token = default)
    {
        if (progress.PreviousCursor is null) return false;
        await using SqliteConnection connection = await OpenConnectionAsync(token).ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT cursor_value FROM source_cursor WHERE source_id = $source;";
        command.Parameters.AddWithValue("$source", "observations/" + progress.CursorId);
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) as string == progress.PreviousCursor;
    }

    private static async Task WriteSourceProgressOnAsync(SqliteConnection connection,
        SqliteTransaction transaction, UsageSourceProgress? progress, CancellationToken token)
    {
        if (progress is null) return;
        await WriteCursorOnAsync(connection, transaction, "observations/" + progress.CursorId, progress.Cursor, token)
            .ConfigureAwait(false);
        if (progress.AppliedPriceCatalog is { } catalog)
            await WriteCursorOnAsync(connection, transaction, PriceReceiptId(progress), catalog, token)
                .ConfigureAwait(false);
    }

    private static async Task<string?> ReadCursorOnAsync(SqliteConnection connection,
        SqliteTransaction transaction, string sourceId, CancellationToken token)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT cursor_value FROM source_cursor WHERE source_id = $source;";
        command.Parameters.AddWithValue("$source", sourceId);
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) as string;
    }

    private static async Task WriteCursorOnAsync(SqliteConnection connection,
        SqliteTransaction transaction, string sourceId, string value, CancellationToken token)
    {
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO source_cursor(source_id, cursor_value, updated_at_utc) VALUES ($source, $cursor, $time)
            ON CONFLICT(source_id) DO UPDATE SET cursor_value = excluded.cursor_value,
                updated_at_utc = excluded.updated_at_utc WHERE source_cursor.cursor_value <> excluded.cursor_value;
            """;
        command.Parameters.AddWithValue("$source", sourceId);
        command.Parameters.AddWithValue("$cursor", value);
        command.Parameters.AddWithValue("$time", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }
}
