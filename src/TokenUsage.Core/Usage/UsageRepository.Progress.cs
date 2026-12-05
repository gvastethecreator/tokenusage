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
        if (read.Progress is not { } progress || read.ObservationMode == UsageObservationMode.Snapshot
            || await HasSourceProgressAsync(progress, token).ConfigureAwait(false)) return read;
        if (progress.PreviousCursor is not null) rebuildingHistory?.Invoke();
        return new UsageSourceReadResult(progress.SnapshotEvents(), read.Status, read.Issue)
        {
            ObservationMode = UsageObservationMode.Snapshot, Progress = progress, Checkpoint = read.Checkpoint,
            GroupingTimeZoneId = read.GroupingTimeZoneId, SourceInstance = read.SourceInstance,
            AccountAggregates = read.AccountAggregates, SupersededEventKeys = read.SupersededEventKeys,
        };
    }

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
