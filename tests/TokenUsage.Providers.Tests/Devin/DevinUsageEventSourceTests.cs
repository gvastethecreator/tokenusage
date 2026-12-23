using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.Devin;

namespace TokenUsage.Providers.Tests.Devin;

public sealed class DevinUsageEventSourceTests
{
    [Fact]
    public async Task ReadsNumericRequestMetricsOnceAcrossBranchCopies()
    {
        using var folder = new TemporaryFolder();
        string databasePath = Path.Combine(folder.Path, "sessions.db");
        CreateDatabase(databasePath);
        InsertMessage(databasePath, "session", "node-user", """{"role":"user"}""");
        InsertMessage(databasePath, "session-private-id", "node-1", AssistantMessage(
            "message-private-id",
            "request-private-id",
            "swe-2-1-max",
            "tool_calls",
            input: 20,
            output: 7,
            cacheRead: 30,
            contextInput: 55,
            cacheWrite: 5));
        InsertMessage(databasePath, "session-copy-private-id", "node-copy", AssistantMessage(
            "message-private-id",
            "request-private-id",
            "swe-2-1-max",
            "tool_calls",
            input: 20,
            output: 7,
            cacheRead: 30,
            contextInput: 55,
            cacheWrite: 5));
        InsertMessage(databasePath, "session-private-id", "node-active", AssistantMessage(
            "message-active",
            "request-active",
            "swe-2-1-max",
            finishReason: null,
            input: null,
            output: 0,
            cacheRead: null,
            contextInput: null));

        var source = new DevinUsageEventSource("UTC", databasePathOverride: databasePath);
        UsageSourceReadResult result = await source.ReadAsync();
        UsageEvent usageEvent = Assert.Single(result.Events);

        Assert.Equal(UsageSourceReadStatus.Complete, result.Status);
        Assert.Equal("devin", usageEvent.AgentId.Value);
        Assert.Equal("cognition", usageEvent.ModelProviderId?.Value);
        Assert.Equal("swe-2.1", usageEvent.ModelId.Value);
        Assert.Equal("swe-2-1-max", usageEvent.ObservedModelId?.Value);
        Assert.Equal("max", usageEvent.ReasoningEffort);
        Assert.Equal(new TokenBreakdown(20, 7, 0, 30, 5), usageEvent.Tokens);
        Assert.Equal(CostKind.Unavailable, usageEvent.Cost.Kind);
        Assert.Equal(CoverageKind.Unpriced, usageEvent.Coverage);
        Assert.Equal(UsageTimePrecision.Interval, usageEvent.TimePrecision);
        Assert.Equal(
            DateTimeOffset.Parse("2026-12-17T10:00:05.123456700Z", CultureInfo.InvariantCulture),
            usageEvent.OccurredAtUtc);
        Assert.Equal(
            DateTimeOffset.Parse("2026-12-17T10:00:00.000000000Z", CultureInfo.InvariantCulture),
            usageEvent.IntervalStartedAtUtc);
        Assert.Equal(UsageRecordKind.RequestFinal, usageEvent.DetailMetadata.RecordKind);
        Assert.Equal(UsageComponentAvailability.Measured, usageEvent.DetailMetadata.Input);
        Assert.Equal(UsageComponentAvailability.Measured, usageEvent.DetailMetadata.CacheRead);
        Assert.Equal(UsageComponentAvailability.Measured, usageEvent.DetailMetadata.CacheWrite);
        Assert.DoesNotContain("session-private-id", usageEvent.EventKey.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("request-private-id", usageEvent.EventKey.Value, StringComparison.Ordinal);

        var bounded = new DevinUsageEventSource("UTC", databasePathOverride: databasePath, maximumRows: 1);
        UsageSourceReadResult truncated = await bounded.ReadAsync();
        Assert.Empty(truncated.Events);
        Assert.Equal(UsageSourceReadStatus.Partial, truncated.Status);
    }

    [Fact]
    public async Task ALaterRefreshAddsNewRowsAndGenerationsThatFinished()
    {
        using var folder = new TemporaryFolder();
        string databasePath = Path.Combine(folder.Path, "sessions.db");
        CreateDatabase(databasePath);
        InsertMessage(databasePath, "session", "node-1", AssistantMessage(
            "message-1", "request-1", "swe-2-medium", "stop", input: 10, output: 2, cacheRead: 5, contextInput: 15));
        InsertMessage(databasePath, "session", "node-2", AssistantMessage(
            "message-2", "request-2", "swe-2-medium", null, input: null, output: 0, cacheRead: null, contextInput: null));
        // Each read uses a new source, as a later app or CLI process would.
        DevinUsageEventSource CreateSource() => new("UTC", databasePathOverride: databasePath,
            checkpointPath: Path.Combine(folder.Path, "devin-usage.v1.json"));
        UsageSourceReadResult first = await CreateSource().ReadAsync();
        Assert.Single(first.Events);
        await first.Checkpoint!.PersistAsync(() => Task.FromResult(true));

        using (var connection = Open(databasePath))
        {
            using SqliteCommand command = connection.CreateCommand();
            // An already read row is not read again, so this damage must not reach the result.
            command.CommandText = """
                UPDATE message_nodes SET chat_message = '{' WHERE node_id = 'node-1';
                UPDATE message_nodes SET chat_message = $finished WHERE node_id = 'node-2';
                """;
            command.Parameters.AddWithValue("$finished", AssistantMessage(
                "message-2", "request-2", "swe-2-medium", "stop", input: 20, output: 3, cacheRead: 0, contextInput: 20));
            command.ExecuteNonQuery();
        }
        InsertMessage(databasePath, "session", "node-3", AssistantMessage(
            "message-3", "request-3", "swe-2-medium", "stop", input: 30, output: 4, cacheRead: 0, contextInput: 30));

        UsageSourceReadResult next = await CreateSource().ReadAsync();
        Assert.Equal(UsageSourceReadStatus.Complete, next.Status);
        Assert.Equal(UsageObservationMode.Delta, next.ObservationMode);
        Assert.Equal([20L, 30L], next.Events.Select(row => row.Tokens.Input).Order());
        Assert.Equal([10L, 20L, 30L], next.Progress!.SnapshotEvents().Select(row => row.Tokens.Input).Order());

        Assert.Equal(UsageSourceReadStatus.Partial, (await CreateSource().ReadForRefreshAsync(forceRefresh: true)).Status);
    }

    [Fact]
    public async Task ConflictingCopiesAndMalformedRowsMakeTheReadPartial()
    {
        using var folder = new TemporaryFolder();
        string databasePath = Path.Combine(folder.Path, "sessions.db");
        CreateDatabase(databasePath);
        InsertMessage(databasePath, "session", "node-1", AssistantMessage(
            "message", "request", "swe-2-medium", "stop", input: 10, output: 2, cacheRead: 5, contextInput: 15));
        InsertMessage(databasePath, "session", "node-copy", AssistantMessage(
            "message", "request", "swe-2-medium", "stop", input: 10, output: 3, cacheRead: 5, contextInput: 15));
        InsertMessage(databasePath, "session", "node-negative", AssistantMessage(
            "message-negative", "request-negative", "swe-2-medium", "stop", input: -1, output: 1, cacheRead: 0, contextInput: -1));
        InsertMessage(databasePath, "session", "node-missing-context", AssistantMessage(
            "message-missing-context", "request-missing-context", "swe-2-medium", "stop", input: 10, output: 2, cacheRead: 0, contextInput: null));
        InsertMessage(databasePath, "session", "node-invalid-json", "{");
        InsertMessage(databasePath, "session", "node-boolean", AssistantMessage(
            "message-boolean", "request-boolean", "swe-2-medium", "stop", input: 1, output: 2, cacheRead: 0, contextInput: 1)
            .Replace("\"input_tokens\":1", "\"input_tokens\":true", StringComparison.Ordinal));

        UsageSourceReadResult result = await new DevinUsageEventSource("UTC", databasePathOverride: databasePath).ReadAsync();

        Assert.Equal(UsageSourceReadStatus.Partial, result.Status);
        Assert.Equal(UsageSourceIssueKind.PartialScan, result.Issue);
        UsageEvent usageEvent = Assert.Single(result.Events);
        Assert.Equal(new TokenBreakdown(10, 2, 0, 5, 0), usageEvent.Tokens);
        Assert.Equal(UsageComponentAvailability.Unavailable, usageEvent.DetailMetadata.CacheWrite);
        Assert.Equal("swe-2", usageEvent.ModelId.Value);
        Assert.Equal("medium", usageEvent.ReasoningEffort);
    }

    [Fact]
    public async Task MissingDatabaseReturnsRootUnavailable()
    {
        using var folder = new TemporaryFolder();
        var source = new DevinUsageEventSource(
            "UTC",
            databasePathOverride: Path.Combine(folder.Path, "missing.db"));

        UsageSourceReadResult result = await source.ReadAsync();

        Assert.False(source.IsRootAvailable);
        Assert.Equal(UsageSourceIssueKind.RootUnavailable, result.Issue);
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task UnsupportedSchemaCompatibilityIsExplicit()
    {
        using var folder = new TemporaryFolder();
        string databasePath = Path.Combine(folder.Path, "sessions.db");
        CreateDatabase(databasePath, schemaCompatibility: "1");

        UsageSourceReadResult result = await new DevinUsageEventSource("UTC", databasePathOverride: databasePath).ReadAsync();

        Assert.Equal(UsageSourceReadStatus.NoData, result.Status);
        Assert.Equal(UsageSourceIssueKind.UnsupportedSchema, result.Issue);
        Assert.Empty(result.Events);
    }

    private static void CreateDatabase(string databasePath, string schemaCompatibility = "0")
    {
        using var connection = Open(databasePath);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE app_state (
                key TEXT PRIMARY KEY NOT NULL,
                value TEXT NOT NULL
            );
            CREATE TABLE message_nodes (
                row_id INTEGER PRIMARY KEY,
                session_id TEXT NOT NULL,
                node_id TEXT,
                parent_node_id TEXT,
                chat_message TEXT NOT NULL,
                created_at INTEGER NOT NULL,
                metadata TEXT
            );
            INSERT INTO app_state (key, value) VALUES ('schema_compat_version', $version);
            """;
        command.Parameters.AddWithValue("$version", schemaCompatibility);
        command.ExecuteNonQuery();
    }

    private static void InsertMessage(
        string databasePath,
        string sessionId,
        string nodeId,
        string chatMessage,
        long createdAt = 1797501605)
    {
        using var connection = Open(databasePath);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO message_nodes (session_id, node_id, chat_message, created_at)
            VALUES ($session, $node, $message, $created);
            """;
        command.Parameters.AddWithValue("$session", sessionId);
        command.Parameters.AddWithValue("$node", nodeId);
        command.Parameters.AddWithValue("$message", chatMessage);
        command.Parameters.AddWithValue("$created", createdAt);
        command.ExecuteNonQuery();
    }

    private static string AssistantMessage(
        string messageId,
        string requestId,
        string model,
        string? finishReason,
        long? input,
        long output,
        long? cacheRead,
        long? contextInput,
        long? cacheWrite = null) =>
        JsonSerializer.Serialize(new
        {
            message_id = messageId,
            role = "assistant",
            content = "private prompt and response",
            metadata = new
            {
                created_at = "2026-12-17T10:00:05.123456700Z",
                finish_reason = finishReason,
                generation_model = model,
                request_id = requestId,
                started_generation_at = "2026-12-17T10:00:00.000000000Z",
                metrics = new
                {
                    input_tokens = input,
                    output_tokens = output,
                    cache_read_tokens = cacheRead,
                    cache_creation_tokens = cacheWrite,
                    context_input_tokens = contextInput,
                },
            },
        });

    private static SqliteConnection Open(string databasePath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        return connection;
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public TemporaryFolder()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "tokenusage-devin-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
