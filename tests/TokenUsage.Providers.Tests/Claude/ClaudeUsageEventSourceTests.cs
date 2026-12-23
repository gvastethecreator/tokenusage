using System.Text;
using System.Text.Json;
using TokenUsage.Core.Providers;
using TokenUsage.Core.Usage;
using TokenUsage.Providers.Claude;

namespace TokenUsage.Providers.Tests.Claude;

public sealed class ClaudeUsageEventSourceTests
{
    [Fact]
    public async Task UnchangedDirectoryMembershipStillObservesAppendedTranscript()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(UsageLine("one", "request", 10, 2));
        var source = corpus.CreateSource();
        UsageSourceReadResult first = await source.ReadForRefreshAsync(false);
        Assert.Single(first.Events);
        Assert.True(source.LastScanProgress.DirectoryListings > 0);
        await first.Checkpoint!.PersistAsync(() => Task.FromResult(true));
        UsageSourceReadResult hit = await source.ReadForRefreshAsync(false);
        Assert.Empty(hit.Events);
        Assert.Equal(0, source.LastScanProgress.DirectoryListings);
        Assert.Equal(0, source.LastScanProgress.BytesRead);
        await hit.Checkpoint!.PersistAsync(() => Task.FromResult(true));

        DateTime directoryStamp = Directory.GetLastWriteTimeUtc(corpus.ProjectRoot);
        string path = Path.Combine(corpus.ProjectRoot, "session.jsonl");
        await File.AppendAllTextAsync(path, UsageLine("two", "request", 20, 4) + Environment.NewLine);
        Directory.SetLastWriteTimeUtc(corpus.ProjectRoot, directoryStamp);
        UsageSourceReadResult changed = await source.ReadForRefreshAsync(false);
        Assert.Equal(20, Assert.Single(changed.Events).Tokens.Input);
        Assert.Equal(0, source.LastScanProgress.DirectoryListings);
        await changed.Checkpoint!.PersistAsync(() => Task.FromResult(true));
        await source.ReadForRefreshAsync(true);
        Assert.True(source.LastScanProgress.DirectoryListings > 0);
        Assert.True(source.LastScanProgress.BytesRead > 0);
    }

    [Fact]
    public void RootDetectionDoesNotReadSessionFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string projects = Directory.CreateDirectory(Path.Combine(root, "projects")).FullName;
        string trap = Path.Combine(projects, "private-session.jsonl");
        File.WriteAllText(trap, "Bearer private-account@example.test");
        try
        {
            using (var locked = new FileStream(
                       trap, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var source = new ClaudeUsageEventSource("UTC", configDirectoryOverride: root);
                Assert.True(source.IsRootAvailable);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MissingProjectsDirectoryIsReportedAsNoData()
    {
        string home = Path.Combine(
            Path.GetTempPath(),
            "tokenusage-claude-missing",
            Guid.NewGuid().ToString("N"));
        var source = new ClaudeUsageEventSource("UTC", homeDirectory: home,
            configDirectoryOverride: Path.Combine(home, ".claude"));

        UsageSourceReadResult result = await source.ReadAsync();

        Assert.False(source.IsRootAvailable);
        Assert.Empty(result.Events);
        Assert.Equal(UsageSourceReadStatus.NoData, result.Status);
        Assert.Equal(UsageSourceIssueKind.RootUnavailable, result.Issue);
    }

    [Fact]
    public async Task ReadsAllowedUsageWithoutRetainingSessionContent()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(
            UsageLine(
                "message-1",
                "request-1",
                input: 100,
                output: 20,
                cacheRead: 30,
                cacheWrite: 40,
                costUsd: 0.1234567m,
                content: "SECRET PROMPT AND RESPONSE"),
            "{\"type\":\"assistant\",\"message\":");

        var source = corpus.CreateSource();
        UsageSourceReadResult result = await source.ReadAsync();
        UsageEvent usageEvent = Assert.Single(result.Events);

        Assert.True(source.IsRootAvailable);
        Assert.Equal(SourceKind.LocalLog, source.SourceKind);
        Assert.Equal(UsageSourceReadStatus.Complete, result.Status);
        Assert.Equal("claude", usageEvent.AgentId.Value);
        Assert.Equal("anthropic", usageEvent.ModelProviderId?.Value);
        Assert.Equal(new TokenBreakdown(100, 20, 0, 30, 40), usageEvent.Tokens);
        Assert.Equal(CostKind.ProviderReported, usageEvent.Cost.Kind);
        Assert.Equal(0.123457m, usageEvent.Cost.ReportedCostUsd);
        Assert.Equal(64, usageEvent.EventKey.Value.Length);
        Assert.Equal(UsageComponentAvailability.Measured, usageEvent.DetailMetadata.Input);
        Assert.Equal(UsageComponentAvailability.Measured, usageEvent.DetailMetadata.Output);
        Assert.Equal(UsageComponentAvailability.Measured, usageEvent.DetailMetadata.CacheRead);
        Assert.Equal(UsageComponentAvailability.Measured, usageEvent.DetailMetadata.CacheWrite);
        Assert.Equal(UsageComponentAvailability.Unavailable, usageEvent.DetailMetadata.Reasoning);
        Assert.Equal(UsageRecordKind.Unknown, usageEvent.DetailMetadata.RecordKind);
        Assert.Equal(UsageTimePrecision.Timestamp, usageEvent.TimePrecision);
        Assert.DoesNotContain("message", usageEvent.EventKey.Value, StringComparison.Ordinal);
        Assert.DoesNotContain(
            typeof(UsageEvent).GetProperties().Select(property => property.Name),
            name => name.Contains("content", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SkipsJsonlFilesOlderThanTheReconciliationWindowWithoutParsingThem()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteFile(
            "old-session.jsonl",
            UsageLine(
                "old-message",
                "old-request",
                input: 999,
                output: 9,
                cacheRead: 0,
                cacheWrite: 0,
                costUsd: 1m,
                content: "OLD FILE SHOULD BE SKIPPED"));
        File.SetLastWriteTimeUtc(
            Path.Combine(corpus.ProjectRoot, "old-session.jsonl"),
            DateTime.UtcNow.AddDays(-40));
        corpus.WriteFile(
            "new-session.jsonl",
            UsageLine(
                "new-message",
                "new-request",
                input: 10,
                output: 2,
                cacheRead: 0,
                cacheWrite: 0,
                costUsd: 0.01m,
                content: "recent"));

        UsageSourceReadResult result = await corpus.CreateSource().ReadAsync();
        UsageEvent usageEvent = Assert.Single(result.Events);

        Assert.Equal(UsageSourceReadStatus.Complete, result.Status);
        Assert.Equal(12, usageEvent.Tokens.Total);
        Assert.DoesNotContain(result.Events, item => item.Tokens.Input == 999);
    }

    [Fact]
    public async Task DeduplicatesExactMessagesAndSidechainReplays()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(
            UsageLine("message-1", "request-1", 10, 5, isSidechain: true),
            UsageLine("message-1", "request-1", 20, 5, isSidechain: false),
            UsageLine("message-1", "request-2", 18, 5, isSidechain: true),
            UsageLine("message-2", "request-3", 7, 2));

        IReadOnlyList<UsageEvent> events = (await corpus.CreateSource().ReadAsync()).Events;

        Assert.Equal(2, events.Count);
        Assert.Contains(events, usageEvent => usageEvent.Tokens.Input == 20);
        Assert.Contains(events, usageEvent => usageEvent.Tokens.Input == 7);
    }

    [Fact]
    public async Task KeepsTheLastStreamingUsageForOneMessageAndItsFirstTimestamp()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(
            UsageLine(
                "message-stream",
                "request-1",
                10,
                2,
                timestamp: "2026-07-22T11:00:00.000Z"),
            UsageLine(
                "message-stream",
                "request-2",
                80,
                12,
                timestamp: "2026-07-22T12:00:00.000Z"));

        UsageEvent usageEvent = Assert.Single(
            (await corpus.CreateSource().ReadAsync()).Events);

        Assert.Equal(80, usageEvent.Tokens.Input);
        Assert.Equal(12, usageEvent.Tokens.Output);
        Assert.Equal(
            new DateTimeOffset(2026, 7, 22, 11, 0, 0, TimeSpan.Zero),
            usageEvent.OccurredAtUtc);
        Assert.Equal(ClaudeUsageEventSource.ParserVersion, usageEvent.ParserVersion);
    }

    [Fact]
    public async Task KeepsTheHighestStreamingCountersWhenALaterReplicaIsSmaller()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(
            UsageLine(
                "message-stream",
                "request-1",
                80,
                12,
                timestamp: "2026-07-22T11:00:00.000Z"),
            UsageLine(
                "message-stream",
                "request-1",
                10,
                2,
                timestamp: "2026-07-22T12:00:00.000Z"));

        UsageEvent usageEvent = Assert.Single(
            (await corpus.CreateSource().ReadAsync()).Events);

        Assert.Equal(80, usageEvent.Tokens.Input);
        Assert.Equal(12, usageEvent.Tokens.Output);
        Assert.Equal(
            new DateTimeOffset(2026, 7, 22, 11, 0, 0, TimeSpan.Zero),
            usageEvent.OccurredAtUtc);
    }

    [Fact]
    public async Task SkipsSyntheticPlaceholderTurns()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(
            UsageLine(
                "message-synthetic",
                "request-synthetic",
                99,
                9,
                model: "<synthetic>"),
            UsageLine("message-real", "request-real", 20, 4));

        UsageEvent usageEvent = Assert.Single(
            (await corpus.CreateSource().ReadAsync()).Events);

        Assert.Equal("claude-sonnet-4-6", usageEvent.ModelId.Value);
        Assert.Equal(20, usageEvent.Tokens.Input);
    }

    [Fact]
    public async Task IncludesAdvisorIterationsAsSeparateModelSpend()
    {
        using var corpus = new ClaudeCorpus();
        string line = UsageLine("message-advisor", "request-1", 20, 4).Replace(
            "\"cache_creation_input_tokens\":0",
            "\"cache_creation_input_tokens\":0,\"iterations\":[{\"type\":\"advisor_message\",\"model\":\"claude-opus-4-6\",\"input_tokens\":100,\"output_tokens\":10,\"cache_read_input_tokens\":5}]",
            StringComparison.Ordinal);
        corpus.WriteLines(line);

        IReadOnlyList<UsageEvent> events = (await corpus.CreateSource().ReadAsync()).Events;

        Assert.Equal(2, events.Count);
        UsageEvent advisor = Assert.Single(
            events,
            usageEvent => usageEvent.ModelId.Value == "claude-opus-4-6");
        Assert.Equal(new TokenBreakdown(100, 10, 0, 5, 0), advisor.Tokens);
        Assert.Equal(CostKind.CatalogEstimated, advisor.Cost.Kind);
    }

    [Theory]
    [InlineData("claude-sonnet-4-6", 8.085)]
    [InlineData("claude-sonnet-5-5", 5.37)]
    public async Task EstimatesExactModelsAndLeavesUnknownModelsUnpriced(string model, decimal expectedUsd)
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(
            UsageLine(
                "message-priced",
                "request-priced",
                1_000_000,
                100_000,
                cacheRead: 200_000,
                cacheWrite: 0,
                model: model,
                cacheWrite5Minutes: 300_000,
                cacheWrite1Hour: 400_000),
            UsageLine(
                "message-unknown",
                "request-unknown",
                100,
                20,
                model: "claude-future-9"));

        IReadOnlyList<UsageEvent> events = (await corpus.CreateSource().ReadAsync()).Events;
        UsageEvent priced = Assert.Single(
            events,
            usageEvent => usageEvent.ModelId.Value == model);
        UsageEvent unknown = Assert.Single(
            events,
            usageEvent => usageEvent.ModelId.Value == "claude-future-9");

        Assert.Equal(expectedUsd, priced.Cost.EstimatedCostUsd);
        Assert.Equal(ClaudePricingCatalog.Version, priced.Cost.CatalogVersion);
        Assert.Equal(700_000, priced.Tokens.CacheWrite);
        Assert.Equal(CostKind.Unavailable, unknown.Cost.Kind);
        Assert.Equal(CoverageKind.Unpriced, unknown.Coverage);
    }

    [Fact]
    public async Task ZeroReportedCostUsesTheCatalogWhenTheModelIsKnown()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(
            UsageLine(
                "message-zero",
                "request-zero",
                1_000_000,
                100_000,
                costUsd: 0m));

        UsageEvent usageEvent = Assert.Single((await corpus.CreateSource().ReadAsync()).Events);

        Assert.Equal("claude-sonnet-4-6", usageEvent.ModelId.Value);
        Assert.Equal(CostKind.CatalogEstimated, usageEvent.Cost.Kind);
        Assert.Equal(4.5m, usageEvent.Cost.EstimatedCostUsd);
        Assert.Null(usageEvent.Cost.ReportedCostUsd);
    }

    [Fact]
    public async Task NeverEnumeratesCredentialsAndHonorsFileLimit()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(UsageLine("message-1", "request-1", 10, 2));
        File.WriteAllText(
            Path.Combine(corpus.ConfigRoot, ".credentials.json"),
            "invalid and forbidden");
        corpus.WriteFile("second.jsonl", UsageLine("message-2", "request-2", 20, 4));

        UsageSourceReadResult result = await corpus.CreateSource(maximumFiles: 1).ReadAsync();
        IReadOnlyList<UsageEvent> events = result.Events;

        Assert.Single(events);
        Assert.Equal(UsageSourceReadStatus.Partial, result.Status);
        Assert.Equal(UsageSourceIssueKind.PartialScan, result.Issue);
    }

    [Fact]
    public async Task InvalidOptionalCountersAndUnknownSpeedDoNotBreakTheScan()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteRaw(string.Join(Environment.NewLine,
        [
            UsageLine("message-negative", "request-negative", 10, 2, cacheRead: -50),
            UsageLine("message-valid", "request-valid", 20, 4),
            UsageLine("message-split", "request-split", 25, 5).Replace(
                "\"cache_creation_input_tokens\":0",
                "\"cache_creation_input_tokens\":0,\"cache_creation\":{\"ephemeral_5m_input_tokens\":10}",
                StringComparison.Ordinal),
            UsageLine("message-speed", "request-speed", 30, 6).Replace(
                "\"cache_creation_input_tokens\":0",
                "\"cache_creation_input_tokens\":0,\"speed\":\"turbo\"",
                StringComparison.Ordinal),
            UsageLine("message-synthetic", "request-synthetic", 0, 0, model: "<synthetic>"),
            UsageLine("message-user", "request-user", 30, 6).Replace(
                "\"type\":\"assistant\"", "\"type\":\"user\"", StringComparison.Ordinal),
            "{\"type\":\"queue-operation\",\"metadata\":{\"usage\":{}}}",
            "{\"type\":\"assistant\",\"message\":{\"usage\":"
        ]) + Environment.NewLine);

        var source = corpus.CreateSource();
        UsageSourceReadResult result = await source.ReadAsync();
        IReadOnlyList<UsageEvent> events = result.Events;

        Assert.Equal(3, events.Count);
        Assert.Contains(events, usageEvent => usageEvent.Tokens.CacheRead == 0);
        Assert.Equal(UsageComponentAvailability.Unknown,
            Assert.Single(events, row => row.Tokens.Input == 10).DetailMetadata.CacheRead);
        Assert.Equal(UsageComponentAvailability.Measured,
            Assert.Single(events, row => row.Tokens.Input == 20).DetailMetadata.CacheRead);
        Assert.Equal(UsageComponentAvailability.Unknown,
            Assert.Single(events, row => row.Tokens.Input == 25).DetailMetadata.CacheWrite);
        Assert.Equal(UsageSourceReadStatus.Partial, result.Status);
        Assert.Equal(2, source.LastScanProgress.ExcludedRecords);
        Assert.Equal(2, source.LastScanProgress.RetainedUnreadableRecords);
    }

    [Fact]
    public async Task SkipsOversizedLinesAndContinuesWithTheNextEvent()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(
            UsageLine(
                "message-large",
                "request-large",
                10,
                2,
                content: new string('x', 2_000)),
            UsageLine("message-valid", "request-valid", 20, 4));

        UsageSourceReadResult result = await corpus.CreateSource(
            maximumLineCharacters: 512).ReadAsync();
        IReadOnlyList<UsageEvent> events = result.Events;

        UsageEvent usageEvent = Assert.Single(events);
        Assert.Equal(20, usageEvent.Tokens.Input);
        Assert.Equal(UsageSourceReadStatus.Partial, result.Status);
    }

    [Fact]
    public async Task IgnoresAnUnfinishedTrailingRecordWhileClaudeIsWriting()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteRaw(
            UsageLine("message-valid", "request-valid", 20, 4)
            + Environment.NewLine
            + "{\"type\":\"assistant\",\"message\":{\"usage\":");

        UsageSourceReadResult result = await corpus.CreateSource().ReadAsync();

        Assert.Single(result.Events);
        Assert.Equal(UsageSourceReadStatus.Complete, result.Status);
    }

    [Fact]
    public async Task PricingMatchesModelIdsWithoutCaseSensitivity()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(UsageLine(
            "message-case",
            "request-case",
            1_000,
            100,
            model: "CLAUDE-SONNET-4-6"));

        UsageEvent usageEvent = Assert.Single(
            (await corpus.CreateSource().ReadAsync()).Events);

        Assert.Equal(CostKind.CatalogEstimated, usageEvent.Cost.Kind);
        Assert.Equal("claude-sonnet-4-6", usageEvent.ModelId.Value);
    }

    [Fact]
    public void SonnetFiveKeepsTheDocumentedStandardTwoDollarRate()
    {
        CostObservation cost = ClaudePricingCatalog.Resolve(
            "claude-sonnet-5",
            new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
            new TokenBreakdown(1_000_000, 100_000, 0, 0, 0),
            cacheWrite5Minutes: 0,
            cacheWrite1Hour: 0,
            reportedCostUsd: null,
            isFast: false);

        Assert.Equal(3m, cost.EstimatedCostUsd);
        Assert.Equal(ClaudePricingCatalog.Version, cost.CatalogVersion);
    }

    [Fact]
    public void OpusFiveFastUsesTheDocumentedFastApiRate()
    {
        CostObservation cost = ClaudePricingCatalog.Resolve(
            "claude-opus-5",
            new DateTimeOffset(2026, 8, 12, 0, 0, 0, TimeSpan.Zero),
            new TokenBreakdown(1_000_000, 100_000, 0, 0, 0),
            cacheWrite5Minutes: 0,
            cacheWrite1Hour: 0,
            reportedCostUsd: null,
            isFast: true);

        Assert.Equal(15m, cost.EstimatedCostUsd);
        Assert.Equal(ClaudePricingCatalog.Version, cost.CatalogVersion);
    }

    [Fact]
    public async Task BoundedReadsResumeOnlyAfterPersistenceAndMergeStreamingAcrossRestarts()
    {
        using var corpus = new ClaudeCorpus();
        string first = UsageLine("stream-private-id", "request", 10, 2, content: "PRIVATE CONTENT");
        string second = UsageLine("stream-private-id", "request", 20, 8, content: "PRIVATE CONTENT");
        corpus.WriteLines(first, second);
        long budget = Encoding.UTF8.GetByteCount(first + Environment.NewLine);
        string checkpoint = Path.Combine(corpus.ConfigRoot, "progress.json");
        ClaudeUsageEventSource Source() => new("UTC", configDirectoryOverride: corpus.ConfigRoot,
            maximumFileBytes: budget, maximumReadBytes: budget, checkpointPath: checkpoint);

        var source = Source();
        UsageSourceReadResult read = await source.ReadAsync();
        UsageEvent initial = Assert.Single(read.Events);
        Assert.Equal(10, initial.Tokens.Input);
        Assert.Equal(UsageSourceReadStatus.Partial, read.Status);
        Assert.Equal(budget, source.LastScanProgress.BytesRead);
        await read.Checkpoint!.PersistAsync(() => Task.FromResult(false));
        Assert.False(HasCheckpoint(checkpoint));
        read = await source.ReadAsync();
        Assert.Equal(initial, Assert.Single(read.Events));
        await Assert.ThrowsAsync<IOException>(() => read.Checkpoint!.PersistAsync(
            () => throw new IOException("fixture persistence failure")));
        Assert.False(HasCheckpoint(checkpoint));
        read = await source.ReadAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.Checkpoint!.PersistAsync(
            () => Task.FromCanceled<bool>(new CancellationToken(canceled: true))));
        Assert.False(HasCheckpoint(checkpoint));
        read = await source.ReadAsync();
        await read.Checkpoint!.PersistAsync(() => Task.FromResult(true));

        source = Source();
        read = await source.ReadAsync();
        UsageEvent final = Assert.Single(read.Events);
        Assert.Equal(initial.EventKey, final.EventKey);
        Assert.Equal(new TokenBreakdown(20, 8, 0, 0, 0), final.Tokens);
        await read.Checkpoint!.PersistAsync(() => Task.FromResult(true));
        using var savedDatabase = new UsageCheckpointDatabase(checkpoint + ".sqlite");
        string saved = string.Join("\n", savedDatabase.ReadRecords("file").Concat(savedDatabase.ReadRecords("message"))
            .Select(row => row.Value));
        Assert.DoesNotContain("PRIVATE CONTENT", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("stream-private-id", saved, StringComparison.Ordinal);
        Assert.DoesNotContain(corpus.ProjectRoot, saved, StringComparison.Ordinal);
        source = Source();
        read = await source.ReadAsync();
        Assert.Empty(read.Events);
        Assert.Equal(0, source.LastScanProgress.BytesRead);
    }

    [Fact]
    public async Task ConfigRootsSharingOneCheckpointContinueOneProgressReceipt()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteLines(UsageLine("first", "request", 10, 2));
        string checkpoint = Path.Combine(corpus.ConfigRoot, "progress.json");
        string otherRoot = Directory.CreateDirectory(Path.Combine(corpus.ConfigRoot, "other", "projects")).Parent!.FullName;
        var single = new ClaudeUsageEventSource("UTC", configDirectoryOverride: corpus.ConfigRoot, checkpointPath: checkpoint);
        var combined = new ClaudeUsageEventSource("UTC", configDirectoryOverride: corpus.ConfigRoot + "," + otherRoot,
            checkpointPath: checkpoint);

        UsageSourceReadResult first = await single.ReadAsync();
        await first.Checkpoint!.PersistAsync(() => Task.FromResult(true));
        corpus.WriteLines(UsageLine("first", "request", 10, 2), UsageLine("second", "request", 20, 4));
        UsageSourceReadResult second = await combined.ReadAsync();

        // A receipt per root set would make each process replay all stored messages.
        Assert.Equal(first.Progress!.CursorId, second.Progress!.CursorId);
        Assert.Equal(first.Progress.Cursor, second.Progress.PreviousCursor);
        Assert.Equal(20, Assert.Single(second.Events).Tokens.Input);
    }

    [Fact]
    public async Task CatalogChangePricesStoredMessagesOnceWithoutNewTranscriptData()
    {
        using var corpus = new ClaudeCorpus();
        var start = new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);
        var clock = new MutableClock(start.AddHours(12));
        corpus.WriteLines(UsageLine("opus", "request", 1_000, 0, model: "claude-opus-5-6",
            timestamp: "2026-12-21T09:00:00.000Z"));
        var source = new ClaudeUsageEventSource("UTC", configDirectoryOverride: corpus.ConfigRoot,
            checkpointPath: Path.Combine(corpus.ConfigRoot, "progress.json"), clock: clock);
        UsageRepository repository = await UsageRepository.OpenAsync(Path.Combine(corpus.ConfigRoot, "usage.db"));
        UsageSourceReadResult first = await source.ReadAsync();
        UsageEvent row = Assert.Single(first.Events);
        var unpriced = new UsageEvent(row.EventKey, row.AgentId, row.ModelProviderId, row.ModelId, row.OccurredAtUtc,
            row.GroupingTimeZoneId, row.Tokens, CostObservation.Unavailable(), row.ParserVersion, CoverageKind.Unpriced,
            row.TimePrecision, detailMetadata: row.DetailMetadata);
        await first.Checkpoint!.PersistAsync(async () =>
        {
            await repository.RecoverAgentEventsAsync(source.AgentId, [unpriced], clock.GetUtcNow(), progress: first.Progress);
            return true;
        });

        await new LocalUsageRefresh(repository.DatabasePath, source, clock).RefreshAsync();

        UsageEvent stored = Assert.Single(await repository.QueryUsageEventsAsync(start, start.AddDays(1)));
        Assert.Equal(0.004m, stored.Cost.EstimatedCostUsd);
        Assert.Equal(CoverageKind.Partial, stored.Coverage);
        UsageSourceReadResult next = await repository.ResolveSourceReadAsync(await source.ReadAsync());
        Assert.Equal(UsageObservationMode.Unchanged, next.ObservationMode);
    }

    [Fact]
    public async Task AppendedTailCompletesWithoutDroppingItsRecordAndTruncationResetsOnlyThatFile()
    {
        using var corpus = new ClaudeCorpus();
        string first = UsageLine("first", "request", 10, 2);
        string second = UsageLine("second", "request", 20, 8);
        corpus.WriteRaw(first + Environment.NewLine + second[..(second.Length / 2)]);
        var source = corpus.CreateSource();
        UsageSourceReadResult read = await source.ReadAsync();
        Assert.Equal(10, Assert.Single(read.Events).Tokens.Input);
        await read.Checkpoint!.PersistAsync(() => Task.FromResult(true));
        string path = Path.Combine(corpus.ProjectRoot, "session.jsonl");
        await File.AppendAllTextAsync(path, second[(second.Length / 2)..] + Environment.NewLine);
        read = await source.ReadAsync();
        Assert.Equal(20, Assert.Single(read.Events).Tokens.Input);
        await read.Checkpoint!.PersistAsync(() => Task.FromResult(true));
        Assert.Empty((await source.ReadAsync()).Events);

        corpus.WriteLines(UsageLine("replacement", "request", 30, 9));
        read = await source.ReadAsync();
        Assert.Equal(30, Assert.Single(read.Events).Tokens.Input);
    }

    [Fact]
    public async Task FileLimitRotatesPastTheFirstFileAndUnchangedFilesAreExhausted()
    {
        using var corpus = new ClaudeCorpus();
        corpus.WriteFile("a.jsonl", UsageLine("a", "request", 10, 2));
        corpus.WriteFile("b.jsonl", UsageLine("b", "request", 20, 4));
        var source = corpus.CreateSource(maximumFiles: 1);
        UsageSourceReadResult first = await source.ReadAsync();
        Assert.Equal(10, Assert.Single(first.Events).Tokens.Input);
        await first.Checkpoint!.PersistAsync(() => Task.FromResult(true));
        UsageSourceReadResult second = await source.ReadAsync();
        Assert.Equal(20, Assert.Single(second.Events).Tokens.Input);
        Assert.Equal(0, source.LastScanProgress.PendingFiles);
        await second.Checkpoint!.PersistAsync(() => Task.FromResult(true));
        Assert.Empty((await source.ReadAsync()).Events);
        Assert.Equal(0, source.LastScanProgress.PendingFiles);
    }

    [Fact]
    public async Task ReplacementWithSameSizeCreationAndBoundaryStillReplaysWhenItsPrefixChanges()
    {
        using var corpus = new ClaudeCorpus();
        string original = UsageLine("same-message", "request", 10, 2,
            timestamp: "2026-07-22T12:00:00.000Z");
        corpus.WriteLines(original);
        var source = corpus.CreateSource();
        UsageSourceReadResult first = await source.ReadAsync();
        await first.Checkpoint!.PersistAsync(() => Task.FromResult(true));
        string path = Path.Combine(corpus.ProjectRoot, "session.jsonl");
        DateTime creation = File.GetCreationTimeUtc(path);
        DateTime lastWrite = File.GetLastWriteTimeUtc(path);
        string replacement = original.Replace("2026-07-22T12:00:00.000Z", "2026-07-22T11:00:00.000Z",
            StringComparison.Ordinal);
        Assert.Equal(original.Length, replacement.Length);
        Assert.Equal(original[^64..], replacement[^64..]);
        corpus.WriteLines(replacement);
        File.SetCreationTimeUtc(path, creation);
        // A real rewrite moves the write time. Two writes inside one system timer tick can keep
        // the same time on a fast disk, so set it explicitly; the prefix check is what is tested.
        File.SetLastWriteTimeUtc(path, lastWrite.AddSeconds(1));
        UsageEvent replayed = Assert.Single((await source.ReadAsync()).Events);
        Assert.Equal(new DateTimeOffset(2026, 7, 22, 11, 0, 0, TimeSpan.Zero), replayed.OccurredAtUtc);
    }

    [Fact]
    public async Task FutureNumericRecordsRemainDeferredUntilTheClockReachesTheirTimestamp()
    {
        using var corpus = new ClaudeCorpus();
        var clock = new MutableClock(DateTimeOffset.UtcNow);
        DateTimeOffset future = clock.Now.AddDays(1);
        corpus.WriteLines(UsageLine("future", "request", 10, 2, timestamp: future.ToString("O")));
        var source = new ClaudeUsageEventSource("UTC", configDirectoryOverride: corpus.ConfigRoot, clock: clock);
        UsageSourceReadResult first = await source.ReadAsync();
        Assert.Single(first.Events);
        Assert.Equal(1, source.LastScanProgress.DeferredFutureMessages);
        await first.Checkpoint!.PersistAsync(() => Task.FromResult(true));
        Assert.Empty((await source.ReadAsync()).Events);
        clock.Now = future.AddSeconds(1);
        UsageSourceReadResult eligible = await source.ReadAsync();
        Assert.Single(eligible.Events);
        Assert.Equal(0, source.LastScanProgress.BytesRead);
        Assert.Equal(0, source.LastScanProgress.DeferredFutureMessages);
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static bool HasCheckpoint(string path)
    {
        if (!File.Exists(path + ".sqlite")) return false;
        using var database = new UsageCheckpointDatabase(path + ".sqlite");
        return database.Read("meta", "header") is not null;
    }

    private static string UsageLine(
        string messageId,
        string requestId,
        long input,
        long output,
        long cacheRead = 0,
        long cacheWrite = 0,
        decimal? costUsd = null,
        bool isSidechain = false,
        string model = "claude-sonnet-4-6",
        string content = "fixture",
        long? cacheWrite5Minutes = null,
        long? cacheWrite1Hour = null,
        string timestamp = "2026-07-22T12:00:00.000Z")
    {
        var usage = new Dictionary<string, object?>
        {
            ["input_tokens"] = input,
            ["output_tokens"] = output,
            ["cache_read_input_tokens"] = cacheRead,
            ["cache_creation_input_tokens"] = cacheWrite,
        };
        if (cacheWrite5Minutes is not null || cacheWrite1Hour is not null)
        {
            usage["cache_creation"] = new Dictionary<string, object?>
            {
                ["ephemeral_5m_input_tokens"] = cacheWrite5Minutes ?? 0,
                ["ephemeral_1h_input_tokens"] = cacheWrite1Hour ?? 0,
            };
        }

        var value = new Dictionary<string, object?>
        {
            ["type"] = "assistant",
            ["timestamp"] = timestamp,
            ["requestId"] = requestId,
            ["isSidechain"] = isSidechain,
            ["costUSD"] = costUsd,
            ["message"] = new Dictionary<string, object?>
            {
                ["id"] = messageId,
                ["model"] = model,
                ["content"] = content,
                ["usage"] = usage,
            },
        };
        return JsonSerializer.Serialize(value);
    }

    private sealed class ClaudeCorpus : IDisposable
    {
        private readonly string _path = Path.Combine(
            Path.GetTempPath(),
            "tokenusage-claude-corpus",
            Guid.NewGuid().ToString("N"));

        public ClaudeCorpus()
        {
            ConfigRoot = Path.Combine(_path, "config");
            ProjectRoot = Directory.CreateDirectory(
                Path.Combine(ConfigRoot, "projects", "project-a")).FullName;
        }

        public string ConfigRoot { get; }

        public string ProjectRoot { get; }

        public ClaudeUsageEventSource CreateSource(
            int maximumFiles = 100,
            int maximumLineCharacters = 8 * 1024 * 1024) =>
            new(
                "UTC",
                homeDirectory: _path,
                configDirectoryOverride: ConfigRoot,
                maximumFiles: maximumFiles,
                maximumLineCharacters: maximumLineCharacters);

        public void WriteLines(string line) =>
            File.WriteAllLines(Path.Combine(ProjectRoot, "session.jsonl"), [line]);

        public void WriteFile(string fileName, string line) =>
            File.WriteAllLines(Path.Combine(ProjectRoot, fileName), [line]);

        public void WriteRaw(string content) =>
            File.WriteAllText(Path.Combine(ProjectRoot, "session.jsonl"), content);

        public void WriteLines(string first, string second) =>
            File.WriteAllLines(Path.Combine(ProjectRoot, "session.jsonl"), [first, second]);

        public void WriteLines(string first, string second, string third, string fourth) =>
            File.WriteAllLines(Path.Combine(ProjectRoot, "session.jsonl"), [first, second, third, fourth]);

        public void WriteLines(string first, string second, string third) =>
            File.WriteAllLines(Path.Combine(ProjectRoot, "session.jsonl"), [first, second, third]);

        public void Dispose() => Directory.Delete(_path, recursive: true);
    }
}
