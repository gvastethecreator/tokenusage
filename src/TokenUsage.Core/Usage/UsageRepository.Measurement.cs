using System.Globalization;
using Microsoft.Data.Sqlite;
using TokenUsage.Core.Providers;

namespace TokenUsage.Core.Usage;

// Provider dates have no implied local/UTC boundary until the source supplies it.
public sealed record AccountUsageAggregate(AgentId AgentId, DateOnly ProviderDate,
    long Tokens, DateTimeOffset ObservedAtUtc);

public sealed record UsageCollectionState(string AgentId, DateTimeOffset AttemptedAtUtc,
    UsageSourceReadStatus Status, UsageSourceIssueKind Issue, DateTimeOffset? LastSuccessfulAtUtc = null);

public sealed partial class UsageRepository
{
    public Task RecordCollectionAsync(UsageCollectionState state, CancellationToken token = default) =>
        RecordCollectionsAsync([state], token);

    /// <summary>Records every source's collection attempt in one transaction.</summary>
    public async Task RecordCollectionsAsync(IReadOnlyList<UsageCollectionState> states, CancellationToken token = default)
    {
        EnsureWritable();
        foreach (UsageCollectionState state in states)
            UtcTimestamp.Require(state.AttemptedAtUtc, nameof(states));
        await using SqliteConnection connection = await OpenConnectionAsync(token).ConfigureAwait(false);
        await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token).ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO usage_collection_state(agent_id, attempted_at_utc, status, issue, last_successful_at_utc)
            VALUES ($agent, $time, $status, $issue, $success)
            ON CONFLICT(agent_id) DO UPDATE SET
                attempted_at_utc = MAX(usage_collection_state.attempted_at_utc, excluded.attempted_at_utc),
                status = CASE WHEN excluded.attempted_at_utc > usage_collection_state.attempted_at_utc
                    THEN excluded.status ELSE usage_collection_state.status END,
                issue = CASE WHEN excluded.attempted_at_utc > usage_collection_state.attempted_at_utc
                    THEN excluded.issue ELSE usage_collection_state.issue END,
                last_successful_at_utc = CASE WHEN excluded.last_successful_at_utc IS NOT NULL
                    AND (usage_collection_state.last_successful_at_utc IS NULL
                        OR excluded.last_successful_at_utc > usage_collection_state.last_successful_at_utc)
                    THEN excluded.last_successful_at_utc ELSE usage_collection_state.last_successful_at_utc END
            WHERE excluded.attempted_at_utc > usage_collection_state.attempted_at_utc
                OR excluded.last_successful_at_utc > COALESCE(usage_collection_state.last_successful_at_utc, '');
            """;
        foreach (UsageCollectionState state in states)
        {
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$agent", state.AgentId);
            command.Parameters.AddWithValue("$time", state.AttemptedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$status", (int)state.Status);
            command.Parameters.AddWithValue("$issue", (int)state.Issue);
            bool successful = state.Status == UsageSourceReadStatus.Complete
                || state.Status == UsageSourceReadStatus.NoData && state.Issue == UsageSourceIssueKind.Empty;
            command.Parameters.AddWithValue("$success", successful ? state.AttemptedAtUtc.ToString("O", CultureInfo.InvariantCulture) : (object)DBNull.Value);
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        await transaction.CommitAsync(token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<UsageCollectionState>> ReadCollectionStateAsync(CancellationToken token = default)
    {
        await using SqliteConnection connection = await OpenConnectionAsync(token).ConfigureAwait(false);
        return await ReadCollectionStateOnAsync(connection, transaction: null, token).ConfigureAwait(false);
    }

    public Task<bool> HasDifferentParserInRangeAsync(AgentId agentId, string parserVersion,
        DateOnly from, DateOnly to, CancellationToken token = default)
        => HasDifferentParserCoreAsync(agentId, null, parserVersion, from, to, token);

    private async Task<bool> HasDifferentParserCoreAsync(AgentId agentId, UsageSourceInstanceId? sourceInstance,
        string parserVersion, DateOnly from, DateOnly to, CancellationToken token)
    {
        await using SqliteConnection connection = await OpenConnectionAsync(token).ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM usage_event WHERE agent_id = $agent
                AND source_instance_id IS $source
                AND civil_date BETWEEN $from AND $to AND parser_version <> $parser);
            """;
        command.Parameters.AddWithValue("$agent", agentId.Value);
        command.Parameters.AddWithValue("$source", (object?)sourceInstance?.Value ?? DBNull.Value);
        command.Parameters.AddWithValue("$parser", parserVersion);
        command.Parameters.AddWithValue("$from", FormatDate(from));
        command.Parameters.AddWithValue("$to", FormatDate(to));
        return Convert.ToInt64(await command.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture) != 0;
    }

    public async Task UpsertAccountUsageAsync(IReadOnlyList<AccountUsageAggregate> aggregates,
        CancellationToken cancellationToken = default)
    {
        EnsureWritable();
        if (aggregates.Count == 0) return;
        await using SqliteConnection connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO account_usage_daily(agent_id, provider_date, tokens, observed_at_utc)
            VALUES ($agent, $date, $tokens, $observed)
            ON CONFLICT(agent_id, provider_date) DO UPDATE SET tokens = excluded.tokens,
                observed_at_utc = excluded.observed_at_utc
            WHERE excluded.observed_at_utc > account_usage_daily.observed_at_utc;
            """;
        foreach (AccountUsageAggregate aggregate in aggregates)
        {
            ArgumentNullException.ThrowIfNull(aggregate.AgentId);
            ArgumentOutOfRangeException.ThrowIfNegative(aggregate.Tokens);
            UtcTimestamp.Require(aggregate.ObservedAtUtc, nameof(aggregates));
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$agent", aggregate.AgentId.Value);
            command.Parameters.AddWithValue("$date", FormatDate(aggregate.ProviderDate));
            command.Parameters.AddWithValue("$tokens", aggregate.Tokens);
            command.Parameters.AddWithValue("$observed", aggregate.ObservedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

}
